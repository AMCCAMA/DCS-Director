using static Director.RangeRenderer;
using static System.Math;
namespace Director;

public sealed partial class MapPane
{
    VisibilityOptions visibilityOptions=new();
    internal void SetVisibility(VisibilityOptions options)
    {
        if(visibilityOptions==options)return;
        visibilityOptions=options;
        ResetRanges();Overlay();
    }

    readonly RangeFrames rangeFrames;
    readonly List<RangeItem> rangeItems=[];
    internal int RangePreviewUpdates=>rangeFrames.PreviewUpdates;
    internal int RangeUpdates=>rangeFrames.Updates;
    internal bool RangesCurrent=>rangeFrames.Current;
    internal Task RangePending=>rangeFrames.Pending;

    // This is the live, UI-thread drawing including any preview transform.
    internal Drawing? RangeOverlayDrawing()=>rangeFrames.Drawing;

    // Test the projected bounds conservatively, including oblique perspective,
    // vertical exaggeration and spheres with centres outside the viewport.
    bool RangeOnScreen(CameraView cam,Geo pos,double h,double r,double pad)
    {
        var center=cam.Project(pos,h);
        double x=Presented.X(pos),y=Presented.Y(pos);
        double k=2*cam.Aperture/Presented.Width;
        double den=1+((x*cam.SinR+y*cam.CosR)*cam.CosP-(h-cam.Z)*Vertical*cam.SinP)*k;
        double horizontal=Max(1,Nav.XScale(Presented.Center.Lat)/Nav.XScale(pos.Lat));
        double reach=Max(horizontal,Vertical)*r;
        double depth=Max(.02,den+reach*k);
        double w=ActualWidth*.5+5+pad,ht=ActualHeight*.5+5+pad;
        return (Abs(center.X-ActualWidth*.5)*Max(.02,den)<=w*depth+horizontal*r*cam.Scale &&
                Abs(center.Y-ActualHeight*.5)*Max(.02,den)<=ht*depth+reach*cam.Scale);
    }

    // The same guard band is used when collecting sites and rasterizing them.
    // This includes a range about to enter even if its centre is off screen.
    double RangePadding=>!Depth && !visibilityOptions.Ground
        ?0:Ranges.Selection || visibilityOptions.Draped(Depth)?Min(420,Ceiling(Max(ActualWidth,ActualHeight)*.14)):
            Min(128,Floor(Min(ActualWidth,ActualHeight)*.1));

    void PresentRanges(DrawingContext dc,CameraView cam,Elevation surface,List<RangeItem> items,double pad)
    {
        if(items.Count==0 || ActualWidth<=0 || ActualHeight<=0)
        {
            rangeFrames.Reset();
            return;
        }
        bool dense=items.Count>64;
        var mask=Depth || visibilityOptions.Ground ? shadowPaint:null;
        // Draw a guard band so the retained image covers newly exposed edges
        // while the next background projection is still running.
        double width=ActualWidth+2*pad,height=ActualHeight+2*pad;
        double dpi=RangeFrames.Scale(VisualTreeHelper.GetDpi(this).PixelsPerDip,Depth,interactive,
            dense,items.Count,width,height,ActualWidth);
        var view=new RangeView(cam,surface,Presented,width,height,Vertical,dpi,Depth,dense,pad,
            !Depth && mask!=null && items.Count>1){Analysis=rangeFrames.Analysis};
        // Freeze the item list only when the scene changes. Never let a
        // background job see the mutable collection used for hit filtering.
        var request=rangeFrames.Request;
        string? selection=RangeSelectionId, session=Live?State?.Session:null;
        if(request==null || request.View!=view || request.Filter!=Ranges || request.Selection!=selection ||
           request.Live!=Live || request.Session!=session || request.Options!=visibilityOptions ||
           request.Paint!=mask || request.Interactive!=interactive ||
           !System.Runtime.InteropServices.CollectionsMarshal.AsSpan(items).SequenceEqual(request.Items))
            request=new(view,items.ToArray(),Live,mask,Ranges,selection,session,visibilityOptions,interactive,RedEnvelope);
        rangeFrames.Present(dc,request,watching);
    }
}

// Owned by the UI dispatcher. Workers only receive immutable requests,
// the last completed frame and a token. No window or map reference crosses
// the boundary. The retained node keeps its original order among WPF layers.
internal sealed class RangeFrames(Action redraw,Action<string> report,OverlaySlot slot)
{
    // The transparent overlay has a separate pixel budget from the DEM.
    // Preview reservations and real poses must choose the same resolution.
    internal static double Scale(double dpi,bool depth,bool moving,bool dense,int count,double width,
        double height,double viewport)
    {
        if(depth)
        {
            double budget=moving ? (dense?580000:980000) : (dense?1550000:2900000);
            dpi=Min(dpi,Sqrt(budget/(width*height)));
        }
        if(dense || moving && count>12)dpi=Min(dpi,Max(.4,(moving && dense?800:moving?1100:1440)/viewport));
        return dpi;
    }
    readonly DrawingGroup drawing=new();
    readonly MatrixTransform transform=new();
    CancellationTokenSource? work,prime;
    RangeRequest? preview;
    RangeFrame? reusableShapes;
    RangeTerrain? analysis;
    Atlas? atlas;
    bool wheelActive;
    ImageDrawing? gpuImage;

    internal RangeFrame? Ready {get;private set;}
    internal RangeRequest? Request {get;private set;}
    internal Task Pending {get;private set;}=Task.CompletedTask;
    internal int Updates {get;private set;}
    internal int PreviewUpdates {get;private set;}
    internal int Cut {get;private set;}
    internal int Shaded {get;private set;}
    internal bool Current=>ReferenceEquals(Request,Ready?.Source) &&
        (Ready==null || Ready.Picture!=null || gpuImage!=null);
    internal bool HasPreview=>preview!=null;
    internal bool PreviewCurrent=>preview!=null && ReferenceEquals(preview,Request);
    internal Matrix Placement=>transform.Matrix;
    internal Drawing? Drawing=>drawing.Children.Count==0?null:drawing;

    internal void SetAtlas(Atlas source)
    {
        CancelPrime();
        Reset();
        atlas=source;
        analysis=null;
    }
    internal RangeTerrain Analysis
    {
        get
        {
            if(atlas==null)throw new InvalidOperationException("No range terrain");
            if(analysis==null || !analysis.Current(atlas))analysis=new(atlas);
            return analysis;
        }
    }
    internal void ReleaseIdleGrids()
    {
        if(Pending.IsCompleted && prime==null)analysis?.ReleaseGrids();
    }

    internal void CancelPrime()=>prime?.Cancel();
    internal async Task Prime(Geo at,double radius)
    {
        var terrain=Analysis;
        using var owner=prime=new CancellationTokenSource();
        try { await Task.Run(()=>terrain.For(at,radius,owner.Token)); }
        catch(Exception ex){System.Diagnostics.Trace.WriteLine(ex);}
        finally {if(prime==owner)prime=null;}
    }

    internal void Reset(CameraView? reuseAt=null)
    {
        // A filtered target list can reuse geometry, never the old picture.
        if(Request==null && reusableShapes==null && Ready==null)return;
        work?.Cancel();
        reusableShapes=reuseAt!=null && Ready is {Coverage:null} frame && frame.Source.View.Camera==reuseAt ? frame : null;
        Ready=null;
        Request=preview=null;
        Cut=Shaded=0;
        drawing.Children.Clear();
        gpuImage=null;
        if(RendererOptions.GpuRanges)slot.Reset();
    }

    static bool SameScope(RangeRequest old,RangeRequest next)=>
        old.Filter==next.Filter && old.Selection==next.Selection &&
        old.Live==next.Live && old.Session==next.Session && old.Options==next.Options &&
        old.View.Depth==next.View.Depth && old.View.Analysis==next.View.Analysis;

    internal void Present(DrawingContext dc,RangeRequest request,bool wheel)
    {
        wheelActive=wheel;
        if(!ReferenceEquals(Request,request))
        {
            if(Request is {} active && !SameScope(active,request))Reset();
            bool reposition=Request==null || Request.View!=request.View ||
                (Request.Paint==null)!=(request.Paint==null);
            Request=request;
            if(reposition)UpdateDrawing(request);
            if(work==null || work.IsCancellationRequested)
                Pending=Build(work=new CancellationTokenSource());
        }
        dc.DrawDrawing(drawing);
    }

    void UpdateDrawing(RangeRequest request)
    {
        Drawing? picture=Ready?.Picture ?? (Drawing?)gpuImage;
        if(Ready is {} frame && picture!=null && frame.Source.Live==request.Live &&
           (frame.Source.Paint==null)==(request.Paint==null) && TryPlacement(frame,request.View,out var matrix))
        {
            preview=null;
            Swap(picture,matrix);
            Cut=frame.Cut;
            Shaded=frame.Shaded;
            return;
        }
        Cut=Shaded=0;
        if(ReferenceEquals(preview,request))return;
        Swap(PreviewRanges(request,Ready),Matrix.Identity);
        preview=request;
        PreviewUpdates++;
    }

    void Swap(Drawing picture,Matrix placement)
    {
        transform.Matrix=placement;
        if(drawing.Transform!=transform)drawing.Transform=transform;
        var children=drawing.Children;
        if(children.Count==0)children.Add(picture);
        else if(children[0]!=picture)children[0]=picture;
    }

    // A lateral pan can shear a draped height slice. An upright volume needs
    // a fresh preview outside the narrow scale and shear tolerances below.
    static bool TryPlacement(RangeFrame ready,RangeView next,out Matrix matrix)
    {
        var old=ready.Source.View;
        var cam=next.Camera;
        matrix=Matrix.Identity;
        if(old.Camera==cam)return true;
        double scale=cam.Scale/old.Camera.Scale;
        if(scale is <.7 or >1.6 || old.Depth &&
            (old.Camera.SinR*cam.SinR+old.Camera.CosR*cam.CosR<.997 ||
             old.Camera.SinP*cam.SinP+old.Camera.CosP*cam.CosP<.997 ||
             old.Vertical!=next.Vertical))return false;
        var p=cam.Project(old.Area.Center,old.Camera.Z);
        var dx=cam.Project(old.Camera.OnPlane(1,0,old.Camera.Z),old.Camera.Z)-p;
        var dy=cam.Project(old.Camera.OnPlane(0,1,old.Camera.Z),old.Camera.Z)-p;
        bool planePan=ready.Coverage!=null && old.Camera.SinP==cam.SinP &&
            old.Camera.SinR==cam.SinR && old.Camera.CosR==cam.CosR && scale==1;
        if(old.Depth && !planePan && (Abs(Vector.Multiply(dx,dy))>.05*dx.Length*dy.Length ||
           dx.Length>dy.Length*1.08 || dy.Length>dx.Length*1.08))return false;
        var start=p-dx*(old.Width*.5-old.Pad)-dy*(old.Height*.5-old.Pad);
        matrix=new(dx.X,dx.Y,dy.X,dy.Y,start.X,start.Y);
        // All four viewport corners must remain inside the original picture.
        var inverse=matrix;
        if(!inverse.HasInverse)return false;
        inverse.Invert();
        var viewport=new Rect(0,0,next.Width-2*next.Pad,next.Height-2*next.Pad);
        viewport.Transform(inverse);
        return old.Bounds.Contains(viewport);
    }

    bool CanCarry(RangeRequest request,RangeFrame previous)
    {
        var from=previous.Source.View;
        var to=request.View;
        if(preview!=null || !request.Interactive || from.Pad==0 || from.Camera.Aperture!=0 || to.Camera.Aperture!=0 ||
            previous.Source.Paint!=request.Paint ||
            !from.SameTerrain(to) || from.Vertical!=to.Vertical || from.Camera.Scale!=to.Camera.Scale ||
            from.Camera.SinR!=to.Camera.SinR || from.Camera.CosR!=to.Camera.CosR ||
            from.Camera.SinP!=to.Camera.SinP || from.Width!=to.Width || from.Height!=to.Height ||
            !request.Items.AsSpan().SequenceEqual(previous.Source.Items))return false;
        // Orthographic panning is affine. Refresh ahead of the guard band.
        // Oblique perspective requires a fresh projection even for a pan.
        var m=transform.Matrix;
        return Max(Abs(m.OffsetX),Abs(m.OffsetY))<from.Pad*.55;
    }

    // The image is inserted in place of the old range bitmap, not baked
    // into terrain. Fog, labels, units and trails retain their WPF order.
    async Task<bool> Publish(RangeOverlayFrame overlay,RangeFrame frame,int input,CancellationToken token)
    {
        // The surface-loss callback outlives the pending GPU job. Do not
        // capture the uploaded cell, depth or ink buffers in that callback.
        var result=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if(!slot.Submit(overlay,PresentImage))return false;
        using var cancel=token.Register(()=>result.TrySetResult(false));
        return await result.Task;

        void PresentImage(ImageSource? image)
        {
            if(image==null)
            {
                result.TrySetResult(false);
                SurfaceLost();
                return;
            }
            if(token.IsCancellationRequested || Request is not {} current || frame.Source.View.Analysis?.Current(atlas)==false)
            {
                result.TrySetResult(false);
                return;
            }
            gpuImage??=new ImageDrawing();
            gpuImage.Rect=frame.Source.View.Bounds;
            gpuImage.ImageSource=image;
            Apply(frame,current,input);
            result.TrySetResult(true);
        }
    }

    void SurfaceLost()
    {
        if(gpuImage==null)return;
        gpuImage=null;
        if(Request is not {} current || Ready?.Picture!=null)return;
        UpdateDrawing(current);
        if(work==null || work.IsCancellationRequested)
            Pending=Build(work=new CancellationTokenSource(),cpuOnly:true);
    }

    void Apply(RangeFrame frame,RangeRequest current,int input)
    {
        if(frame.Picture!=null && gpuImage!=null)
        {
            gpuImage=null;
            slot.Reset();
        }
        Updates++;
        Ready=frame;
        using(RenderTrace.Measure("range.apply",input))UpdateDrawing(current);
    }

    // At most one in-flight build plus the latest desired pose. No queue
    // of old mouse moves. Disabled layers never publish a late result.
    async Task Build(CancellationTokenSource owner,bool cpuOnly=false)
    {
        var token=owner.Token;
        try
        {
            while(Request is {} request && !token.IsCancellationRequested)
            {
                var previous=Ready??reusableShapes;
                reusableShapes=null;
                if(Ready!=null && CanCarry(request,Ready))return;
                // The current pose already has a projected preview. Coalesce
                // full passes which would otherwise finish several cameras
                // late. Never postpone the first analysis of a visible site.
                if(!cpuOnly && request.Interactive && request.View.Depth && RendererOptions.GpuRanges &&
                   request.Paint!=null && !request.Options.Draped(true) && request.Items.Length>12 &&
                   Ready!=null && request.View.Analysis is {} analysis && slot.Enabled)
                {
                    for(int i=0;i<4 && request.Interactive;i++)
                    {
                        if(request.Items.Any(item=>!item.Moving && item.Key.Steps>1 &&
                            analysis.CachedVolume(item.Key)==null))break;
                        if(!await SceneWorkers.Completed(Task.Delay(22,token)) || token.IsCancellationRequested)return;
                        if(Request is not {} latest)return;
                        if(latest.View.Camera==request.View.Camera){request=latest;break;}
                        request=latest;
                    }
                }
                else if(request.Interactive && request.View.Dense && Ready!=null && wheelActive)
                {
                    if(!await SceneWorkers.Completed(Task.Delay(60,token)) || token.IsCancellationRequested)return;
                    if(Request is not {} latest)return;
                    request=latest;
                }
                int input=RenderTrace.RequestId;
                bool direct=!cpuOnly && RendererOptions.GpuRanges && request.View.Depth &&
                    request.Paint!=null && !request.Options.Draped(true) && slot.Enabled;
                if(direct && !request.Interactive && Ready==null)
                {
                    var v=request.View;
                    double dpi=Scale(v.Dpi,true,true,v.Dense,request.Items.Length,v.Width,v.Height,v.Width-2*v.Pad);
                    if(dpi<v.Dpi)slot.WarmPreview((int)Ceiling(dpi*v.Width),(int)Ceiling(dpi*v.Height));
                }
                RangeOverlayFrame? overlay=null;
                var frame=await Task.Run(()=>
                {
                    RenderTrace.SetWorkerOrigin(input);
                    using var timing=RenderTrace.Measure("range.render",input);
                    return RenderRanges(request,previous,token,direct,out overlay);
                });
                if(frame==null || token.IsCancellationRequested || Request==null)return;
                if(overlay!=null && request.View.Analysis?.Current(atlas)!=false)
                {
                    if(!ReferenceEquals(request,Request) && !TryPlacement(frame,Request.View,out _))
                    {
                        // A newer camera already has its exact preview.
                        // Do not upload an obsolete image or disturb the
                        // corresponding world-space coverage cache.
                        RenderCounters.Count("range.superseded");
                        continue;
                    }
                    bool shown=await Publish(overlay,frame,input,token);
                    if(token.IsCancellationRequested || Request==null)return;
                    if(shown && gpuImage!=null)
                    {
                        if(ReferenceEquals(request,Request))return;
                        continue;
                    }
                    RenderCounters.Count("range.fallback.cpu");
                    var shapes=frame.Shapes;
                    frame=await Task.Run(()=>PaintRanges(request,shapes,token));
                    if(frame==null || token.IsCancellationRequested || Request==null)return;
                }
                if(request.View.Analysis is {} terrain && !terrain.Current(atlas))
                {
                    if(Request.View.Analysis!=terrain)continue;
                    Reset();redraw();return;
                }
                Apply(frame,Request,input);
                if(ReferenceEquals(request,Request))return;
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) {}
        catch(Exception ex)
        {
            if(!token.IsCancellationRequested)
            {
                Reset();
                report(Ui.T("攻击范围绘制失败  ")+ex.Message);
            }
        }
        finally
        {
            if(work==owner)work=null;
            owner.Dispose();
        }
    }
}
