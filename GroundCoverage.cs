using System.Buffers;
using System.Windows.Media.Imaging;
using static System.Math;
namespace Director;

internal static partial class RangeRenderer
{
    internal sealed record VisibilityOptions(bool Ground=true,int Source=3,int Target=2,bool HeightSlice=false)
    {
        internal bool Draped(bool depth)=>HeightSlice && (depth || Ground);
    }
    internal const byte RedSeen=1,BlueSeen=2,Blocked=4,Unknown=8;
    internal static int CoverageKind(byte flags)=>(flags&3)!=0?flags&3:flags==Blocked?Blocked:0;
    internal sealed record GroundCoverage(GroundMap Grid,Dictionary<RangeKey,RangeHorizon> Profiles,
        RangeItem[] Fixed,byte[] FixedCells,int FixedShadowCount);
    internal readonly record struct Emitter(double East,double North,double XRatio,double Height,double Radius,
        RangeHorizon Horizon,byte Team,SightSampler Surface);

    internal static RangeFrame? TerrainCoverage(RangeRequest request,RangeFrame? previous,CancellationToken ct,
        Dictionary<RangeKey,(RangeHorizon Profile,SightSurface Data)>? preview=null)
    {
        var view=request.View;
        var items=request.Items;
        var existing=previous?.Coverage;
        bool same=existing!=null && previous!.Source.View==view && previous.Source.Options==request.Options;
        int resolution=preview==null?960:request.Items.Length>8?160:248;
        resolution=(int)Ceiling(resolution*view.Width/(view.Width-2*view.Pad));
        int width=Max(1,Min(resolution,(int)Ceiling(view.Width)));
        int height=Max(1,(int)Round(view.Height*width/view.Width));
        same &= existing?.Grid.Width==width;
        var grid=same ? existing!.Grid : CoverageGround(view,width,height,ct);
        if(ct.IsCancellationRequested)return null;
        bool reuse=existing!=null && view.SameTerrain(previous!.Source.View);
        var lookup=new Dictionary<RangeKey,RangeHorizon>();
        var flat=items.Where(i=>!i.Moving).ToArray();
        var moving=items.Where(i=>i.Moving).ToArray();
        byte[] fixedCells;
        int fixedShadow;
        if(same && reuse && flat.AsSpan().SequenceEqual(existing!.Fixed))
        {
            fixedCells=existing.FixedCells;fixedShadow=existing.FixedShadowCount;
            foreach(var item in flat)
                if(existing.Profiles.TryGetValue(item.Key,out var profile))lookup[item.Key]=profile;
        }
        else
        {
            fixedCells=new byte[grid.Points.Length];
            if(Classify(flat,fixedCells) is not int count)return null;
            fixedShadow=count;
        }
        var cells=moving.Length==0?fixedCells:(byte[])fixedCells.Clone();
        if(Classify(moving,cells) is not int movingShadow || ct.IsCancellationRequested)return null;
        int shaded=fixedShadow+movingShadow;
        var coverage=new GroundCoverage(grid,lookup,flat,fixedCells,fixedShadow);
        var picture=new DrawingGroup();
        using(var dc=picture.Open())
        {
            var bitmap=PaintCoverage(view,grid,cells,request,ct,preview!=null);
            if(bitmap==null)return null;
            dc.DrawImage(bitmap,view.Bounds);
        }
        picture.Freeze();
        return new(request,[],picture,items.Length,request.Paint==null?0:shaded,null,coverage);

        int? Classify(RangeItem[] sources,byte[] flags)
        {
            // Keep the working set bounded without changing physical sampling
            // when a site enters or leaves the viewport. One profile is 4 MiB.
            long limit=Clamp(SceneWorkers.Memory>>28,12,72);
            int count=0;
            foreach(var group in sources.GroupBy(i=>RangeTerrain.NearCell(i.Key.At)))
            foreach(var batch in group.Chunk(12))
            {
                var emitters=new Emitter[batch.Length];
                for(int j=0;j<batch.Length;j++)
                {
                    if(ct.IsCancellationRequested)return null;
                    var key=batch[j].Key;
                    SightSurface data;
                    if(preview!=null)
                    {
                        var cached=preview[key];
                        data=cached.Data;
                        lookup[key]=cached.Profile;
                    }
                    else if(view.TerrainAt(key,ct) is {} field)data=field;
                    else return null;
                    double h=key.HeightOn(data);
                    if(!lookup.TryGetValue(key,out var horizon))
                    {
                        horizon=reuse?existing!.Profiles.GetValueOrDefault(key):null;
                        horizon??=new(data,key.At,h,key.Radius,2048,512,ct);
                        if(lookup.Count<limit)lookup[key]=horizon;
                    }
                    emitters[j]=new(view.Area.X(key.At),view.Area.Y(key.At),
                        Nav.XScale(key.At.Lat)/Nav.XScale(view.Area.Center.Lat),h,key.Radius,horizon,
                        batch[j].Paint==request.Red?RedSeen:BlueSeen,new SightSampler(data));
                }
                count+=ClassifyBatch(emitters,flags);
            }
            return count;
        }
        int ClassifyBatch(Emitter[] emitters,byte[] flags)
        {
            var hidden=new int[emitters.Length];
            int target=request.Options.Target;
            // Independent blocks avoid testing distant emitters against every
            // pixel. Range is slant distance to the target, not plan distance.
            const int size=16;
            int across=(width+size-1)/size;
            int jobs=across*((height+size-1)/size);
            SceneWorkers.ForRows(0,jobs,SceneWorkers.Options(ct,jobs,40),index=>
            {
                int x0=index%across*size,y0=index/across*size;
                int x1=Min(width,x0+size),y1=Min(height,y0+size);
                float left=float.MaxValue,right=float.MinValue,bottom=left,top=right;
                for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)
                {
                    var p=grid.Points[y*width+x];
                    left=Min(left,p.East);right=Max(right,p.East);
                    bottom=Min(bottom,p.North);top=Max(top,p.North);
                }
                for(int j=0;j<emitters.Length;j++)
                {
                    ref readonly var e=ref emitters[j];
                    double reach=e.Radius/e.XRatio;
                    if(e.East+reach<left || e.East-reach>right || e.North+e.Radius<bottom || e.North-e.Radius>top)continue;
                    bool blocked=false;
                    for(int y=y0;y<y1;y++)for(int k=y*width+x0;k<y*width+x1;k++)
                    {
                        if((flags[k]&e.Team)!=0 && items.Length>12)continue;
                        ref readonly var p=ref grid.Points[k];
                        double dx=(p.East-e.East)*e.XRatio,dy=p.North-e.North;
                        if(dx*dx+dy*dy>e.Radius*e.Radius)continue;
                        var at=view.Area.Offset(p.East,p.North);
                        double ground=e.Surface.Sample(at.Lat,at.Lon,out var step);
                        if(step<=0){flags[k]|=Unknown;continue;}
                        double rise=ground+target-e.Height;
                        if(dx*dx+dy*dy+rise*rise>e.Radius*e.Radius)continue;
                        double margin=e.Horizon.Clearance(dx,dy,rise);
                        if(double.IsNaN(margin)){flags[k]|=Unknown;continue;}
                        if(margin>=-.001)flags[k]|=e.Team;
                        else {flags[k]|=Blocked;blocked=true;}
                    }
                    if(blocked && hidden[j]==0)Interlocked.Exchange(ref hidden[j],1);
                }
            });
            return hidden.Sum();
        }
    }

    static BitmapSource? PaintCoverage(RangeView view,GroundMap grid,byte[] cells,RangeRequest request,CancellationToken ct,bool preview)
    {
        var mask=request.Paint;
        var red=request.Red;
        var blue=request.Items.FirstOrDefault(i=>i.Paint!=red).Paint;
        int width=grid.Width,height=grid.Height;
        // Only the output bitmap changes size during a gesture. The ground
        // sample positions and full-range profiles above remain unchanged.
        int w=preview?width:Clamp((int)Ceiling(view.Width),width,request.Interactive?Max(width,960):Max(width,1920));
        int h=Max(1,(int)Round(view.Height*w/view.Width));
        int[] xs=new int[w];
        for(int x=0;x<w;x++)xs[x]=(int)((x+.5)*width/w);
        int Tint(Envelope? e,bool line)=>e==null?0:InkPixel(e.Color,e.Opacity*(line?5:1));
        var fills=new[]{0,Tint(red,false),Tint(blue,false),Over(Tint(red,false),Tint(blue,false))};
        var edges=new[]{0,Tint(red,true),Tint(blue,true),Over(Tint(red,true),Tint(blue,true))};
        int yellow=mask==null?0:InkPixel(mask.Color,mask.Alpha*.55);
        int stripe=mask==null?0:InkPixel(mask.Color,mask.Alpha*3.5);
        int Value(int k)=>CoverageKind(cells[k]);
        var output=MapScratch<int>.Pool.Rent(w*h);
        try
        {
            Array.Clear(output,0,w*h);
            if(!SceneWorkers.ForRows(0,h,SceneWorkers.Options(ct,h,35),PaintRow))return null;
            var image=BitmapSource.Create(w,h,96,96,PixelFormats.Pbgra32,null,output,w*4);
            image.Freeze();
            return image;
        }
        finally { MapScratch<int>.Pool.Return(output); }

        void PaintRow(int y)
        {
            int row=(int)((y+.5)*height/h)*width;
            int up=y>0?(int)((y-.5)*height/h)*width:row;
            int down=y+1<h?(int)((y+1.5)*height/h)*width:row;
            double b=(y+.5)*view.Height/h;
            for(int x=0;x<w;x++)
            {
                int col=xs[x],kind=Value(row+col);
                if(kind==0)continue;
                bool line=(x>0 && Value(row+xs[x-1])!=kind) || (x+1<w && Value(row+xs[x+1])!=kind) ||
                    Value(up+col)!=kind || Value(down+col)!=kind;
                if(kind!=Blocked)output[y*w+x]=line?edges[kind]:fills[kind];
                else if(mask!=null)
                {
                    double a=(x+.5)*view.Width/w;
                    bool horizontal=Value(up+col)!=kind || Value(down+col)!=kind;
                    output[y*w+x]=line && (horizontal?a:b)%14<8 ? stripe:yellow;
                }
            }
        }
    }
}
