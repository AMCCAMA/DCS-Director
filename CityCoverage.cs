using System.Buffers;
using System.Numerics;
using System.Windows.Media.Media3D;
using static System.Math;

namespace Director;

// Read only the installed scene. Keep the small instance records across a pan,
// not another copy of the model/texture library. Each projection is local to
// the requested sheet and independently cancellable.
internal sealed partial class CityScene
{
    internal const double Extent = 60000;
    readonly record struct Lot(double North, double East, double Alt, int Tag, Vector3 X, Vector3 Z);
    readonly Dictionary<Block,Lot[]> lots = new(ReferenceEqualityComparer.Instance);
    readonly Queue<Block> oldest = new();
    int retained;
    static readonly int capacity = (int)Clamp(SceneWorkers.Memory / 131072,60000,120000);

    Lot[] ReadLots(Block block, SceneRecords.Reader file, CancellationToken token)
    {
        lock (lots) if(lots.TryGetValue(block,out var saved))return saved;
        int count = block.Count;
        byte[] data=MapScratch<byte>.Pool.Rent(checked(count*32));
        var list=new List<Lot>(Min(count,8192));
        try
        {
            file.Position=block.Tags; file.ReadExactly(data.AsSpan(0,count*4));
            file.Position=block.P; file.ReadExactly(data.AsSpan(count*4,count*12));
            file.Position=block.Axes; file.ReadExactly(data.AsSpan(count*16,count*12));
            file.Position=block.Scales; file.ReadExactly(data.AsSpan(count*28,count*4));
            for(int i=0;i<count;i++)
            {
                if((i&1023)==0 && token.IsCancellationRequested)return [];
                int tag=BitConverter.ToUInt16(data,i*4);
                if(tag>=kinds.Length || kinds[tag]==null)continue;
                var p=block.Origin+V(data,4*count+i*12);
                float scale=1+(float)BitConverter.ToHalf(data,count*28+i*4+2);
                if(!double.IsFinite(p.X+p.Y+p.Z) || !float.IsFinite(scale) || scale<=0 || scale>30)continue;
                int index=16*count+i*12;
                float Axis(int pos)=>(BitConverter.ToUInt16(data,index+pos)-32768)/32767.5f;
                var x=new Vector3(Axis(0),Axis(2),Axis(4));
                var z=new Vector3(Axis(6),Axis(8),Axis(10));
                if(x.LengthSquared()<.3f || z.LengthSquared()<.3f)continue;
                list.Add(new(p.X,p.Z,p.Y,tag,x*scale,z*scale));
            }
        }
        finally { MapScratch<byte>.Pool.Return(data); }
        Lot[] result=list.ToArray();
        lock(lots)
        {
            if(lots.TryGetValue(block,out var saved))return saved;
            if(result.Length<=capacity)
            {
                lots.Add(block,result); oldest.Enqueue(block); retained+=result.Length;
                while(retained>capacity && oldest.TryDequeue(out var key))
                    if(lots.Remove(key,out var prior))retained-=prior.Length;
            }
        }
        return result;
    }

    Building Exact(in Lot lot)
    {
        var def=kinds[lot.Tag]!.Value;
        var at=Nav.Unproject(lot.East,lot.North,projection);
        static Vector3D Axis(Vector3 axis)=>new(axis.X,axis.Y,axis.Z);
        var x=Axis(lot.X);var z=Axis(lot.Z);
        var src=new Instance(def.Name,lot.North,lot.East,lot.Alt,x,z,def.Min,def.Max,def.Model);
        var right=Nav.Unproject(lot.East+z.Z*10,lot.North+z.X*10,projection);
        double angle=Atan2((at.Lat-right.Lat)*Nav.M,(right.Lon-at.Lon)*Nav.XScale(at.Lat));
        return new(at,(def.Max.Z-def.Min.Z)*z.Length,(def.Max.X-def.Min.X)*x.Length,def.Max.Y*x.Length,angle){Native=src};
    }

    // U and V are the *half* axes of the rotated footprint, in chart metres.
    // Far roofs remain visible even where the mesh budget is consumed.
    internal readonly record struct Roof(Vector2 Center,Vector2 U,Vector2 V,float Base,float Height,int Tint,int Tag);
    internal string? BuildingName(int tag)=>kinds[tag]?.Name;
    internal sealed record Layout(List<Building> Models, Roof[] Roofs, int Extrusions)
    {
        internal int Count=>Models.Count+Roofs.Length;
        internal Roof? RoofAt(double x,double y)
        {
            var point=new Vector2((float)x,(float)y);
            foreach(ref readonly var r in Roofs.AsSpan())
            {
                var delta=point-r.Center;
                var u=r.U;var v=r.V;
                if(Abs(delta.X)>Abs(u.X)+Abs(v.X) || Abs(delta.Y)>Abs(u.Y)+Abs(v.Y))continue;
                float area=Abs(u.X*v.Y-u.Y*v.X);
                if(area>.01f && Abs(delta.X*v.Y-delta.Y*v.X)<=area &&
                    Abs(delta.X*u.Y-delta.Y*u.X)<=area)return r;
            }
            return null;
        }
        internal double Reach=>Roofs.Select(r=>Max(Abs(r.Center.X),Abs(r.Center.Y))).DefaultIfEmpty().Max();
    }
    readonly record struct Candidate(Lot Lot,Roof Roof,int Rank);
    internal Layout? Cover(View v,CancellationToken token,bool overview=false,bool economy=false)
    {
        var (north,east)=Native(v.Center);
        double range=v.Width*.76+250;
        var visible=blocks.Where(block=>block.N0<=north+range && block.N1>=north-range &&
                                        block.E0<=east+range && block.E1>=east-range).ToArray();
        var data=new List<Candidate>[visible.Length];
        var project=RoadNetwork.LocalProjection(v,4097,north,east,projection);
        Vector2 ToChart(Vector2 p)=>(project(p)-new Vector2(2048))*new Vector2((float)(v.Width/4096),(float)(-v.Width/4096));
        double half=v.Width*.5;
        var opts=SceneWorkers.Options(default,visible.Length,58);
        Parallel.For(0,visible.Length,opts,()=>Records.Open(file),(i,state,f)=>
        {
            if(token.IsCancellationRequested){state.Stop();return f;}
            var list=data[i]=[];
            var block=visible[i];
            var anchor=new Vector2((float)((block.N0+block.N1)*.5-north),(float)((block.E0+block.E1)*.5-east));
            var origin=ToChart(anchor);
            var dn=(ToChart(anchor+new Vector2(100,0))-origin)/100;
            var de=(ToChart(anchor+new Vector2(0,100))-origin)/100;
            foreach(ref readonly var lot in ReadLots(block,f,token).AsSpan())
            {
                double northing=lot.North-north,easting=lot.East-east;
                if(Abs(northing)>range||Abs(easting)>range)continue;
                var p=ToChart(new((float)northing,(float)easting));
                if(Abs(p.X)>half || Abs(p.Y)>half)continue;
                var d=kinds[lot.Tag]!.Value;
                var x=lot.X.X*dn+lot.X.Z*de;
                var z=lot.Z.X*dn+lot.Z.Z*de;
                var u=x*(float)(.5*(d.Max.X-d.Min.X));
                var w=z*(float)(.5*(d.Max.Z-d.Min.Z));
                var c=p+x*(float)(.5*(d.Min.X+d.Max.X))+z*(float)(.5*(d.Min.Z+d.Max.Z));
                float h=(float)d.Max.Y*lot.X.Length();
                if(!float.IsFinite(h+c.X+c.Y+u.X+u.Y+w.X+w.Y))continue;
                // Larger, taller and near-centre structures get a higher LOD.
                // The stable world-space tiebreaker avoids a visible circle.
                int seed=unchecked((int)lot.North*147163+(int)lot.East*19349663+lot.Tag*7919);
                double size=Max(2*Max(u.Length(),w.Length()),h*1.55);
                double importance=size*(.85+.3*((seed>>8)&1023)/1023d)/(1+1.85*p.LengthSquared()/(half*half));
                int rank=Clamp((int)(importance*4),0,1023);
                list.Add(new(lot,new(c,u,w,(float)lot.Alt,h,seed,lot.Tag),rank));
            }
            return f;
        },f=>f.Dispose());
        if(token.IsCancellationRequested)return null;
        // A stable counting sort avoids allocating a large sort tree per view.
        int[] slots=new int[1024];
        foreach(var group in data)foreach(var c in group)slots[c.Rank]++;
        int length=0;
        for(int r=slots.Length-1;r>=0;r--) { int n=slots[r];slots[r]=length;length+=n; }
        var ranked=new Candidate[length];
        foreach(var group in data)foreach(var c in group)ranked[slots[c.Rank]++]=c;
        int cost=0,front=0;
        int nativeBudget=(int)Clamp(360000*Pow(5800/v.Width,1.4),38000,520000);
        int fullLimit=overview?0:(int)Clamp(7200*Pow(6400/v.Width,1.35),360,10000);
        if(economy){nativeBudget=Min(nativeBudget,125000);fullLimit=Min(fullLimit,2100);}
        for(;front<Min(length,fullLimit);front++)
        {
            int faces=kinds[ranked[front].Lot.Tag]!.Value.Model.Cost;
            if(cost+faces>nativeBudget && front>0)break;
            cost+=faces;
        }
        // True meshes in the foreground, lighter volumes across the city.
        // Resting and moving views share this partition and its positions.
        // Reserve space for lighter volumes even when the closest LOD can
        // consume the whole face budget. Avoid an abrupt 0 -> 16000 jump at
        // that boundary. Return displaced entries to the footprint list.
        int ceiling= economy ? 11500 : Clamp((520000-nativeBudget)/10,16000,30000);
        int limit=(int)(ceiling*Clamp((Extent-v.Width)/34500,0,1));
        int extrusions=Min(length-front,limit);
        if(overview)extrusions=Min(length,SceneWorkers.Logical<=6?6200:12400);
        else while(front>1 && cost+10*extrusions>(economy?240000:520000))
        {
            cost-=kinds[ranked[--front].Lot.Tag]!.Value.Model.Cost;
            extrusions=Min(length-front,limit);
        }
        var near=new Building[front];
        if(!SceneWorkers.ForRows(0,front,SceneWorkers.Options(token,front/120,45),i=>near[i]=Exact(ranked[i].Lot)))return null;
        var roofs=new Roof[length-front];
        for(int i=0;i<roofs.Length;i++)roofs[i]=ranked[i+front].Roof;
        return new([..near],roofs,extrusions);
    }
}

internal sealed partial class CityModel
{
    // Beyond the detailed band, extrude the actual oriented bounds. Never
    // distribute placeholder buildings in empty terrain or fill a city disk.
    internal static GeometryModel3D[] Volumes(CityScene.Layout layout,CancellationToken ct)
    {
        const int batch=1800;
        int count=(layout.Extrusions+batch-1)/batch;
        var models=new GeometryModel3D[count];
        SceneWorkers.ForRows(0,count,SceneWorkers.Options(ct,count,44),part=>
        {
            int start=part*batch, length=Min(batch,layout.Extrusions-start);
            var points=new Point3D[12*length];
            var uv=new Point[points.Length];
            var indices=new int[30*length];
            int f=0;
            for(int j=0;j<length;j++)
            {
                ref readonly var b=ref layout.Roofs[start+j];
                double y=b.Base+b.Height;
                int pos=j*12;
                var u=b.U;var v=b.V;
                if(u.X*v.Y-u.Y*v.X<0)v=-v;
                for(int i=0;i<4;i++)
                {
                    var p=b.Center+(i==0||i==3?-u:u)+(i<2?-v:v);
                    points[pos+i]=new(p.X,p.Y,b.Base-Min(7,b.Height*.28+1));
                    points[pos+4+i]=points[pos+8+i]=new(p.X,p.Y,y);
                    double x=((b.Tint&7)+.5)/8;
                    uv[pos+i]=uv[pos+4+i]=new(x,.75);
                    uv[pos+8+i]=new(x,.25);
                    int a=pos+i,c=pos+((i+1)&3);
                    indices[f++]=a;indices[f++]=c;indices[f++]=c+4;
                    indices[f++]=a;indices[f++]=c+4;indices[f++]=a+4;
                }
                indices[f++]=pos+8;indices[f++]=pos+9;indices[f++]=pos+10;
                indices[f++]=pos+8;indices[f++]=pos+10;indices[f++]=pos+11;
            }
            var mesh=new MeshGeometry3D
            {
                Positions=new Point3DCollection(points), TextureCoordinates=new PointCollection(uv),
                TriangleIndices=new Int32Collection(indices)
            };
            var model=new GeometryModel3D(mesh,palette.Value);model.Freeze();
            models[part]=model;
        });
        return models;
    }
}

internal sealed partial class UrbanRelief
{
    // Distant roofs and directional contact shadows on the chart itself.
    // Position, rotation and height come from the same record as the volume.
    MapBuffer<byte>? roofLayer;
    internal void PrepareFootprints(CityScene.Layout layout,Sky rig,CancellationToken token)
    {
        if(layout.Roofs.Length==0)return;
        roofLayer=new(n);
        var roofs=roofLayer.Data;Array.Clear(roofs);
        var s=(float)scale;
        float shadowScale=(float)(.70710678*scale/rig.Lift);
        var shadow=new Vector2(rig.X,rig.Y)*shadowScale;
        Vector2 Screen(Vector2 p)=>new(p.X*s,-p.Y*s);
        // Rasterise while the main worker shades the terrain. Bands have
        // disjoint write ranges and preserve the source order on each row.
        // Clipping includes the swept shadow and the one-pixel fallback.
        if(SceneWorkers.Foreground<3 || layout.Roofs.Length<1800)
        {
            for(int i=0;i<layout.Roofs.Length;i++)
            {
                if((i&511)==0 && token.IsCancellationRequested)return;
                Plot(i,0,n);
            }
        }
        else
        {
            const int band=96;
            var bins=new List<int>[(n+band-1)/band];
            for(int j=0;j<bins.Length;j++)bins[j]=new(layout.Roofs.Length/bins.Length+12);
            for(int i=0;i<layout.Roofs.Length;i++)
            {
                if((i&1023)==0 && token.IsCancellationRequested)return;
                ref readonly var r=ref layout.Roofs[i];
                float y=n/2-r.Center.Y*s;
                float span=(Abs(r.U.Y)+Abs(r.V.Y))*s+1;
                float shift=flat?0:shadow.Y*r.Height;
                int first=Max(0,(int)Floor(y-span+Min(0,shift)))/band;
                int last=Min(n-1,(int)Ceiling(y+span+Max(0,shift)))/band;
                for(int j=first;j<=last;j++)bins[j].Add(i);
            }
            SceneWorkers.ForRows(0,bins.Length,SceneWorkers.Options(token,bins.Length,52),j=>
            {
                int top=j*band,bottom=Min(n,top+band);
                var bin=bins[j];
                for(int k=0;k<bin.Count;k++)
                {
                    if((k&511)==0 && token.IsCancellationRequested)return;
                    Plot(bin[k],top,bottom);
                }
            });
        }
        void Plot(int i,int top,int bottom)
        {
            ref readonly var r=ref layout.Roofs[i];
            var p=Screen(r.Center)+new Vector2(n/2);
            var u=Screen(r.U); var v=Screen(r.V);
            var a=p-u-v;var b=p+u-v;var c=p+u+v;var d=p-u+v;
            float area=Abs(u.X*v.Y-u.Y*v.X);
            byte tint=(byte)(4+(r.Tint&7));
            Quad(a,b,c,d,tint,top,bottom);
            if(area<.52f)
            {
                int x=(int)Round(p.X),y=(int)Round(p.Y);
                if((uint)x<n && y>=top && y<bottom)roofs[x+y*n]=tint;
            }
            if(flat)return;
            var delta=shadow*r.Height;
            // Combine the roof projection with the swept silhouette. Limit
            // the number of quads at subpixel scales.
            Quad(a+delta,b+delta,c+delta,d+delta,1,top,bottom);
            if(delta.LengthSquared()>1)
            {
                if((u.X*delta.Y-u.Y*delta.X)*(u.X*v.Y-u.Y*v.X)>0)
                    Quad(c,d,d+delta,c+delta,1,top,bottom);
                else Quad(a,b,b+delta,a+delta,1,top,bottom);
                if((v.X*delta.Y-v.Y*delta.X)*(v.X*u.Y-v.Y*u.X)>0)
                    Quad(b,c,c+delta,b+delta,1,top,bottom);
                else Quad(d,a,a+delta,d+delta,1,top,bottom);
            }
        }
        void Quad(Vector2 a,Vector2 b,Vector2 c,Vector2 d,byte value,int top,int bottom)
        {
            Span<Vector2> corners=stackalloc Vector2[]{a,b,c,d};
            int low=Max(top,(int)Ceiling(Min(Min(a.Y,b.Y),Min(c.Y,d.Y))));
            int high=Min(bottom,(int)Ceiling(Max(Max(a.Y,b.Y),Max(c.Y,d.Y))));
            for(int y=low;y<high;y++)
            {
                float left=n,right=0;
                var previous=d;
                foreach(var pt in corners)
                {
                    if((previous.Y<=y)!=(pt.Y<=y))
                    {
                        float x=previous.X+(pt.X-previous.X)*((y-previous.Y)/(pt.Y-previous.Y));
                        left=Min(left,x);right=Max(right,x);
                    }
                    previous=pt;
                }
                int x0=Max(0,(int)Ceiling(left)),x1=Min(n,(int)Ceiling(right));
                if(x1>x0)(value==1?mask:roofs).AsSpan(y*n+x0,x1-x0).Fill(value);
            }
        }
    }
    internal void Footprints(int[] image,int[]? plan,byte[] kinds,Sky rig,CancellationToken token)
    {
        if(roofLayer==null)return;
        using var storage=roofLayer;
        roofLayer=null;
        var roofs=storage.Data;
        int[] shades = rig.Mode switch
        {
            MapLight.Moon => [0x27344a,0x2f3c56,0x26324b,0x293349,0x3e4859,0x373d49,0x263047,0x2b354a],
            MapLight.Day => [0xb5a99c,0xcaaf94,0x9a968e,0xa88e7e,0xc7bfb5,0x938c88,0xbfaa97,0xc7b994],
            _ => [0xb39a75,0xc79761,0x9c825e,0xa88768,0xbcac8e,0x8a7d72,0xb19076,0xbfa476]
        };
        SceneWorkers.ForRows(1,n-1,SceneWorkers.Options(token,n,48),y=>
        {
            for(int k=y*n+1,end=k+n-2;k<end;k++)
            {
                int t=roofs[k];
                if(t==0 || (kinds[k]&(GroundField.Pavement|15))!=GroundField.Land)continue;
                int planPixel=Airfield.Mix(image[k],t%3==0?0xafa9a1:0xd4d3d0,.88);
                if(flat)image[k]=planPixel;
                else
                {
                    if(plan!=null)plan[k]=Airfield.Mix(plan[k],t%3==0?0xafa9a1:0xd4d3d0,.88);
                    int col=shades[t-4];
                    if(rig.Mode==MapLight.Moon && t>=9 && roofs[k-n]!=t && (k&3)==0)col=0xffba65;
                    image[k]=Airfield.Mix(image[k],col,.92);
                    mask[k]=0;
                }
            }
        });
    }
}

internal sealed record CityLayer(CityScene.Layout Layout, Model3DGroup? Mesh,
    UrbanRelief Shadow, UrbanRelief? Plan, int Visible, int Faces)
{
    internal static CityLayer? Prepare(CityScene? city,View view,int side,bool depth,bool build,Sky sky,
        CityScene.Layout? reuse,CancellationToken token,bool overview=false,bool economy=false,Model3DGroup? existing=null,Action<GeometryModel3D>? cityReady=null)
    {
        if(city==null)return null;
        var layout=reuse??city.Cover(view,token,overview,economy);
        if(layout==null || token.IsCancellationRequested)return null;
        if(layout.Count==0)return null;
        var group=depth && build && existing==null ? new Model3DGroup() : null;
        var shadow=new UrbanRelief(side,view.Width,!depth,sky);
        var roofs=depth && build && existing==null ? new UrbanRelief(side,view.Width,true) : null;
        int budget=Max(45000,(economy?240000:520000)-layout.Extrusions*10);
        // Build the independent blocks first so the UI can upload them while
        // native buildings decode. Preserve the original draw and index order.
        var blocks = group == null ? Array.Empty<GeometryModel3D>() : CityModel.Volumes(layout,token);
        if(token.IsCancellationRequested)return null;
        if (cityReady != null)
            foreach (var block in blocks) cityReady(block);
        var (placed,faces)=CityModel.Draw(group,view,city,layout.Models,shadow,token,roofs,budget,existing!=null || depth && !build,cityReady);
        if(token.IsCancellationRequested)return null;
        if(group!=null)
        {
            foreach(var block in blocks) group.Children.Add(block);
            group.Freeze();
        }
        shadow.PrepareFootprints(layout,sky,token);
        if(token.IsCancellationRequested)return null;
        return new(layout,existing??group,shadow,roofs,placed+layout.Extrusions,faces+layout.Extrusions*10);
    }
}
