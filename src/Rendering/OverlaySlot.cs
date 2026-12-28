using Vortice.Direct3D11;

namespace Director;

// An overlay supplies immutable drawing inputs. UI callbacks never enter
// shader code and the GPU worker never reads a live group or a map control.
internal abstract record OverlayFrame(int Width,int Height)
{
    internal bool Fits(FrameSurface surface)=>Width==surface.Width && Height==surface.Height;
}

internal interface IGpuOverlay : IDisposable
{
    void Prepare(ID3D11DeviceContext context,OverlayFrame frame);
    void Draw(ID3D11DeviceContext context,OverlayFrame frame);
}

internal sealed class OverlaySlot(Func<bool,OverlayMailbox?> resolve)
{
    internal bool Enabled=>resolve(true)!=null;
    internal bool Submit(OverlayFrame frame,Action<ImageSource?> present)=>
        resolve(true)?.Submit(frame,present)==true;
    internal void WarmPreview(int w,int h)=>resolve(true)?.WarmPreview(w,h);
    internal void Reset()=>resolve(false)?.Clear();
}

// One latest request per layer. A superseded request must not publish a stale
// texture or clear the newer callback. Never write a small preview into the
// visible full-size image. WPF can sample it before the UI changes placement.
internal sealed class OverlayMailbox(FrameSurfaceHost surfaces,string name,Action signal,bool keepPreview=false)
{
    internal sealed record Job(OverlayFrame Frame,FrameSurface Surface,int Request)
    {
        // Render thread only. Retries share this job and the same GPU buffers.
        internal bool Prepared {get;set;}
        internal int Index {get;init;}
        internal Action<ImageSource?>? Paired {get;init;}
    }
    Job? pending;
    volatile Job? current;
    readonly FrameSurface?[] targets=new FrameSurface?[keepPreview?2:1];
    FrameSurface? warmup;
    int displayed;
    Action<ImageSource?>? notify;
    volatile bool failed;
    internal string Name=>name;
    internal bool Available=>!failed;

    // During the first static analysis the render thread can open the
    // second bridge without blocking the first large sweep or a UI input.
    internal void WarmPreview(int width,int height)
    {
        if(failed || targets.Length<2 || targets[1]!=null || width is <1 or >16384 || height is <1 or >16384 ||
            (long)width*height>3_000_000)return;
        var surface=targets[1]=new FrameSurface(surfaces,width,height,Fail);
        Interlocked.Exchange(ref warmup,surface);
        signal();
    }
    internal FrameSurface? TakeWarmup()=>Interlocked.Exchange(ref warmup,null);

    internal bool Submit(OverlayFrame frame,Action<ImageSource?> present)
    {
        if(failed || frame.Width<1 || frame.Height<1 || frame.Width>16384 || frame.Height>16384 ||
            (long)frame.Width*frame.Height>16777216)return false;
        int index=displayed;
        if(targets[index] is {} active && !frame.Fits(active))
        {
            if(targets.Length==1)Reset();
            else index=1-displayed;
        }
        else if(targets[index]==null && targets.Length==2 && targets[1] is {} standby && frame.Fits(standby))
            index=1;
        if(targets[index] is {} old && !frame.Fits(old))
        {
            old.Dispose();
            targets[index]=null;
        }
        if(index==1)Interlocked.Exchange(ref warmup,null);
        var target=targets[index]??=new(surfaces,frame.Width,frame.Height,Fail);
        notify=present;
        var job=new Job(frame,target,RenderTrace.RequestId){Index=index};
        current=job;
        if(Interlocked.Exchange(ref pending,job)!=null)RenderCounters.Count(name+".merged");
        RenderCounters.Count(name+".submitted");
        signal();
        return true;
    }
    // Once initialized, the unit pass can be recorded with the terrain.
    // Keep the current notification intact until both images are accepted.
    internal Job? Pair(OverlayFrame frame,Action<ImageSource?> present)
    {
        if(failed || current!=null || targets[0] is not {Bound:true} target || !frame.Fits(target) ||
            !target.TryAcquire())return null;
        return current=new Job(frame,target,RenderTrace.RequestId){Paired=present};
    }
    internal bool Current(Job job)=>ReferenceEquals(current,job);
    internal Job? Take()=>Interlocked.Exchange(ref pending,null);
    internal void Retry(Job job)
    {
        if(Current(job) && Interlocked.CompareExchange(ref pending,job,null)==null)signal();
    }
    internal void Complete(Job job,SharedMapSurface? output)
    {
        bool show=output!=null && Current(job);
        bool inject=show && job.Paired!=null && RendererOptions.SimulateUnitLoss;
        job.Surface.Complete(show && !inject?output:null);
        if(inject)throw new InvalidOperationException("simulated paired unit loss");
        if(!Current(job))return;
        current=null;
        if(!show)return;
        displayed=job.Index;
        if(job.Paired!=null)
        {
            notify=job.Paired;
            RenderCounters.Count(name+".paired");
        }
        RenderCounters.Count(name+".published");
        notify?.Invoke(job.Surface.Image);
    }
    internal void Fail(string why)
    {
        if(failed)return;
        failed=true;
        RenderCounters.Count(name+".fallback."+why);
        Reset();
        signal();
    }
    // Temporarily leaving the viewport does not invalidate a device.
    // Detach the shared resource only on resize, failure or teardown.
    internal void Clear()
    {
        if(TakeWarmup() is {} unused)
        {
            if(ReferenceEquals(targets[1],unused))targets[1]=null;
            unused.Dispose();
        }
        foreach(var target in targets)target?.ResetBusy();
        current=null;
        Interlocked.Exchange(ref pending,null);
        var clear=notify;
        notify=null;
        try { clear?.Invoke(null); }
        catch(Exception ex)
        {
            // A dead visual must not strand another layer's GPU lease.
            RenderCounters.Count(name+".clear.error."+ex.GetType().Name);
            System.Diagnostics.Trace.WriteLine(ex);
        }
    }
    internal void Reset()
    {
        Interlocked.Exchange(ref warmup,null);
        // Stop accepting the old job and remove its drawing from WPF
        // before unlinking the underlying D3DImage back buffer.
        Clear();
        foreach(var target in targets)target?.Dispose();
        Array.Clear(targets);
        displayed=0;
    }
}
