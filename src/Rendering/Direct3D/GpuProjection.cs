using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.D3DCompiler;
using Vortice.DXGI;
using Vortice.Mathematics;
using static System.Math;
namespace Director;

internal static partial class GpuTerrain
{
    internal static long ProjectedFrames;
    internal static Action<CancellationToken>? ProjectionMapped { get; set; }
    internal static string ProjectionIssue { get; private set; }="";
    // Never queue interactive reprojection behind speculative work. A
    // supersampled still can wait briefly for a shading pass to finish
    // before falling back to the same height grid on CPU.
    internal static bool TryProject(Terrain.Still view,View bounds,float[] height,int[] pixels,int n,
        SurfaceFrame.Layout layout,UrbanMesh? city,int[] frame,CancellationToken token)
    {
        var profile=view.Source.Profile;
        if(!profile.Gpu || !view.Source.Accelerated || token.IsCancellationRequested || !gate.Wait(n>2049 ? 12 : 0))return false;
        try
        {
            if(token.IsCancellationRequested || !Current(profile) || engine==null || profile.Adapter!=requested || !Status.Active)return false;
            if(!engine.Draw(view,bounds,height,pixels,n,layout,city,frame,token) || token.IsCancellationRequested)return false;
            Interlocked.Increment(ref ProjectedFrames);
            return true;
        }
        catch(OperationCanceledException){throw;}
        catch(Exception e)
        {
            ProjectionIssue=e.ToString();
            System.Diagnostics.Trace.WriteLine(e);
            engine?.StopProjection();
            return false;
        }
        finally {gate.Release();}
    }

    sealed partial class Engine
    {
        Rasterizer? rasterizer;
        bool projectionFailed;
        internal void StopProjection()
        {
            projectionFailed=true;
            rasterizer?.Dispose();rasterizer=null;
        }
        internal bool Draw(Terrain.Still view,View bounds,float[] height,int[] pixels,int n,
            SurfaceFrame.Layout layout,UrbanMesh? city,int[] frame,CancellationToken token)
        {
            if(projectionFailed || n>4097 || view.Width>16384 || view.Height>16384)return false;
            rasterizer??=new(device);
            return rasterizer.Draw(device,context,constants,view,bounds,height,pixels,n,layout,city,frame,token);
        }
    }

    sealed record Shaders(ReadOnlyMemory<byte> Terrain,ReadOnlyMemory<byte> Colour,
        ReadOnlyMemory<byte> City,ReadOnlyMemory<byte> Facade);
    static string ProjectionSource()
    {
        using var resource=typeof(GpuTerrain).Assembly.GetManifestResourceStream("Director.Shaders.Projection.hlsl")
            ?? throw new InvalidDataException(Ui.T("缺少地形投影着色器"));
        using var reader=new StreamReader(resource);
        return reader.ReadToEnd();
    }
    static readonly Lazy<Shaders> projection=new(()=>
    {
        var hlsl=ProjectionSource();
        ReadOnlyMemory<byte> Shader(string name,string stage)=>
            Compiler.Compile(hlsl,name,"Projection.hlsl",stage,ShaderFlags.OptimizationLevel3);
        return new Shaders(Shader("TerrainVertex","vs_5_0"),Shader("TerrainPixel","ps_5_0"),
            Shader("BuildingVertex","vs_5_0"),Shader("BuildingPixel","ps_5_0"));
    });

    // The dedicated D3D11 context has no window/swapchain. Only a completed
    // terrain frame crosses to WPF. Project buildings with the same depth
    // buffer as terrain. Keep views with raised decks on the WPF path.
    internal static float[] CameraConstants(Terrain.Still view, View bounds, int n)
    {
        var v=view.View;
        var cam=view.Camera;
        var sky=Sky.For(view.Source.Light);
        double cell=bounds.Width/(n-1);
        return [(float)v.X(bounds.Center),(float)v.Y(bounds.Center),
            (float)(cell*Nav.XScale(v.Center.Lat)/Nav.XScale(bounds.Center.Lat)),(float)-cell,
            (float)cam.SinR,(float)cam.CosR,(float)cam.SinP,(float)cam.CosP,(float)cam.Z,(float)view.Vertical,
            (float)(2*cam.Aperture/v.Width),(float)v.Width,n,(float)(2/v.Width),(float)(2*view.Width/v.Width/view.Height),
            (float)(Nav.XScale(v.Center.Lat)/Nav.XScale(bounds.Center.Lat)),
            sky.Ambient.R,sky.Ambient.G,sky.Ambient.B,0,sky.Key.R,sky.Key.G,sky.Key.B,0,
            -sky.X*.70710678f*sky.Gain,sky.Y*.70710678f*sky.Gain,sky.Lift*sky.Gain,0,0,0,0,0];
    }

    sealed class Rasterizer:IDisposable
    {
        readonly ID3D11VertexShader vertex;
        readonly ID3D11PixelShader pixel;
        readonly ID3D11VertexShader structures;
        readonly ID3D11PixelShader walls;
        CityBuffers? buildings;
        readonly ID3D11RasterizerState state;
        readonly ID3D11DepthStencilState test;
        GridBuffers? grid;
        Target? target;

        internal Rasterizer(ID3D11Device device)
        {
            var programs=projection.Value;
            try
            {
                vertex=device.CreateVertexShader(programs.Terrain.Span);
                pixel=device.CreatePixelShader(programs.Colour.Span);
                structures=device.CreateVertexShader(programs.City.Span);
                walls=device.CreatePixelShader(programs.Facade.Span);
                state=device.CreateRasterizerState(RasterizerDescription.CullNone);
                test=device.CreateDepthStencilState(DepthStencilDescription.Default);
            }
            catch{Dispose();throw;}
        }

        internal sealed class CityBuffers : IDisposable
        {
            readonly ID3D11Buffer nodes,indices;
            readonly ID3D11ShaderResourceView positions,faces;
            readonly WeakReference<UrbanMesh> source;
            internal bool Matches(UrbanMesh other)=>source.TryGetTarget(out var previous) && ReferenceEquals(previous,other);
            internal CityBuffers(ID3D11Device d,ID3D11DeviceContext ctx,UrbanMesh geometry)
            {
                source=new(geometry);
                try
                {
                    nodes=d.CreateBuffer((uint)geometry.Nodes.Length*16,BindFlags.ShaderResource,ResourceUsage.Default,
                        CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,16);
                    indices=d.CreateBuffer((uint)geometry.Indices.Length*4,BindFlags.ShaderResource,ResourceUsage.Default,
                        CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,4);
                    ctx.UpdateSubresource(geometry.Nodes,nodes);
                    ctx.UpdateSubresource(geometry.Indices,indices);
                    positions=d.CreateShaderResourceView(nodes);faces=d.CreateShaderResourceView(indices);
                }
                catch{Dispose();throw;}
            }
            internal void Bind(ID3D11DeviceContext ctx)
            {
                ctx.VSSetShaderResource(3,positions);ctx.VSSetShaderResource(4,faces);
            }
            public void Dispose()
            {
                positions?.Dispose();faces?.Dispose();nodes?.Dispose();indices?.Dispose();
            }
        }
        sealed class GridBuffers : IDisposable
        {
            // Only the indexed, visible blocks go to the device. Include the
            // shared edge on all four sides. Keep UVs in full-grid coordinates
            // so the sample positions and diagonal decisions remain unchanged.
            // Bilinear filtering near a shared edge can reach one texel
            // beyond the cell through floating-point interpolation. Supply
            // that halo instead of rounding the sample back into this tile.
            const int Side=SurfaceFrame.Side, Pitch=Side+3, Area=Pitch*Pitch, Batch=512;
            readonly float[] heights=new float[Batch*Area];
            readonly int[] colours=new int[Batch*Area];
            readonly uint[] positions=new uint[Batch];
            readonly bool[] seen=new bool[128*128];
            readonly ID3D11Buffer[] buffers=new ID3D11Buffer[3];
            internal readonly ID3D11ShaderResourceView[] Views=new ID3D11ShaderResourceView[3];
            internal GridBuffers(ID3D11Device d)
            {
                try
                {
                    for(int i=0;i<buffers.Length;i++)
                    {
                        buffers[i]=d.CreateBuffer((uint)(i==1?Batch:Batch*Area)*4,BindFlags.ShaderResource,
                            ResourceUsage.Default,CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,4);
                        Views[i]=d.CreateShaderResourceView(buffers[i]);
                    }
                }
                catch{Dispose();throw;}
            }
            internal bool Draw(ID3D11DeviceContext ctx,int n,float[] field,int[] pixels,SurfaceFrame.Layout layout,CancellationToken token)
            {
                using var timing=RenderTrace.Measure("gpu.grid.pack-upload-draw");
                Array.Clear(seen);
                int tiles=(n-2)/Side+1, count=0, total=0;
                foreach(var row in layout.Rows)
                foreach(var block in row)
                {
                    int index=block.Y0/Side*tiles+block.X0/Side;
                    if(seen[index])continue;
                    if(token.IsCancellationRequested)return false;
                    seen[index]=true;
                    int x0=Max(0,block.X0-1), y0=Max(0,block.Y0-1);
                    int length=Min(n-1,block.X1+1)-x0+1;
                    int dst=count*Area+(y0-block.Y0+1)*Pitch+x0-block.X0+1;
                    for(int y=y0;y<=Min(n-1,block.Y1+1);y++,dst+=Pitch)
                    {
                        int src=y*n+x0;
                        field.AsSpan(src,length).CopyTo(heights.AsSpan(dst));
                        pixels.AsSpan(src,length).CopyTo(colours.AsSpan(dst));
                    }
                    positions[count++]=(uint)(block.Y0<<16|block.X0);
                    if(count==Batch)Submit();
                }
                if(count!=0)Submit();
                Terrain.TrackBake?.Invoke($"gpu-grid side={n} blocks={total} uploadedBytes={total*(Area*8+4)} fullBytes={n*n*8}");
                return total!=0 && !token.IsCancellationRequested;

                void Submit()
                {
                    var bytes=new Box(0,0,0,count*Area*4,1,1);
                    ctx.UpdateSubresource(heights,buffers[0],0,0,0,bytes);
                    ctx.UpdateSubresource(positions,buffers[1],0,0,0,new Box(0,0,0,count*4,1,1));
                    ctx.UpdateSubresource(colours,buffers[2],0,0,0,bytes);
                    ctx.DrawInstanced(Side*Side*6,(uint)count,0,0);
                    total+=count;
                    count=0;
                }
            }
            public void Dispose()
            {
                foreach(var v in Views)v?.Dispose();
                foreach(var b in buffers)b?.Dispose();
            }
        }
        sealed class Target:IDisposable
        {
            internal readonly int Width,Height;
            internal readonly ID3D11Texture2D Surface,Readable,Depth;
            internal readonly ID3D11RenderTargetView Colour;
            internal readonly ID3D11DepthStencilView DepthTest;
            internal Target(ID3D11Device d,int w,int h)
            {
                Width=w;Height=h;
                try
                {
                    var desc=new Texture2DDescription
                    {
                        Width=(uint)w,Height=(uint)h,ArraySize=1,MipLevels=1,
                        Format=Format.R32_UInt, SampleDescription=new(1,0),
                        BindFlags=BindFlags.RenderTarget, Usage=ResourceUsage.Default
                    };
                    Surface=d.CreateTexture2D(desc);
                    Colour=d.CreateRenderTargetView(Surface);
                    desc.BindFlags=BindFlags.DepthStencil;desc.Format=Format.D32_Float;
                    Depth=d.CreateTexture2D(desc);
                    DepthTest=d.CreateDepthStencilView(Depth);
                    desc.BindFlags=BindFlags.None;desc.Format=Format.R32_UInt;
                    desc.Usage=ResourceUsage.Staging;desc.CPUAccessFlags=CpuAccessFlags.Read;
                    Readable=d.CreateTexture2D(desc);
                }
                catch{Dispose();throw;}
            }
            public void Dispose()
            {
                Colour?.Dispose();DepthTest?.Dispose();
                Readable?.Dispose();Surface?.Dispose();Depth?.Dispose();
            }
        }
        internal bool Draw(ID3D11Device device,ID3D11DeviceContext context,ID3D11Buffer constants,Terrain.Still view,
            View bounds,float[] field,int[] pixels,int n,SurfaceFrame.Layout layout,UrbanMesh? city,int[] frame,CancellationToken token)
        {
            using var timing=RenderTrace.Measure("gpu.projection");
            int width=view.Width,height=view.Height;
            grid??=new GridBuffers(device);
            if(target==null || target.Width<width || target.Height<height)
            {
                target?.Dispose();target=null;
                target=new Target(device,width,height);
            }
            if(city is {Indices.Length:>0} && (buildings==null || !buildings.Matches(city)))
            {
                using var cityUpload=RenderTrace.Measure("gpu.city.upload");
                buildings?.Dispose();buildings=null;
                buildings=new CityBuffers(device,context,city);
            }
            var cb=CameraConstants(view,bounds,n);
            if(token.IsCancellationRequested)return false;
            context.UpdateSubresource(cb,constants);
            context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            context.VSSetShader(vertex);
            context.PSSetShader(pixel);
            context.VSSetConstantBuffer(0,constants);context.PSSetConstantBuffer(0,constants);
            context.VSSetShaderResource(0,grid.Views[0]);context.VSSetShaderResource(1,grid.Views[1]);
            context.PSSetShaderResource(2,grid.Views[2]);
            context.RSSetViewport(0,0,width,height,0,1);
            context.RSSetState(state);
            context.OMSetDepthStencilState(test,0);
            context.OMSetRenderTargets(target.Colour,target.DepthTest);
            context.ClearRenderTargetView(target.Colour,new Color4(0,0,0,0));
            context.ClearDepthStencilView(target.DepthTest,DepthStencilClearFlags.Depth,1,0);
            try
            {
                if(!grid.Draw(context,n,field,pixels,layout,token))return false;
                if(city is {Indices.Length:>0})
                {
                    buildings!.Bind(context);
                    context.VSSetShader(structures);context.PSSetShader(walls);
                    context.Draw((uint)city.Indices.Length,0);
                }
                if(token.IsCancellationRequested)return false;
                using(RenderTrace.Measure("gpu.projection.copy"))
                    context.CopySubresourceRegion(target.Readable,0,0,0,0,target.Surface,0,new Box(0,0,0,width,height,1));
                MappedSubresource read;
                using(RenderTrace.Measure("gpu.projection.map"))
                    read=context.Map(target.Readable,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
                try
                {
                    using var transfer=RenderTrace.Measure("gpu.projection.read");
                    ProjectionMapped?.Invoke(token);
                    if(token.IsCancellationRequested)return false;
                    int stride=(int)read.RowPitch/4;
                    var source=read.AsSpan<int>(stride*height);
                    for(int j=0;j<height;j++)
                    {
                        if((j&63)==0 && token.IsCancellationRequested)return false;
                        var row=source.Slice(j*stride,width);
                        if(row.Contains(0))return false;
                        row.CopyTo(frame.AsSpan(j*width,width));
                    }
                }
                finally {context.Unmap(target.Readable,0);}
                return true;
            }
            finally {context.ClearState();}
        }
        public void Dispose()
        {
            target?.Dispose();grid?.Dispose();buildings?.Dispose();walls?.Dispose();structures?.Dispose();
            test?.Dispose();state?.Dispose();pixel?.Dispose();vertex?.Dispose();
        }
    }
}
