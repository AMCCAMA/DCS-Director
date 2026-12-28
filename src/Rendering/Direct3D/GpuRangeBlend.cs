using System.Diagnostics;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Director;

// Opt-in replay of the first settled frame only. Keep the live WPF
// layer unchanged while testing the exact inputs to the shadow pass.
internal sealed class RangeBlendSample(int count)
{
    internal readonly int[] Body=new int[checked(count*2)];
    internal readonly byte[] Depth=new byte[(count+3)&~3];
    internal (int Period,int Shade,int Shadow,int Band) Settings;
}

internal static partial class RangeRenderer
{
    internal static void CheckBlend(RangeFrame frame,string directory)
    {
        using var log=new StreamWriter(Path.Combine(directory,"range-blend.txt"));
        try
        {
            var view=frame.Source.View;
            if(!view.Depth || frame.Source.Paint==null || frame.Shaded==0 || frame.Coverage!=null)
                throw new InvalidDataException("Expected a 3D volume with terrain shadows");
            int w=(int)Math.Ceiling(view.Width*view.Dpi), h=(int)Math.Ceiling(view.Height*view.Dpi);
            var sample=new RangeBlendSample(checked(w*h));
            var image=RasterRanges(frame.Source,frame.Shapes,default,out _,out _,sample)
                ?? throw new InvalidDataException("Missing CPU range raster");
            var overlay=PackOverlay(new PaintPlan(frame.Source,frame.Shapes),default)
                ?? throw new InvalidDataException("Missing GPU overlay input");
            var final=new int[w*h];
            image.CopyPixels(final,w*4,0);
            int shaded=sample.Depth.Count(x=>x>0);
            if(shaded==0)throw new InvalidDataException("Empty shadow mask");
            log.WriteLine($"size={w}x{h} subpixels={sample.Body.Length} shaded_pixels={shaded} layers={frame.Source.Items.Length}");
            var (period,shade,shadow,band)=sample.Settings;
            var expected=new int[sample.Body.Length];
            int jobs=(h+band-1)/band;
            for(int i=0;i<6;i++)
            {
                sample.Body.CopyTo(expected,0);
                long start=Stopwatch.GetTimestamp();
                SceneWorkers.ForRows(0,jobs,SceneWorkers.Options(default,jobs,45),job=>
                    BlendShadow(expected,sample.Depth,w,h,job*band,Math.Min(h,(job+1)*band),period,shade,shadow));
                log.WriteLine($"run={i} cpu_blend_ms={Stopwatch.GetElapsedTime(start).TotalMilliseconds:F4}");
            }
            if(expected.AsSpan().SequenceEqual(sample.Body))throw new InvalidDataException("Shadow pass had no effect");
            GpuTerrain.CheckBlend(overlay,sample,expected,final,log);
        }
        catch(Exception error)
        {
            log.WriteLine($"FAIL {error}");
            throw;
        }
    }
}

internal static partial class GpuTerrain
{
    // Private context for QA. Reuse the selected adapter and shader loader,
    // without stealing a terrain dispatch or altering any live bindings.
    internal static void CheckBlend(RangeOverlayFrame overlay,RangeBlendSample sample,int[] expected,int[] final,TextWriter log)
    {
        int width=overlay.Width,height=overlay.Height;
        if(Status is not {Active:true,Id:{} id} card)throw new InvalidOperationException("No active hardware adapter");
        var timer=Stopwatch.StartNew();
        var (gpu,ctx)=CreateDevice(id,DeviceCreationFlags.None);
        using var device=gpu;
        using var context=ctx;
        using var shader=device.CreateComputeShader(Compile("RangeBlend").Value.Span);
        ID3D11Buffer Buffer(int bytes,BindFlags flags)=>device.CreateBuffer((uint)bytes,flags,
            ResourceUsage.Default,CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,4);
        int bytes=expected.Length*4;
        using var body=Buffer(bytes,BindFlags.ShaderResource);
        using var mask=Buffer(sample.Depth.Length,BindFlags.ShaderResource);
        using var reference=Buffer(bytes,BindFlags.ShaderResource);
        using var output=Buffer(bytes,BindFlags.UnorderedAccess);
        using var errors=Buffer(4,BindFlags.UnorderedAccess);
        using var staging=device.CreateBuffer(4,BindFlags.None,ResourceUsage.Staging,CpuAccessFlags.Read);
        using var source=device.CreateShaderResourceView(body);
        using var density=device.CreateShaderResourceView(mask);
        using var cpu=device.CreateShaderResourceView(reference);
        using var result=device.CreateUnorderedAccessView(output);
        using var counter=device.CreateUnorderedAccessView(errors);
        using var style=device.CreateBuffer(32,BindFlags.ConstantBuffer);
        using var fence=device.CreateQuery(QueryType.Event);
        var (period,shade,shadow,_)=sample.Settings;
        int[] settings=[width,height,period,shade,shadow,0,0,0];
        context.UpdateSubresource(settings,style);
        context.UpdateSubresource(expected,reference);
        context.UpdateSubresource(new[]{int.MinValue},errors);
        context.CSSetShader(shader);
        context.CSSetConstantBuffer(0,style);
        context.CSSetShaderResources(0,[source,density,cpu]);
        context.CSSetUnorderedAccessView(0,result);
        context.CSSetUnorderedAccessView(1,counter);
        uint x=(uint)(width+15)/16,y=(uint)(height+15)/16;
        log.WriteLine($"adapter={card.Label} setup_ms={timer.Elapsed.TotalMilliseconds:F3} upload_bytes={bytes+sample.Depth.Length} run0=warmup");
        for(int run=0;run<6;run++)
        {
            timer.Restart();
            context.UpdateSubresource(sample.Body,body);
            context.UpdateSubresource(sample.Depth,mask);
            double uploaded=timer.Elapsed.TotalMilliseconds;
            context.Dispatch(x,y,1);
            context.End(fence);
            context.Flush();
            while(!context.GetData(fence,AsyncGetDataFlags.DoNotFlush,out int done)||done==0)
            {
                if(timer.ElapsedMilliseconds>1000)throw new TimeoutException("Range blend GPU completion");
                Thread.Yield();
            }
            log.WriteLine($"run={run} upload_call_ms={uploaded:F4} upload_dispatch_fence_ms={timer.Elapsed.TotalMilliseconds:F4}");
        }

        settings[6]=1;
        context.UpdateSubresource(settings,style);
        context.Dispatch(x,y,1);
        CheckCounter("GPU shadow");
        log.WriteLine("PASS mismatched_subpixels=0 readback_bytes=4");

        // Exercise the exact live shader, including the order of all
        // teams, fill coverage, contour strokes, hatching and downsampling.
        context.ClearState();
        using var renderer=new GpuRangeBlend(device);
        using var texture=device.CreateTexture2D(new Texture2DDescription
        {
            Width=(uint)width,Height=(uint)height,ArraySize=1,MipLevels=1,
            Format=Format.B8G8R8A8_UNorm,SampleDescription=new(1,0),
            BindFlags=BindFlags.RenderTarget|BindFlags.ShaderResource
        });
        using var target=device.CreateRenderTargetView(texture);
        using var rendered=device.CreateShaderResourceView(texture);
        using var verify=device.CreateComputeShader(GpuRangeBlend.Verify.Value.Span);
        renderer.Prepare(context,overlay);
        context.OMSetRenderTargets(target,null);
        context.RSSetViewport(0,0,width,height,0,1);
        renderer.Draw(context,overlay);
        context.ClearState();
        context.UpdateSubresource(final,reference,0,0,0,new Box(0,0,0,final.Length*4,1,1));
        context.UpdateSubresource(new[]{int.MinValue},errors);
        context.CSSetShader(verify);
        context.CSSetConstantBuffer(0,style);
        context.CSSetShaderResources(2,[cpu,rendered]);
        context.CSSetUnorderedAccessView(1,counter);
        context.Dispatch(x,y,1);
        CheckCounter("GPU range image");
        log.WriteLine($"PASS image_pixels={final.Length} mismatched_pixels=0 upload_bytes={overlay.Bytes} readback_bytes=4");

        void CheckCounter(string stage)
        {
            context.CSUnsetUnorderedAccessView(1);
            context.CopyResource(staging,errors);
            var mapped=context.Map(staging,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
            int differences;
            try {differences=mapped.AsSpan<int>(1)[0];}
            finally {context.Unmap(staging,0);}
            if(differences!=0)throw new InvalidDataException($"{stage} check counter={differences}");
        }
    }
}
