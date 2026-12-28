using System.Diagnostics;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.D3DCompiler;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Director;

internal static partial class GpuTerrain
{
    // Only the review backend compiles these entry points. Stills and export
    // retain the original integer render target and independent fallback.
    static readonly Lazy<Shaders> motionShaders=new(()=>
    {
        var source="#define MOTION_MAP 1\n"+ProjectionSource();
        ReadOnlyMemory<byte> CompileStage(string name,string stage)=>
            Compiler.Compile(source,name,"Projection.hlsl",stage,ShaderFlags.OptimizationLevel3);
        return new(CompileStage("MotionVertex","vs_5_0"),CompileStage("MotionPixel","ps_5_0"),
            projection.Value.City,CompileStage("MotionFacade","ps_5_0"));
    });

    // Prepare uploads outside the WPF surface lock. Only the final draw and
    // fence need exclusive access to the single shared target.
    internal sealed class MotionRenderer : IDisposable
    {
        readonly ID3D11Device device;
        readonly ID3D11DeviceContext context;
        readonly ID3D11VertexShader terrain, buildings;
        readonly ID3D11PixelShader relief, walls;
        readonly ID3D11SamplerState sampler;
        readonly ID3D11RasterizerState raster;
        readonly ID3D11Buffer camera;
        readonly ID3D11Query fence;
        readonly ID3D11DepthStencilView depth;
        internal readonly SharedMapSurface Surface;
        readonly ID3D11RenderTargetView target;
        MotionMaterial? material,backdrop;
        readonly MaterialResidency materials;
        MotionStructures foregroundObjects=new(),backgroundObjects=new();
        readonly int width,height;
        readonly long frameBytes;
        long accounted;
        static long total;
        internal static long AllocatedBytes=>Interlocked.Read(ref total);
        // Estimated resource payload only. Include any overlap between a
        // retiring device and the next device during a theatre switch.
        void Account(long bytes)
        {
            if(accounted==bytes)return;
            Interlocked.Add(ref total,bytes-accounted);
            accounted=bytes;
        }

        internal MotionRenderer(string card, int width, int height)
        {
            (this.width,this.height)=(width,height);
            materials=new(Devices.Value.FirstOrDefault(c=>c.Id==card)?.Dedicated??0);
            var program=motionShaders.Value;
            frameBytes=(long)width*height*8;
            (device,context)=CreateDevice(card,DeviceCreationFlags.BgraSupport);
            try
            {
                terrain=device.CreateVertexShader(program.Terrain.Span);
                buildings=device.CreateVertexShader(program.City.Span);
                relief=device.CreatePixelShader(program.Colour.Span);
                walls=device.CreatePixelShader(program.Facade.Span);
                camera=device.CreateBuffer(128,BindFlags.ConstantBuffer);
                sampler=device.CreateSamplerState(SamplerDescription.LinearClamp);
                raster=device.CreateRasterizerState(RasterizerDescription.CullNone);
                fence=device.CreateQuery(QueryType.Event);
                using var z=device.CreateTexture2D(new Texture2DDescription
                {
                    Width=(uint)width,Height=(uint)height,ArraySize=1,MipLevels=1,
                    Format=Format.D32_Float,SampleDescription=new(1,0),BindFlags=BindFlags.DepthStencil
                });
                depth=device.CreateDepthStencilView(z);
                Surface=new SharedMapSurface(device,width,height);
                target=device.CreateRenderTargetView(Surface.Texture);
            }
            catch { Dispose(); throw; }
        }

        internal void Prepare(MapSceneFrame frame)
        {
            var tile=frame.Tile;
            int request=frame.Request;
            materials.Prepare(tile,frame.Behind?.Tile);
            // The same overview can move between the foreground and the
            // backdrop. Transfer ownership instead of uploading it twice.
            if(backdrop?.Matches(tile)==true && material?.Matches(tile)!=true ||
               frame.Behind is {} cover && material?.Matches(cover.Tile)==true && backdrop?.Matches(cover.Tile)!=true)
            {
                (material,backdrop)=(backdrop,material);
                (foregroundObjects,backgroundObjects)=(backgroundObjects,foregroundObjects);
                RenderCounters.Count("material.roleSwitch");
            }
            if(frame.Behind is {} back)
            {
                backdrop??=new MotionMaterial(device);
                backdrop.Prepare(device,context,back.Tile,request,materials,behind:true);
                backgroundObjects.Prepare(device,context,back.Tile,request,materials,behind:true);
            }
            else if(backdrop!=null)
            {
                backdrop.Reset();
                backgroundObjects.Reset();
            }
            material??=new MotionMaterial(device);
            material.Prepare(device,context,tile,request,materials,behind:false);
            foregroundObjects.Prepare(device,context,tile,request,materials,behind:false);
            AccountMaterials();
        }

        void AccountMaterials()=>Account(frameBytes+materials.Bytes+(backdrop==null?16:32));
        internal int TrimDelay=>materials.TrimDelay;
        internal void TrimIdle()
        {
            materials.TrimIdle();
            AccountMaterials();
        }

        void DrawLayer(SceneTile tile,float[] constants,MotionMaterial sheet,MotionStructures objects)
        {
            context.UpdateSubresource(constants,camera);
            context.VSSetShader(terrain);
            context.PSSetShader(relief);
            sheet.Draw(context);
            if(tile.StructureBytes==0)return;
            context.VSSetShader(buildings);
            context.PSSetShader(walls);
            objects.Draw(context);
        }

        void DrawBackdrop(MapBackdrop back)
        {
            DrawLayer(back.Tile,back.Camera,backdrop!,backgroundObjects);
            if(back.Tile.StructureBytes>0)RenderCounters.Count("material.backgroundStructures");
            context.ClearDepthStencilView(depth,DepthStencilClearFlags.Depth,1,0);
        }

        internal void Draw(MapSceneFrame frame)
        {
            using(RenderTrace.Measure("d3d.draw",frame.Request))
            {
                context.RSSetViewport(0,0,width,height,0,1);
                context.RSSetState(raster);
                context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                context.VSSetConstantBuffer(0,camera);
                context.PSSetSampler(0,sampler);
                context.OMSetRenderTargets(target,depth);
                context.ClearRenderTargetView(target,new Color4(0,0,0,0));
                context.ClearDepthStencilView(depth,DepthStencilClearFlags.Depth,1,0);
                if(frame.Behind is {} back)DrawBackdrop(back);
                DrawLayer(frame.Tile,frame.Camera,material!,foregroundObjects);
                context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(),null);
            }
        }

        internal bool DeviceRemoved=>device.DeviceRemovedReason.Failure;

        internal GpuOverlayPass CreateOverlay()=>new(device,context);

        internal void WaitForGpu(string stage,int request)
        {
            context.End(fence);
            context.Flush();
            using var wait=RenderTrace.Measure(stage,request);
            var start=Stopwatch.GetTimestamp();
            var spin=new SpinWait();
            while(!context.GetData(fence,AsyncGetDataFlags.DoNotFlush,out int done) || done==0)
            {
                double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if(ms>3 && DeviceRemoved)throw new InvalidOperationException("D3D11 device removed");
                if(ms>500)
                    throw new TimeoutException("D3D11 completion query timed out");
                // A short draw can complete in less time than a Windows
                // sleep tick. Yield to ready threads first, then back off.
                if(ms<.35)Thread.Yield();
                else spin.SpinOnce(10);
            }
        }

        public void Dispose()
        {
            Account(0);
            context.ClearState();
            material?.Dispose(); backdrop?.Dispose(); materials.Dispose();
            foregroundObjects.Reset();backgroundObjects.Reset();
            target?.Dispose(); Surface?.Dispose();
            depth?.Dispose(); fence?.Dispose(); raster?.Dispose(); sampler?.Dispose(); camera?.Dispose();
            walls?.Dispose(); relief?.Dispose(); buildings?.Dispose(); terrain?.Dispose();
            context.Dispose(); device.Dispose();
        }
    }
}
