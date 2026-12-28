using System.Windows.Media.Imaging;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Box=Vortice.Mathematics.Box;
using Vector4=System.Numerics.Vector4;

namespace Director;

// One premultiplied quad batch for the live symbols and trail segments.
// Its texture array is local to the overlay device, never a global GPU cache.
internal sealed class UnitRenderer : IGpuOverlay
{
    internal const int AtlasLimit=256;
    const int Side=90;
    readonly record struct Quad(Vector4 Geometry,Vector4 Ink,Vector4 Style);
    readonly Dictionary<BitmapSource,int> slots=[];
    readonly byte[] pixels=new byte[Side*Side*4];
    readonly ID3D11Device device;
    readonly ID3D11VertexShader vertex;
    readonly ID3D11PixelShader pixel;
    readonly ID3D11Buffer viewport;
    readonly ID3D11RasterizerState raster;
    readonly ID3D11BlendState blend;
    readonly ID3D11SamplerState sampler;
    readonly ID3D11Texture2D atlas;
    readonly ID3D11ShaderResourceView sprites;
    ID3D11Buffer? buffer;
    ID3D11ShaderResourceView? instances;
    Quad[] quads=[];
    int count;

    static readonly Lazy<(ReadOnlyMemory<byte> Vertex,ReadOnlyMemory<byte> Pixel)> program=new(()=>
    {
        using var resource=typeof(UnitRenderer).Assembly.GetManifestResourceStream("Director.Shaders.LiveUnits.hlsl")
            ?? throw new InvalidDataException("Missing LiveUnits.hlsl");
        using var reader=new StreamReader(resource);
        var source=reader.ReadToEnd();
        return (Compiler.Compile(source,"UnitVertex","LiveUnits.hlsl","vs_5_0",ShaderFlags.OptimizationLevel3),
                Compiler.Compile(source,"UnitPixel","LiveUnits.hlsl","ps_5_0",ShaderFlags.OptimizationLevel3));
    });

    internal UnitRenderer(ID3D11Device device)
    {
        this.device=device;
        try
        {
            vertex=device.CreateVertexShader(program.Value.Vertex.Span);
            pixel=device.CreatePixelShader(program.Value.Pixel.Span);
            viewport=device.CreateBuffer(16,BindFlags.ConstantBuffer);
            raster=device.CreateRasterizerState(RasterizerDescription.CullNone);
            blend=device.CreateBlendState(BlendDescription.AlphaBlend);
            sampler=device.CreateSamplerState(SamplerDescription.LinearClamp);
            atlas=device.CreateTexture2D(new Texture2DDescription
            {
                Width=Side,Height=Side,MipLevels=1,ArraySize=AtlasLimit,
                Format=Format.B8G8R8A8_UNorm,SampleDescription=new(1,0),
                BindFlags=BindFlags.ShaderResource,Usage=ResourceUsage.Default
            });
            sprites=device.CreateShaderResourceView(atlas);
        }
        catch { Dispose(); throw; }
    }

    void Upload(ID3D11DeviceContext context,BitmapSource image)
    {
        if(slots.ContainsKey(image))return;
        if(!image.IsFrozen || image.PixelWidth!=Side || image.PixelHeight!=Side || image.Format!=PixelFormats.Bgra32)
            throw new NotSupportedException("Unexpected unit symbol format");
        image.CopyPixels(pixels,Side*4,0);
        // Premultiply before filtering so transparent texels do not darken
        // white rims. All copies are 90x90 and happen once per cached image.
        for(int i=0;i<pixels.Length;i+=4)
        {
            int a=pixels[i+3];
            for(int j=i;j<i+3;j++)pixels[j]=(byte)((pixels[j]*a+127)/255);
        }
        context.UpdateSubresource(pixels,atlas,(uint)slots.Count,Side*4);
        slots.Add(image,slots.Count);
        RenderCounters.Count("units.upload");
    }

    static Vector4 Tint(Color c)=>new(c.R/255f,c.G/255f,c.B/255f,c.A/255f);

    void Stroke(TrailSegment line,Vector4 color,Vector4 style)
    {
        quads[count++]=new(new((float)line.From.X,(float)line.From.Y,(float)line.To.X,(float)line.To.Y),
            color,style);
    }

    // Keep the painter's ordering within each aircraft. Drawing the white
    // rim of each segment immediately before its centre left a white notch
    // where it covered the previous segment's coloured end.
    void AppendTrail(ReadOnlySpan<TrailSegment> path)
    {
        var ink=Tint(path[0].Color);
        foreach(var line in path)
            if(line.Stem)Stroke(line,ink,new(1.25f,2.3f,.74f,-1));
        foreach(var line in path)
            if(!line.Stem)Stroke(line,new(152f/255),new(3.5f,3.5f,1,-2));
        float width=path[0].Selected?2.3f:1.75f;
        foreach(var line in path)
            if(!line.Stem)Stroke(line,ink,new(width,width,1,-2));
    }

    public void Prepare(ID3D11DeviceContext context,OverlayFrame frame)
    {
        var batch=(UnitFrame)frame;
        int needed=batch.Icons.Length+batch.Lines.Length*2;
        if(needed>quads.Length)
        {
            instances?.Dispose(); buffer?.Dispose();
            int capacity=checked((int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(needed,128)));
            quads=new Quad[capacity];
            buffer=device.CreateBuffer((uint)capacity*48,BindFlags.ShaderResource,ResourceUsage.Default,
                CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,48);
            instances=device.CreateShaderResourceView(buffer);
        }
        // If the remaining slots cannot accommodate a complete new set,
        // restart once before writing any indices for this frame.
        foreach(var icon in batch.Icons)
        {
            if(slots.ContainsKey(icon.Image))continue;
            if(slots.Count==AtlasLimit)
            {
                slots.Clear();
                foreach(var current in batch.Icons)Upload(context,current.Image);
                break;
            }
            Upload(context,icon.Image);
        }
        count=0;
        for(int start=0;start<batch.Lines.Length;)
        {
            int end=start+1;
            while(end<batch.Lines.Length && !batch.Lines[end].First)end++;
            AppendTrail(batch.Lines.AsSpan(start,end-start));
            start=end;
        }
        foreach(var icon in batch.Icons)
        {
            var (sin,cos)=Math.SinCos(icon.Heading*Nav.Rad);
            quads[count++]=new(new((float)icon.At.X,(float)icon.At.Y,(float)sin,(float)cos),Tint(icon.Color),
                new((float)icon.Width,icon.Selected?1:0,icon.Top?1:icon.Pointer?2:0,slots[icon.Image]));
        }
        var parameters=new Vector4((float)(2/batch.View.Width),(float)(-2/batch.View.Height),
            (float)(batch.View.Width/frame.Width),0);
        context.UpdateSubresource(parameters,viewport);
        context.UpdateSubresource(quads.AsSpan(0,count),buffer!,0,0,0,new Box(0,0,0,count*48,1,1));
    }

    public void Draw(ID3D11DeviceContext context,OverlayFrame frame)
    {
        context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        context.RSSetState(raster);
        context.OMSetBlendState(blend);
        context.VSSetShader(vertex);
        context.VSSetConstantBuffer(0,viewport);
        context.VSSetShaderResource(0,instances!);
        context.PSSetShader(pixel);
        context.PSSetConstantBuffer(0,viewport);
        context.PSSetShaderResource(1,sprites);
        context.PSSetSampler(0,sampler);
        context.Draw((uint)count*6,0);
    }

    public void Dispose()
    {
        instances?.Dispose(); buffer?.Dispose();
        sprites?.Dispose(); atlas?.Dispose();
        sampler?.Dispose(); blend?.Dispose(); raster?.Dispose();
        viewport?.Dispose(); pixel?.Dispose(); vertex?.Dispose();
    }
}
