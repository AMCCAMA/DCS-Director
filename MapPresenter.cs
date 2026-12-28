using System.Threading.Channels;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Director;

// One device and one render thread. Each layer has one replaceable pending
// frame. Only the UI dispatcher owns the images and commits an exact pose.
internal sealed class MapPresenter : IDisposable
{
    readonly Channel<bool> wake=Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1){SingleReader=true,FullMode=BoundedChannelFullMode.DropWrite});
    readonly Dispatcher ui=Dispatcher.CurrentDispatcher;
    readonly FrameSurface screen;
    readonly OverlayMailbox[] overlays;
    readonly Action ready,lost;
    readonly Func<OverlayMailbox,OverlayMailbox.Job?> prepareUnits;
    readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly string adapter;
    readonly int width,height;
    MapSceneFrame? pending,warmup;
    volatile MapSceneFrame? current;
    MapSceneFrame? visible;
    SceneTile? tile,previous,background;
    volatile bool stopped;

    internal Task Finished=>finished.Task;
    internal ImageSource Source=>screen.Image;
    internal bool Available=>!stopped;
    internal OverlayMailbox? Layer(int index)=>!stopped && overlays[index].Available?overlays[index]:null;

    internal MapPresenter(FrameSurfaceHost surfaces,string adapter,int width,int height,Action ready,Action lost,
        Func<OverlayMailbox,OverlayMailbox.Job?> prepareUnits)
    {
        this.adapter=adapter;
        this.width=width;
        this.height=height;
        this.ready=ready;
        this.lost=lost;
        this.prepareUnits=prepareUnits;
        screen=new(surfaces,width,height,Fail);
        overlays=[new(surfaces,"range",Signal,keepPreview:true),new(surfaces,"units",Signal)];
        new Thread(Run){IsBackground=true,Name="DCS Director D3D11 map"}.Start();
    }

    internal bool Matches(string card,int w,int h)=>adapter==card && w==width && h==height;
    void Signal()=>wake.Writer.TryWrite(true);

    internal bool Submit(Terrain scene,Model3DGroup model,CameraView camera,View view,double vertical,
        Terrain? back,Model3DGroup? behind)
    {
        if(stopped)return false;
        Interlocked.Exchange(ref warmup,null);
        if(tile==null || !tile.Matches(scene,model))
        {
            var next=previous!=null && previous.Matches(scene,model) ? previous :
                background!=null && background.Matches(scene,model)?background:new SceneTile(scene,model);
            previous=tile!=null && tile.CanKeep(next) ? tile:null;
            tile=next;
        }
        float[] Constants(Terrain sheet)=>GpuTerrain.CameraConstants(
            new Terrain.Still(sheet,camera,view,vertical,width,height,true),sheet.Bounds,sheet.Texture.PixelWidth);
        MapBackdrop? underlay=null;
        if(back!=null && behind!=null)
        {
            if(background==null || !background.Matches(back,behind))
                background=previous!=null && previous.Matches(back,behind) ? previous : new SceneTile(back,behind);
            underlay=new(background,Constants(back));
        }
        else if(background!=null && (background.Payload>16L<<20 || !background.Compatible(tile)))background=null;
        var constants=Constants(scene);
        if(current is {} last && last.Tile==tile && last.Camera.AsSpan().SequenceEqual(constants) &&
            (underlay==null && last.Behind==null || underlay!=null && underlay.Tile==last.Behind?.Tile &&
             underlay.Camera.AsSpan().SequenceEqual(last.Behind.Camera)))
            return ReferenceEquals(visible,last);

        current=new(tile,constants,RenderTrace.RequestId){Behind=underlay};
        RenderCounters.Count("submitted");
        if(Interlocked.Exchange(ref pending,current)!=null)RenderCounters.Count("merged");
        Signal();
        return false;
    }

    // While the supersampled WPF still is visible prepare the same world's
    // frozen navigation material. Never publish that mesh over the still.
    internal void Warm(Terrain scene,Model3DGroup model)
    {
        if(stopped || current!=null)return;
        if(tile==null || !tile.Matches(scene,model))
        {
            var next=new SceneTile(scene,model);
            previous=tile?.CanKeep(next)==true?tile:null;
            tile=next;
        }
        Interlocked.Exchange(ref warmup,new MapSceneFrame(tile,[],RenderTrace.RequestId));
        Signal();
    }

    internal void Hide()
    {
        screen.ResetBusy();
        current=visible=null;
        Interlocked.Exchange(ref warmup,null);
        Interlocked.Exchange(ref pending,null);
    }

    bool WaitForWork(GpuTerrain.MotionRenderer renderer)
    {
        // Live overlays alone can keep the channel non-empty indefinitely.
        if(renderer.TrimDelay==0)renderer.TrimIdle();
        var next=wake.Reader.WaitToReadAsync();
        if(next.IsCompletedSuccessfully)return next.Result;
        var signal=next.AsTask();
        int delay=renderer.TrimDelay;
        if(delay>=0 && !signal.Wait(delay))renderer.TrimIdle();
        return signal.GetAwaiter().GetResult();
    }

    void Run()
    {
        GpuTerrain.MotionRenderer? renderer=null;
        var passes=new GpuOverlayPass?[overlays.Length];
        try
        {
            if(stopped)return;
            using(RenderTrace.Measure("d3d.open"))renderer=new(adapter,width,height);
            while(!stopped && WaitForWork(renderer) && !stopped)
            {
                wake.Reader.TryRead(out _);
                bool busy=false;
                if(Interlocked.Exchange(ref pending,null) is {} frame)
                    busy=Draw(renderer,frame,passes[1]);
                for(int i=0;i<overlays.Length && !stopped;i++)
                {
                    var slot=overlays[i];
                    if(!slot.Available)
                    {
                        passes[i]?.Dispose();
                        passes[i]=null;
                        continue;
                    }
                    if(slot.Take() is not {} job)continue;
                    try
                    {
                        passes[i]??=renderer.CreateOverlay();
                        busy|=Paint(renderer,passes[i]!,slot,job);
                    }
                    catch(Exception ex)
                    {
                        if(stopped || ui.HasShutdownStarted)break;
                        if(renderer.DeviceRemoved)throw;
                        System.Diagnostics.Trace.WriteLine(ex);
                        ui.Invoke(()=>slot.Fail(ex.GetType().Name),DispatcherPriority.Render);
                        passes[i]?.Dispose();passes[i]=null;
                    }
                }
                if(!stopped && Interlocked.Exchange(ref warmup,null) is {} warm && current==null)
                {
                    using var timing=RenderTrace.Measure("d3d.warm",warm.Request);
                    renderer.Prepare(warm);
                    RenderCounters.Count("material.prefetch");
                }
                if(!stopped && !busy && Volatile.Read(ref pending)==null && overlays[0].TakeWarmup() is {} preview)
                {
                    // A failed reservation must leave the main image usable.
                    // Allocate on demand on the next real frame instead.
                    try
                    {
                        using var timing=RenderTrace.Measure("range.warm");
                        (passes[0]??=renderer.CreateOverlay()).WarmPreview(preview);
                        RenderCounters.Count("range.warmed");
                    }
                    catch(Exception ex) when(!renderer.DeviceRemoved)
                    {
                        RenderCounters.Count("range.warm.error."+ex.GetType().Name);
                        System.Diagnostics.Trace.WriteLine(ex);
                    }
                }
                // WPF may still be copying a previous dirty rectangle.
                // Never spin in the UI thread or discard the last gesture.
                if(busy && !stopped)Thread.Sleep(1);
            }
        }
        catch(Exception ex)
        {
            if(!stopped && !ui.HasShutdownStarted)
                ui.InvokeAsync(()=>Fail(ex.GetType().Name+" "+ex.Message));
        }
        finally
        {
            try
            {
                if(renderer!=null)
                {
                    screen.WaitForRelease();
                    foreach(var pass in passes)pass?.Dispose();
                    renderer.Dispose();
                    RenderCounters.Count("device.closed");
                }
            }
            finally
            {
                wake.Writer.TryComplete();
                finished.TrySetResult();
            }
        }
    }

    bool Draw(GpuTerrain.MotionRenderer renderer,MapSceneFrame frame,GpuOverlayPass? units)
    {
        if(!ReferenceEquals(current,frame))return false;
        renderer.Prepare(frame);
        if(stopped)return false;
        // Uploading the same immutable surfaces need not cost an extra
        // dispatcher round trip when only the camera changed in the meantime.
        if(current is {} fresh && fresh!=frame && fresh.Tile==frame.Tile &&
           fresh.Behind?.Tile==frame.Behind?.Tile &&
           ReferenceEquals(Interlocked.CompareExchange(ref pending,null,fresh),fresh))
        {
            RenderCounters.Count("merged");
            frame=fresh;
        }
        OverlayMailbox.Job? joint=null;
        var marks=overlays[1];
        bool acquired=ui.Invoke(()=>
        {
            if(!ReferenceEquals(current,frame))return false;
            using var timing=RenderTrace.Measure("d3d.acquire",frame.Request);
            if(!screen.TryAcquire())return false;
            if(units!=null && marks.Available)
            {
                try { joint=prepareUnits(marks); }
                catch(Exception error) { marks.Fail(error.GetType().Name); }
            }
            return true;
        },DispatcherPriority.Render);
        if(!acquired)
        {
            if(!ReferenceEquals(current,frame)){RenderCounters.Count("discarded");return false;}
            using var timing=RenderTrace.Measure("d3d.retry",frame.Request);
            RenderCounters.Count("d3d.retry");
            if(Interlocked.CompareExchange(ref pending,frame,null)==null)Signal();
            return true;
        }
        bool drawn=false;
        Exception? unitError=null;
        try
        {
            renderer.Draw(frame);
            if(joint!=null)
            {
                try
                {
                    using var timing=RenderTrace.Measure("units.paired.draw",frame.Request);
                    units!.Prepare(joint);
                    units.Draw(joint.Frame);
                }
                catch(Exception error) when(!renderer.DeviceRemoved){unitError=error;}
            }
            renderer.WaitForGpu("d3d.fence",frame.Request);
            if(RendererOptions.SimulateFailure)throw new InvalidOperationException("simulated device loss");
            drawn=true;
        }
        finally
        {
            ui.Invoke(()=>
            {
                bool show=drawn && ReferenceEquals(current,frame);
                using var timing=RenderTrace.Measure("d3d.publish",frame.Request);
                bool placed=false;
                try
                {
                    screen.Complete(show?renderer.Surface:null);
                    placed=show && ReferenceEquals(current,frame);
                }
                finally
                {
                    // Even a failed terrain publication must unlock the unit
                    // image. A unit-only failure retains the accepted terrain.
                    if(joint!=null)
                    {
                        try { marks.Complete(joint,placed && unitError==null ? units!.Surface:null); }
                        catch(Exception error) { unitError=error; }
                        if(unitError!=null)marks.Fail(unitError.GetType().Name);
                    }
                }
                if(!placed){RenderCounters.Count("discarded");return;}
                visible=frame;
                RenderCounters.Count("published");
                ready();
            },DispatcherPriority.Render);
        }
        return false;
    }

    bool Paint(GpuTerrain.MotionRenderer renderer,GpuOverlayPass pass,OverlayMailbox slot,OverlayMailbox.Job job)
    {
        if(!slot.Current(job))return false;
        if(!job.Prepared)
        {
            using(RenderTrace.Measure(slot.Name+".prepare",job.Request))pass.Prepare(job);
            job.Prepared=true;
        }
        if(stopped)return false;
        if(!ui.Invoke(()=>slot.Current(job) && job.Surface.TryAcquire(
            RendererOptions.SimulateBusy && slot==overlays[0]),DispatcherPriority.Render))
        {
            if(slot.Current(job))RenderCounters.Count(slot.Name+".retry");
            slot.Retry(job);
            return slot.Current(job);
        }
        bool drawn=false;
        try
        {
            using var timing=RenderTrace.Measure(slot.Name+".draw",job.Request);
            pass.Draw(job.Frame);
            renderer.WaitForGpu(slot.Name+".fence",job.Request);
            drawn=true;
        }
        finally
        {
            ui.Invoke(()=>slot.Complete(job,drawn?pass.Surface:null),DispatcherPriority.Render);
        }
        return false;
    }

    void Fail(string reason)
    {
        if(stopped)return;
        RenderCounters.Count("fallback."+reason.ReplaceLineEndings(" "));
        Stop(lost);
    }

    public void Dispose()=>Stop(null);

    void Stop(Action? removeImage)
    {
        if(stopped)return;
        stopped=true;
        previous=tile=background=null;
        Hide();
        try { removeImage?.Invoke(); }
        finally
        {
            try
            {
                foreach(var slot in overlays)slot.Reset();
                screen.Dispose();
            }
            finally { wake.Writer.TryComplete(); }
        }
    }
}
