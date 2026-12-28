using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.Mathematics;

namespace Director;

// The scene worker owns the device, target and fence. Keep only our shaders
// and grow-on-demand input buffers. No staging texture or read mapping here.
internal sealed class GpuRangeBlend : IGpuOverlay
{
    static readonly Lazy<string> source=new(()=>
    {
        using var stream=typeof(GpuRangeBlend).Assembly.GetManifestResourceStream("Director.Shaders.RangeBlend.hlsl")
            ?? throw new InvalidDataException("Missing RangeBlend.hlsl");
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd();
    });
    static Lazy<ReadOnlyMemory<byte>> Program(string name,string stage)=>new(()=>
        Compiler.Compile((stage=="cs_5_0"?"":"#define OVERLAY 1\n")+source.Value,
            name,"RangeBlend.hlsl",stage,ShaderFlags.OptimizationLevel3));
    static readonly Lazy<ReadOnlyMemory<byte>> vertex=Program("RangeVertex","vs_5_0"),
        pixel=Program("RangePixel","ps_5_0");
    internal static readonly Lazy<ReadOnlyMemory<byte>> Verify=Program("CheckRangeImage","cs_5_0");

    readonly ID3D11Device device;
    readonly ID3D11VertexShader vs;
    readonly ID3D11PixelShader ps;
    readonly ID3D11RasterizerState raster;
    readonly ID3D11Buffer style;
    readonly ID3D11Buffer[] input=new ID3D11Buffer[6];
    readonly ID3D11ShaderResourceView[] views=new ID3D11ShaderResourceView[6];

    internal GpuRangeBlend(ID3D11Device device)
    {
        this.device=device;
        try
        {
            vs=device.CreateVertexShader(vertex.Value.Span);
            ps=device.CreatePixelShader(pixel.Value.Span);
            raster=device.CreateRasterizerState(RasterizerDescription.CullNone);
            style=device.CreateBuffer(32,BindFlags.ConstantBuffer);
        }
        catch { Dispose(); throw; }
    }

    public void Prepare(ID3D11DeviceContext context,OverlayFrame frame)
    {
        using var timing=RenderTrace.Measure("range.upload");
        var data=(RangeOverlayFrame)frame;
        context.UpdateSubresource(data.Style,style);
        Upload(0,data.Cells,4);
        Upload(1,data.Depth,4);
        Upload(2,data.Fills,24);
        Upload(3,data.Buckets,8);
        Upload(4,data.Lines,8);
        Upload(5,data.Heads,4);
        RenderCounters.Add("range.upload.bytes",data.Bytes);

        void Upload<T>(int slot,T[] values,uint stride) where T:unmanaged
        {
            int bytes=MemoryMarshal.AsBytes(values.AsSpan()).Length;
            if(input[slot]==null || bytes>input[slot].Description.ByteWidth)
            {
                views[slot]?.Dispose();
                input[slot]?.Dispose();
                uint capacity=(uint)((bytes>>16)+1)<<16;
                capacity=(capacity+stride-1)/stride*stride;
                input[slot]=device.CreateBuffer(capacity,BindFlags.ShaderResource,
                    ResourceUsage.Default,CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,stride);
                views[slot]=device.CreateShaderResourceView(input[slot]);
            }
            if(bytes>0)context.UpdateSubresource(values.AsSpan(),input[slot],0,0,0,new Box(0,0,0,bytes,1,1));
        }
    }

    public void Draw(ID3D11DeviceContext context,OverlayFrame frame)
    {
        context.RSSetState(raster);
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.VSSetShader(vs);
        context.PSSetShader(ps);
        context.PSSetShaderResources(0,views);
        context.PSSetConstantBuffer(0,style);
        context.Draw(3,0);
        RenderCounters.Count("range.draws");
    }

    public void Dispose()
    {
        foreach(var view in views)view?.Dispose();
        foreach(var buffer in input)buffer?.Dispose();
        style?.Dispose();
        raster?.Dispose();
        ps?.Dispose();
        vs?.Dispose();
    }
}
