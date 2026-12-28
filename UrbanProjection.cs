using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

// Compact copy of the same frozen vertices used by the moving WPF model.
// The weak table releases each batch with its source. No mesh is exported.
internal sealed partial class UrbanMesh
{
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Node(Vector3 Position,int Colour);
    internal readonly Node[] Nodes;
    internal readonly int[] Indices;
    static readonly ConditionalWeakTable<Model3DGroup,UrbanMesh> meshes=new();
    internal static UrbanMesh Read(Model3DGroup group)=>meshes.GetValue(group,static g=>new(g));

    UrbanMesh(Model3DGroup group)
    {
        var parts=group.Children.Cast<GeometryModel3D>().Select(m=>(MeshGeometry3D)m.Geometry).ToArray();
        Nodes=new Node[parts.Sum(m=>m.Positions.Count)];
        Indices=new int[parts.Sum(m=>m.TriangleIndices.Count)];
        // Frozen WPF collections may be read concurrently. Assign disjoint
        // destinations up front, so the original triangle order is retained.
        var starts=new (int Vertex,int Index)[parts.Length];
        for(int i=1;i<parts.Length;i++)
            starts[i]=(starts[i-1].Vertex+parts[i-1].Positions.Count,
                       starts[i-1].Index+parts[i-1].TriangleIndices.Count);
        void Copy(int part)
        {
            var (start,offset)=starts[part];
            var mesh=parts[part];
            var p=mesh.Positions;
            var texture=mesh.TextureCoordinates;
            int count=p.Count;
            for(int i=0;i<count;i++)
            {
                var at=p[i];
                Nodes[start+i]=new(new((float)at.X,(float)at.Y,(float)at.Z),CityModel.Colour(texture[i]));
            }
            int end=offset+mesh.TriangleIndices.Count;
            mesh.TriangleIndices.CopyTo(Indices,offset);
            if(start!=0)for(;offset<end;offset++)Indices[offset]+=start;
        }
        if(parts.Length>1 && Nodes.Length>70000 && SceneWorkers.Foreground>2)
            Parallel.For(0,parts.Length,SceneWorkers.Options(default,parts.Length,60),Copy);
        else for(int i=0;i<parts.Length;i++)Copy(i);
    }
}

internal static partial class SurfaceFrame
{
    // Far urban areas now coexist with high-resolution terrain. Test both
    // against the same physical depth, including valleys hidden by a ridge.
    static void ProjectCity(Terrain.Still still,UrbanMesh mesh,Projector camera,
        int[] frame,float[] z,CancellationToken token)
    {
        int w=still.Width,h=still.Height;
        var sky=Sky.For(still.Source.Light);
        var sun=new Vector3(-sky.X*.70710678f,sky.Y*.70710678f,sky.Lift)*sky.Gain;
        var src=mesh.Nodes;
        var faces=mesh.Indices;
        var pts=new Vertex[src.Length];
        int pieces=(src.Length+2047)/2048;
        SceneWorkers.ForRows(0,pieces,SceneWorkers.Options(token,pieces,70),part=>
        {
            for(int i=part*2048,last=Min(i+2048,src.Length);i<last;i++)pts[i]=camera.Building(src[i].Position);
        });

        int bands=(h+Band-1)/Band;
        var buckets=new List<int>[bands];
        for(int i=0;i<bands;i++)buckets[i]=new();
        for(int t=0;t<faces.Length;t+=3)
        {
            if((t&8191)==0 && token.IsCancellationRequested)return;
            float a=pts[faces[t]].Y,b=pts[faces[t+1]].Y,c=pts[faces[t+2]].Y;
            int first=Max(0,(int)MathF.Ceiling(Min(a,Min(b,c))));
            int last=Min(h-1,(int)MathF.Floor(Max(a,Max(b,c))));
            if(first>last)continue;
            for(int j=first/Band;j<=last/Band;j++)buckets[j].Add(t);
        }
        int Shade(int ai,int bi,int ci)
        {
            var origin=src[ai].Position;
            var normal=Vector3.Cross(src[bi].Position-origin,src[ci].Position-origin);
            normal.Z/=(float)still.Vertical;
            float d=Max(0,Vector3.Dot(normal,sun)/MathF.Sqrt(Max(1e-12f,normal.LengthSquared())));
            int colour=src[ai].Colour;
            int C(int c,int fill,int direct)=>Clamp((int)(c*(fill+direct*d)/255f),0,255);
            return C((colour>>16)&255,sky.Ambient.R,sky.Key.R)<<16 |
                   C((colour>>8)&255,sky.Ambient.G,sky.Key.G)<<8 | C(colour&255,sky.Ambient.B,sky.Key.B);
        }
        SceneWorkers.ForRows(0,bands,SceneWorkers.Options(token,bands),part=>
        {
            int top=part*Band,bottom=Min(h-1,top+Band-1);
            foreach(int i in buckets[part])
            {
                int ai=faces[i],bi=faces[i+1],ci=faces[i+2];
                var a=pts[ai];var b=pts[bi];var c=pts[ci];
                float bx=b.X-a.X,by=b.Y-a.Y,cx=c.X-a.X,cy=c.Y-a.Y,det=bx*cy-by*cx;
                if(det>=-1e-8f)continue;
                float inv=1/det;
                int x0=Max(0,(int)MathF.Ceiling(Min(a.X,Min(b.X,c.X))));
                int x1=Min(w-1,(int)MathF.Floor(Max(a.X,Max(b.X,c.X))));
                if(x0>x1)continue;
                int y0=Max(top,(int)MathF.Ceiling(Min(a.Y,Min(b.Y,c.Y))));
                int y1=Min(bottom,(int)MathF.Floor(Max(a.Y,Max(b.Y,c.Y))));
                int colour=-1;
                for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
                {
                    float ox=x-a.X,oy=y-a.Y,u=(ox*cy-oy*cx)*inv,v=(oy*bx-ox*by)*inv,r=1-u-v;
                    if(Min(u,Min(v,r))<-.00004f)continue;
                    int k=y*w+x;
                    float depth=(a.D*r+b.D*u+c.D*v)/(a.Q*r+b.Q*u+c.Q*v);
                    if(depth>=z[k])continue;
                    if(colour<0)colour=Shade(ai,bi,ci);
                    z[k]=depth;frame[k]=colour;
                }
            }
        });
    }
}
