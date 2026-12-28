using System.Windows.Interop;

namespace Director;

// D3DImage.Present travels in a separate WPF command batch. If a dirty image
// is reinserted into a live drawing, Present can overtake creation of its new
// channel handle. Keep one reference on the foreground visual for the entire
// lease, including when a preview or a WPF still replaces the visible image.
// The clipped drawing references the same resource. It owns no texture.
internal sealed class FrameSurfaceHost : FrameworkElement
{
    readonly DrawingVisual retained=new();
    readonly DrawingGroup references=new() { Opacity=0 };
    readonly ImageDrawing terrain=new();
    internal ImageSource? Source { get=>terrain.ImageSource; set=>terrain.ImageSource=value; }
    TaskCompletionSource? idle;
    int writers;
    internal FrameSurfaceHost()
    {
        IsHitTestVisible=false;
        AddVisualChild(retained);
        // Never reopen this display list on a layout or camera change.
        using var context=retained.RenderOpen();
        context.DrawDrawing(references);
        context.DrawDrawing(terrain);
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        terrain.Rect=new Rect(RenderSize);
    }
    protected override int VisualChildrenCount=>1;
    protected override Visual GetVisualChild(int index)=>index==0?retained:
        throw new ArgumentOutOfRangeException(nameof(index));
    internal ImageDrawing Attach(D3DImage image)
    {
        var entry=new ImageDrawing(image,new Rect(-2,-2,1,1));
        references.Children.Add(entry);
        RenderCounters.Count("image.attached");
        return entry;
    }
    internal void Detach(ImageDrawing entry)
    {
        references.Children.Remove(entry);
        RenderCounters.Count("image.detached");
    }

    // Synchronous WPF captures read the user's back buffers. Only explicit
    // captures wait here. Interactive camera submissions never wait.
    internal Task WhenIdle=>writers==0?Task.CompletedTask:
        (idle??=new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    internal void BeginWrite()=>writers++;
    internal void EndWrite()
    {
        if(--writers!=0)return;
        idle?.TrySetResult();
        idle=null;
    }
}

// WPF owns the image and lock count. The render thread owns the underlying
// texture; it can release it only after the UI has retired its reference.
internal sealed class FrameSurface : IDisposable
{
    internal readonly D3DImage Image=new();
    readonly FrameSurfaceHost owner;
    readonly ImageDrawing reference;
    readonly TaskCompletionSource<bool> detached=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Action<string> unavailable;
    bool writing,retiring,bound;
    long? busySince;
    internal bool Bound=>bound && !retiring;
    internal int Width {get;}
    internal int Height {get;}
    internal FrameSurface(FrameSurfaceHost owner,int width,int height,Action<string> unavailable)
    {
        this.owner=owner;
        reference=owner.Attach(Image);
        (Width,Height)=(width,height);
        this.unavailable=unavailable;
        Image.IsFrontBufferAvailableChanged+=Changed;
    }
    void Changed(object? sender,DependencyPropertyChangedEventArgs e)
    {
        if(!Image.IsFrontBufferAvailable)unavailable("front-buffer");
    }
    internal bool TryAcquire(bool simulateBusy=false)
    {
        if(retiring || writing)return false;
        if(!simulateBusy && SharedMapSurface.TryBegin(Image))
        {
            busySince=null;
            owner.BeginWrite();
            return writing=true;
        }
        long now=Environment.TickCount64;
        busySince??=now;
        if(now-busySince>=160)unavailable("busy");
        return false;
    }
    internal void Complete(SharedMapSurface? surface)
    {
        try
        {
            if(!retiring && surface!=null)
            {
                // SetBackBuffer may succeed before AddDirtyRect faults.
                bound=true;
                surface.Publish(Image);
            }
        }
        finally
        {
            try { Image.Unlock(); }
            finally
            {
                writing=false;
                owner.EndWrite();
                if(retiring)_=DetachAsync();
            }
        }
    }
    internal void ResetBusy()=>busySince=null;

    internal bool WaitForRelease()
    {
        if(detached.Task.Wait(1500))return detached.Task.Result;
        RenderCounters.Count("detach.timeout");
        return false;
    }
    public void Dispose()
    {
        if(retiring)return;
        retiring=true;
        Image.IsFrontBufferAvailableChanged-=Changed;
        if(!writing)_=DetachAsync();
    }
    async Task DetachAsync()
    {
        // A front-buffer copy can outlive several dispatcher operations.
        bool released=false;
        try
        {
            for(int i=0;i<32 && !Image.Dispatcher.HasShutdownStarted;i++)
            {
                if(!bound || SharedMapSurface.TryDetach(Image))
                {
                    released=true;
                    if(i>0)RenderCounters.Count("detach.recovered");
                    return;
                }
                await Task.Delay(12);
            }
            RenderCounters.Count("detach.busy");
        }
        catch(Exception error)
        {
            RenderCounters.Count("detach.error."+error.GetType().Name);
            System.Diagnostics.Trace.WriteLine(error);
        }
        finally
        {
            // Busy/error are separately reported. Never charge another
            // full wait per surface after the bounded detach loop ended.
            try { owner.Detach(reference); }
            finally { detached.TrySetResult(released); }
        }
    }
}
