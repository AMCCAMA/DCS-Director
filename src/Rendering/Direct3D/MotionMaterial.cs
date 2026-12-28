using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Director;

// The same frozen image can dress two levels of geometry. Conversely a
// sharper image can replace the material without changing any triangles.
// This binding owns only its small UV buffer. MaterialResidency owns the
// larger buffers and keeps both layers' inputs alive through the draw.
internal sealed class MotionMaterial : IDisposable
{
    readonly ID3D11Buffer viewport;
    WeakReference<SceneTile>? active;
    Mesh? mesh;
    Surface? surface;

    internal MotionMaterial(ID3D11Device device)=>viewport=device.CreateBuffer(16,BindFlags.ConstantBuffer);

    internal bool Matches(SceneTile tile)=>active!=null && active.TryGetTarget(out var last) &&
        ReferenceEquals(last.Mesh,tile.Mesh) && ReferenceEquals(last.Texture,tile.Texture) && last.Uv==tile.Uv;

    internal void Reset()
    {
        active=null;
        mesh=null;
        surface=null;
    }

    internal void Prepare(ID3D11Device device,ID3D11DeviceContext context,SceneTile tile,int request,MaterialResidency cache,bool behind)
    {
        SceneTile? last=null;
        active?.TryGetTarget(out last);
        if(last==tile || Matches(tile))
        {
            if(last!=tile && !last!.Compatible(tile))RenderCounters.Count("material.sameRelief");
            active!.SetTarget(tile);
            RenderCounters.Count("material.camera");
            return;
        }
        context.VSUnsetShaderResource(5);
        context.PSUnsetShaderResource(6);
        context.IASetIndexBuffer(null,Format.R32_UInt,0);
        mesh=cache.Find<Mesh>(tile.Mesh);
        surface=cache.Find<Surface>(tile.Texture);
        bool meshHit=mesh!=null,textureHit=surface!=null;
        using var timing=RenderTrace.Measure(meshHit&&textureHit?"d3d.reuse":"d3d.material",request);
        if(meshHit)
        {
            RenderCounters.Count("material.mesh.hits");
            RenderCounters.Add("material.mesh.reusedBytes",tile.MeshBytes);
        }
        if(textureHit)
        {
            RenderCounters.Count("material.texture.hits");
            RenderCounters.Add("material.texture.reusedBytes",tile.Width*(long)tile.Height*4);
        }
        // Only frozen collections cross this task boundary. No task for a
        // warm frame, a small sheet, or a change affecting just one resource.
        Task<GeometryData>? packing=null;
        if(!meshHit && !textureHit && tile.MeshBytes>=512*1024 && tile.TextureBytes>=4*1024*1024 && SceneWorkers.Logical>=8)
            packing=Task.Run(()=>Pack(tile,request));
        GeometryData? prepared=null;
        try
        {
            if(!textureHit)
            {
                using var upload=RenderTrace.Measure("d3d.texture",request);
                surface=cache.Store(tile.Texture,tile.TextureBytes,tile.Overview,new Surface(device,context,tile.Texture),behind);
                RenderCounters.Count("material.texture.uploads");
                RenderCounters.Add("material.texture.bytes",tile.Width*(long)tile.Height*4);
            }
        }
        finally
        {
            // Also join a CPU pack when a device failure aborts texture creation.
            if(packing!=null)prepared=packing.GetAwaiter().GetResult();
        }
        if(!meshHit)
        {
            var data=prepared??Pack(tile,request);
            using var upload=RenderTrace.Measure("d3d.mesh",request);
            mesh=cache.Store(tile.Mesh,tile.MeshBytes,tile.Overview,new Mesh(device,data),behind);
            MaterialUploadAudit.Mesh(tile.Mesh,"mesh",data.Points,data.Indices);
            RenderCounters.Count("material.mesh.uploads");
            RenderCounters.Add("material.mesh.bytes",tile.MeshBytes);
        }
        if(last==null || last.Uv!=tile.Uv)
        {
            var box=tile.Uv;
            Span<float> transform=[(float)box.X,(float)box.Y,(float)(1/box.Width),(float)(1/box.Height)];
            context.UpdateSubresource(transform,viewport);
        }
        if(active==null)active=new(tile);
        else active.SetTarget(tile);
    }

    sealed record GeometryData(float[] Points,int[] Indices);
    static GeometryData Pack(SceneTile tile,int request)
    {
        using var timing=RenderTrace.Measure("d3d.mesh.pack",request);
        return new(tile.Points(),tile.Faces());
    }

    sealed class Mesh:IDisposable
    {
        readonly ID3D11Buffer vertices,indices;
        readonly ID3D11ShaderResourceView positions;
        readonly uint count;
        internal Mesh(ID3D11Device device,GeometryData data)
        {
            try
            {
                count=(uint)data.Indices.Length;
                vertices=device.CreateBuffer(data.Points.AsSpan(),new BufferDescription(
                    (uint)data.Points.Length*4,BindFlags.ShaderResource,ResourceUsage.Immutable,
                    CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,20));
                indices=device.CreateBuffer(data.Indices.AsSpan(),new BufferDescription(
                    count*4,BindFlags.IndexBuffer,ResourceUsage.Immutable));
                positions=device.CreateShaderResourceView(vertices);
            }
            catch {Dispose();throw;}
        }
        internal void Draw(ID3D11DeviceContext context)
        {
            context.IASetIndexBuffer(indices,Format.R32_UInt,0);
            context.VSSetShaderResource(5,positions);
            context.DrawIndexed(count,0,0);
        }
        public void Dispose()
        {
            positions?.Dispose();indices?.Dispose();vertices?.Dispose();
        }
    }

    sealed class Surface:IDisposable
    {
        readonly ID3D11Texture2D texture;
        internal readonly ID3D11ShaderResourceView Colour;
        internal Surface(ID3D11Device device,ID3D11DeviceContext context,BitmapSource source)
        {
            int w=source.PixelWidth,h=source.PixelHeight;
            var desc=new Texture2DDescription
            {
                Width=(uint)w,Height=(uint)h,Format=Format.B8G8R8A8_UNorm,ArraySize=1,
                MipLevels=0,SampleDescription=new(1,0),Usage=ResourceUsage.Default,
                BindFlags=BindFlags.ShaderResource|BindFlags.RenderTarget,
                MiscFlags=ResourceOptionFlags.GenerateMips
            };
            try
            {
                texture=device.CreateTexture2D(desc);
                // A 4095² bitmap used to allocate a 64 MiB temporary array.
                // Reuse at most one 1025² strip and copy all rows unchanged.
                using var scratch=new MapBuffer<int>(Math.Min(1025,Math.Max(w,h)));
                using var hash=RendererOptions.MaterialAudit?IncrementalHash.CreateHash(HashAlgorithmName.SHA256):null;
                int rows=scratch.Data.Length/w;
                for(int y=0;y<h;y+=rows)
                {
                    int count=Math.Min(rows,h-y);
                    source.CopyPixels(new Int32Rect(0,y,w,count),scratch.Data,w*4,0);
                    if(hash!=null)hash.AppendData(MemoryMarshal.AsBytes(scratch.Data.AsSpan(0,w*count)));
                    context.UpdateSubresource(scratch.Data,texture,0,(uint)w*4,0,new Box(0,y,0,w,y+count,1));
                }
                if(hash!=null)MaterialUploadAudit.Texture(source,hash.GetHashAndReset());
                Colour=device.CreateShaderResourceView(texture);
                context.GenerateMips(Colour);
            }
            catch {Dispose();throw;}
        }
        public void Dispose()
        {
            Colour?.Dispose();texture?.Dispose();
        }
    }

    internal void Draw(ID3D11DeviceContext context)
    {
        context.VSSetConstantBuffer(1,viewport);
        context.PSSetShaderResource(6,surface!.Colour);
        mesh!.Draw(context);
    }

    public void Dispose()
    {
        Reset();viewport.Dispose();
    }
}
