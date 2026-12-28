using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

// Split work on the same binary triangle tree as the serial mesher. All
// batches reference a shared row-major vertex index. Adjacent triangles
// cannot make different decisions along a shared edge.
internal static partial class ReliefMesh
{
    readonly record struct Tri(int Ax,int Ay,int Bx,int By,int Cx,int Cy);

    static MeshGeometry3D? BuildParallel(float[] field,float[] error,double threshold,
        int estimate,int n,int texSize,double cell,CancellationToken token)
    {
        int last=n-1;
        // Limit parallel writers to about one per 26k output vertices.
        // Subdivision density varies widely at the same grid dimensions.
        var opt=SceneWorkers.Options(token,Max(4,estimate/26000),70);
        using var map=new MapBuffer<int>(n);
        var ids=map.Data;
        var offsets=new int[n+1];
        // Every split introduces a single shared midpoint. The four
        // corners are present even on a completely level chart.
        if(!SceneWorkers.ForRows(0,n,opt,y=>
        {
            int count=y==0 || y==last ? 2 : 0;
            for(int k=y*n,end=k+n;k<end;k++)
                if(error[k]>threshold)count++;
            offsets[y+1]=count;
        }))return null;
        for(int y=0;y<n;y++)offsets[y+1]+=offsets[y];
        if(offsets[n]!=estimate+4)throw new InvalidDataException(Ui.T("地形顶点数不一致"));
        var nodes=GC.AllocateUninitializedArray<Cell>(offsets[n]);
        if(!SceneWorkers.ForRows(0,n,opt,y=>
        {
            int dst=offsets[y];
            bool border=y==0 || y==last;
            for(int x=0,k=y*n;x<n;x++,k++)
            {
                if(error[k]<=threshold && !(border && (x==0 || x==last)))continue;
                ids[k]=dst;
                nodes[dst++]=new(x,y);
            }
        }))return null;
        int levels=Clamp((int)Ceiling(Log2(opt.MaxDegreeOfParallelism*6)),3,8);
        var roots=new List<Tri>();
        void Divide(Tri q,int left)
        {
            int mx=(q.Ax+q.Bx)>>1,my=(q.Ay+q.By)>>1;
            if(left==0 || error[my*n+mx]<=threshold){roots.Add(q);return;}
            Divide(new(q.Cx,q.Cy,q.Ax,q.Ay,mx,my),left-1);
            Divide(new(q.Bx,q.By,q.Cx,q.Cy,mx,my),left-1);
        }
        Divide(new(0,0,last,last,last,0),levels);
        Divide(new(last,last,0,0,0,last),levels);
        var sections=new List<int>[roots.Count];
        if(!SceneWorkers.ForRows(0,roots.Count,opt,i=>
        {
            var faces=new List<int>(estimate*4/roots.Count+6);
            void Emit(int ax,int ay,int bx,int by,int cx,int cy)
            {
                int mx=(ax+bx)>>1,my=(ay+by)>>1;
                if((((ax+bx)|(ay+by))&1)==0 && error[my*n+mx]>threshold)
                {
                    Emit(cx,cy,ax,ay,mx,my);
                    Emit(bx,by,cx,cy,mx,my);
                }
                else
                {
                    faces.Add(ids[ay*n+ax]);faces.Add(ids[by*n+bx]);faces.Add(ids[cy*n+cx]);
                }
            }
            var q=roots[i];
            Emit(q.Ax,q.Ay,q.Bx,q.By,q.Cx,q.Cy);
            sections[i]=faces;
        }))return null;
        var triangles=new MeshValues<int>(sections.Sum(s=>s.Count),(output,start)=>
        {
            foreach(var section in sections)
            {
                section.CopyTo(output,start);
                start+=section.Count;
            }
        });
        return FreezeMesh(nodes,nodes.Length,triangles,field,n,texSize,cell,token);
    }
}
