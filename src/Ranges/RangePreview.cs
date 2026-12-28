using static System.Math;
using System.Runtime.CompilerServices;
namespace Director;

internal static partial class RangeRenderer
{
    // The input thread may project existing world samples, never read a
    // file, wait for an analysis tile or recompute a horizon. Keep the
    // resulting picture separate from the authoritative full-resolution one.
    static readonly ConditionalWeakTable<RangeVolume,RangeVolume> previews=new(),densePreviews=new();
    static RangeVolume Subsample(RangeVolume volume,int stride)
    {
        int rays=volume.Columns.Length/(volume.Bands+1)/stride;
        int bands=volume.Bands/stride,gaps=volume.GapBands/stride;
        var columns=new Column3D[rays*(bands+1)];
        var air=new AirGap[rays*(gaps+1)];
        for(int i=0;i<rays;i++)
        {
            for(int j=0;j<=bands;j++)
                columns[i*(bands+1)+j]=volume.Columns[(i*(volume.Bands+1)+j)*stride];
            for(int j=0;j<=gaps;j++)
                air[i*(gaps+1)+j]=volume.Gaps[(i*(volume.GapBands+1)+j)*stride];
        }
        return new(bands,columns,gaps,air,volume.Altitude);
    }

    internal static DrawingGroup PreviewRanges(RangeRequest request,RangeFrame? previous)
    {
        using var timing=RenderTrace.Measure("range.preview");
        var original=request.View;
        bool slice=request.Options.Draped(original.Depth);
        bool dense=request.Items.Length>16;
        double pad=original.Pad;
        double dpi=Min(original.Dpi,(dense?416:720)/Max(original.Width,original.Height));
        var view=original with {Dpi=dpi};
        var picture=new DrawingGroup();
        var shapes=new Dictionary<RangeKey,RangeShape>();
        var models=new Dictionary<RangeKey,RangeVolume>();
        var profiles=new Dictionary<RangeKey,(RangeHorizon Profile,SightSurface Data)>();
        var items=new List<RangeItem>();
        var waiting=new List<RangeItem>();
        foreach(var item in request.Items)
        {
            var key=item.Key;
            if(slice)
            {
                if(previous?.Coverage?.Profiles.GetValueOrDefault(key) is {} horizon &&
                   view.Analysis?.For(key.At,key.Radius,default,cachedOnly:true) is {} data)
                    profiles[key]=(horizon,data);
                else {waiting.Add(item);continue;}
            }
            else if(!shapes.ContainsKey(key) && !models.ContainsKey(key))
            {
                if(key.Steps==0)shapes.Add(key,new(null,PlanCircle(view,key)));
                else
                {
                    var volume=previous?.Shapes.GetValueOrDefault(key)?.Volume??
                        (request.Interactive?view.Analysis?.CachedVolume(key):null);
                    if(volume==null){waiting.Add(item);continue;}
                    var small=dense?densePreviews.GetValue(volume,v=>Subsample(v,8)):
                        previews.GetValue(volume,v=>Subsample(v,4));
                    models[key]=small;
                }
            }
            items.Add(item);
        }
        if(models.Count>0)
        {
            var pairs=models.ToArray();
            var projected=new RangeShape[pairs.Length];
            void Project(int i)
            {
                var (key,small)=pairs[i];
                var reduced=key with {Steps=small.Columns.Length/(small.Bands+1),Altitude=small.Altitude};
                projected[i]=new(null,ProjectVolume(view,reduced,small,request.Paint!=null,default));
            }
            if(pairs.Length==1)Project(0);
            else SceneWorkers.ForRows(0,pairs.Length,SceneWorkers.Options(default,pairs.Length,35),Project);
            for(int i=0;i<pairs.Length;i++)shapes.Add(pairs[i].Key,projected[i]);
        }
        using(var dc=picture.Open())
        {
            if(items.Count>0)
            {
                var fast=request with {View=view,Items=items.ToArray(),Interactive=true};
                if(slice)
                {
                    if(TerrainCoverage(fast,null,default,profiles) is {} layer)dc.DrawDrawing(layer.Picture);
                }
                else if(RasterRanges(fast,shapes,default,out _,out _) is {} image)
                    dc.DrawImage(image,view.Bounds);
            }
            // A newly entering site has no analysed shadow yet. Only show
            // its nominal reference ring until the actual volume is ready.
            foreach(var item in waiting)
            {
                var key=item.Key;
                var cam=view.Camera;
                var center=key.At;
                double z=key.HeightOn(view.Surface);
                if(!view.Depth)
                {
                    dc.DrawEllipse(null,item.Paint.Dash,cam.Project(center,0),key.Radius*cam.Scale,key.Radius*cam.Scale);
                    continue;
                }
                var ring=new StreamGeometry();
                var projection=new RangeProjection(view,key with {Altitude=z});
                using(var path=ring.Open())
                {
                    bool started=false;
                    for(int i=0;i<=48;i++)
                    {
                        var (s,c)=SinCos(2*PI*i/48);
                        var point=projection.PointAt(projection.Axes(key.Radius*c,key.Radius*s),0,out _,out double w);
                        if(w<NearW){started=false;continue;}
                        point-=new Vector(pad,pad);
                        if(!started)path.BeginFigure(point,false,false);
                        else path.LineTo(point,true,false);
                        started=true;
                    }
                }
                ring.Freeze();
                dc.DrawGeometry(null,item.Paint.Dash,ring);
            }
        }
        picture.Freeze();
        return picture;
    }
}
