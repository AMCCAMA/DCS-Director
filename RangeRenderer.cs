using System.Windows.Media.Imaging;
using static System.Math;
namespace Director;

internal static partial class RangeRenderer
{
    // Steps=0 is a nominal circle, 1 a height slice, higher values the
    // azimuth sampling count of the same volume in either projection.
    internal readonly record struct RangeKey(Geo At,double Altitude,double Radius,int Steps)
    {
        internal bool Agl {get;init;}
        internal double HeightOn(SightSurface data)
        {
            double ground=data.Height(At);
            return Agl?ground+Altitude:Max(ground,Altitude);
        }
    }
    internal readonly record struct RangeItem(RangeKey Key,Envelope Paint,bool Draft,bool Moving);
    internal readonly record struct RangeView(CameraView Camera,Elevation Surface,View Area,double Width,double Height,double Vertical,double Dpi,bool Depth=false,bool Dense=false,double Pad=0,bool MergedShadows=false)
    {
        internal RangeTerrain? Analysis {get;init;}
        internal SightSurface? TerrainAt(RangeKey key,CancellationToken ct)=>
            Analysis==null ? new SightSurface(Surface) : Analysis.For(key.At,key.Radius,ct);
        internal bool SameTerrain(RangeView other)=>Analysis!=null ? Analysis==other.Analysis :
            other.Analysis==null && Surface==other.Surface;
        internal Point Project(Geo at,double height)=>Camera.Project(at,height)+new Vector(Pad,Pad);
        internal Rect Bounds=>new(-Pad,-Pad,Width,Height);
    }
    internal sealed record RangeRequest(RangeView View,RangeItem[] Items,bool Live,ShadowPaint? Paint,
        RangeFilter Filter,string? Selection,string? Session,VisibilityOptions Options,bool Interactive,Envelope Red);
    internal sealed record RangeShape(RangeVolume? Volume,Shell Mesh);
    internal sealed record FixedLayer(RangeItem[] Items,BitmapSource Pixels,int Cut,int Shaded);
    // A direct frame carries world and projected geometry, but never its
    // mutable dispatcher-owned D3DImage back to a worker.
    internal sealed record RangeFrame(RangeRequest Source,Dictionary<RangeKey,RangeShape> Shapes,DrawingGroup? Picture,
        int Cut,int Shaded,FixedLayer? Fixed,GroundCoverage? Coverage=null);

    internal sealed class Envelope
    {
        internal readonly Brush Fill,Solid;
        internal readonly Color Color;
        internal readonly double Opacity;
        internal readonly Pen Edge,Grid,Dash;
        internal Envelope(Color c,int transparency)
        {
            SolidColorBrush Brush(double a)
            {
                var b=new SolidColorBrush(Color.FromArgb((byte)Clamp(Round(a*255),0,255),c.R,c.G,c.B));
                b.Freeze();return b;
            }
            Color=c;
            double opacity=1-transparency/100d;
            Opacity=opacity;Solid=Brush(1);Fill=Brush(opacity);
            double line=Min(1,opacity*7);
            Edge=new(Brush(line),2);
            Grid=new(Brush(.72*line),1.2);
            Dash=new(Brush(line),1.7){DashStyle=DashStyles.Dash};
            Edge.Freeze();Grid.Freeze();Dash.Freeze();
        }
    }

    internal sealed record ShadowPaint(Color Color,double Alpha);

    internal sealed record Shell(RangePath Body,RangePath Boundary,RangePath Grid,
        RangePath Shadow,RangePath ShadowLines,int CutEdges,ShadowDepth? Depth=null);

    internal static RangeFrame? RenderRanges(RangeRequest request,RangeFrame? previous,CancellationToken token,
        bool direct,out RangeOverlayFrame? overlay)
    {
        overlay=null;
        if(token.IsCancellationRequested)return null;
        if(request.Options.Draped(request.View.Depth))return TerrainCoverage(request,previous,token);
        var view=request.View;
        var items=request.Items;
        var shapes=new Dictionary<RangeKey,RangeShape>(items.Length);
        var keys=items.Select(x=>x.Key).Distinct().ToArray();
        var stationary=items.Where(x=>!x.Moving).Select(x=>x.Key).ToHashSet();
        if(keys.Length>16)keys=keys.OrderBy(k=>RangeTerrain.NearCell(k.At).Center.Lat)
            .ThenBy(k=>RangeTerrain.NearCell(k.At).Center.Lon).ToArray();
        var results=new RangeShape?[keys.Length];
        var cached=previous!=null && view.SameTerrain(previous.Source.View) ? previous.Shapes : null;
        bool reuse=previous?.Source.View==view && (previous.Source.Paint==null)==(request.Paint==null);
        // Parallel.For normally starts in several distant partitions. Claim
        // sorted keys in order so neighbours share a pending or hot DEM cell.
        // The destination and compositing order remain keyed by original index.
        bool ordered=keys.Length>16 && !RendererOptions.DisableRangeReuse;
        int cursor=-1;
        // The UI projects cached columns in parallel during a gesture. Do
        // not let speculative high-detail work saturate that same pool.
        int concurrency=direct && request.Interactive?4:12;
        SceneWorkers.ForRows(0,keys.Length,new ParallelOptions {CancellationToken=token,
            MaxDegreeOfParallelism=Min(concurrency,SceneWorkers.Count(keys.Length,50))},i=>
        {
            if(ordered)i=Interlocked.Increment(ref cursor);
            var key=keys[i];
            var old=cached?.GetValueOrDefault(key);
            if(reuse && old!=null){results[i]=old;return;}
            if(key.Steps==0)
            {
                results[i]=new(null,PlanCircle(view,key));
                return;
            }
            var volume=old?.Volume;
            if(volume==null && view.Analysis is {} terrain)
            {
                volume=terrain.Volume(key,stationary.Contains(key),keys.Length<6,token);
                if(volume==null)return;
            }
            else if(volume==null)
            {
                if(view.TerrainAt(key,token) is not {} data)return;
                volume=RangeVolume.Build(data,key with {Altitude=key.HeightOn(data)},token);
            }
            if(!token.IsCancellationRequested)results[i]=new(volume,ProjectVolume(view,key with {Altitude=volume.Altitude},volume,request.Paint!=null,token));
        });
        if(token.IsCancellationRequested)return null;
        for(int i=0;i<keys.Length;i++)
        {
            if(results[i] is not {} shape)return null;
            shapes.Add(keys[i],shape);
        }
        if(direct && shapes.Values.Any(shape=>shape.Mesh.Depth!=null))
        {
            var plan=new PaintPlan(request,shapes);
            overlay=PackOverlay(plan,token);
            if(token.IsCancellationRequested)return null;
            if(overlay!=null)return new(request,shapes,null,plan.Cut,plan.Shaded,null);
            RenderCounters.Count("range.fallback.complexity");
        }
        return PaintRanges(request,shapes,token,previous,reuse);
    }

    // On device failure, use the exact same shapes. No repeated terrain
    // reads, line-of-sight tests or projection work are required.
    internal static RangeFrame? PaintRanges(RangeRequest request,Dictionary<RangeKey,RangeShape> shapes,
        CancellationToken token,RangeFrame? previous=null,bool reuse=false)
    {
        var view=request.View;
        var items=request.Items;
        int cut=0,shaded=0;
        var picture=new DrawingGroup();
        FixedLayer? still=null;
        using(var dc=picture.Open())
        {
            // A visible shadow requires a single union across all contacts.
            // Otherwise cache the stationary layer independently.
            var bounds=view.Bounds;
            var foreground=request;
            if(request.Paint==null && items.Any(i=>i.Moving) && items.Any(i=>!i.Moving))
            {
                var fixedItems=items.Where(i=>!i.Moving).ToArray();
                if(reuse && previous?.Fixed is {} layer && previous.Source.Paint==request.Paint &&
                    fixedItems.AsSpan().SequenceEqual(layer.Items))
                    still=layer;
                else
                {
                    var image=RasterRanges(request with {Items=fixedItems},shapes,token,out int a,out int b);
                    if(image==null)return null;
                    still=new(fixedItems,image,a,b);
                }
                dc.DrawImage(still.Pixels,bounds);
                foreground=request with {Items=items.Where(i=>i.Moving).ToArray()};
            }
            var raster=RasterRanges(foreground,shapes,token,out cut,out shaded);
            if(raster==null)return null;
            dc.DrawImage(raster,bounds);
            if(still!=null){cut+=still.Cut;shaded+=still.Shaded;}
        }
        picture.Freeze();
        return new(request,shapes,picture,cut,shaded,still);
    }
}
