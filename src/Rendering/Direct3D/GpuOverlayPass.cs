using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace Director;

// Render-thread resources for a transparent layer. Share the terrain device,
// context and completion query, but never its depth or colour buffer.
internal sealed class GpuOverlayPass(ID3D11Device device,ID3D11DeviceContext context) : IDisposable
{
    // Only output images vary with preview size. Keep one painter, one
    // set of upload buffers and one copy of any atlas for the whole layer.
    sealed record Binding(FrameSurface Owner,SharedMapSurface Surface,ID3D11RenderTargetView View) : IDisposable
    {
        public void Dispose()
        {
            View.Dispose();
            Surface.Dispose();
        }
    }
    readonly Binding?[] targets=new Binding?[2];
    Binding? active;
    IGpuOverlay? painter;
    internal SharedMapSurface Surface=>active!.Surface;

    internal void WarmPreview(FrameSurface preview)
    {
        Bind(1,preview);
        painter??=new GpuRangeBlend(device);
    }

    Binding Bind(int index,FrameSurface owner)
    {
        var previous=targets[index];
        if(previous?.Owner==owner)return previous;
        // Keep WPF's 9Ex bridge private to each live image. Multiple
        // active D3DImages on one bridge could take down composition
        // during rapid switches between previews and full frames.
        bool reusable=previous?.Owner.WaitForRelease()==true;
        var next=reusable?previous!.Surface.Resize(device,owner.Width,owner.Height)
            :new SharedMapSurface(device,owner.Width,owner.Height);
        Binding binding;
        try { binding=new(owner,next,device.CreateRenderTargetView(next.Texture)); }
        catch { next.Dispose();throw; }
        previous?.Dispose();
        return targets[index]=binding;
    }

    internal void Prepare(OverlayMailbox.Job job)
    {
        context.ClearState();
        var frame=job.Frame;
        active=Bind(job.Index,job.Surface);
        painter??=frame switch
        {
            UnitFrame => new UnitRenderer(device),
            RangeOverlayFrame => new GpuRangeBlend(device),
            _ => throw new NotSupportedException(frame.GetType().Name)
        };
        painter.Prepare(context,frame);
    }

    internal void Draw(OverlayFrame frame)
    {
        context.ClearState();
        context.OMSetRenderTargets(active!.View,null);
        context.ClearRenderTargetView(active.View,new Color4(0,0,0,0));
        context.RSSetViewport(0,0,frame.Width,frame.Height,0,1);
        painter!.Draw(context,frame);
        context.ClearState();
    }

    public void Dispose()
    {
        context.ClearState();
        foreach(var target in targets)
        {
            target?.Owner.WaitForRelease();
            target?.Dispose();
        }
        active=null;
        Array.Clear(targets);
        painter?.Dispose();
        painter=null;
    }
}
