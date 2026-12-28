using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.D3DCompiler;
using Vortice.DXGI;
using Vortice.Mathematics;
using static System.Math;
using static Vortice.Direct3D11.D3D11;
using static Vortice.DXGI.DXGI;

namespace Director;

// WPF still composes the window. The optional, independent D3D11 context
// computes the terrain material on an actual adapter. No software adapter,
// no change to system graphics preferences and no vendor-specific runtime.
internal static partial class GpuTerrain
{
    internal sealed record Card(string Id,string Name,long Dedicated)
    {
        public override string ToString()=>Name;
    }
    internal sealed record State(bool Active,string Label,string? Id=null,string? Reason=null);
    internal sealed record Pass(int Side,int[] Colour,int[]? Plan,float[] Height,float[]? Smooth,float[]? Horizon,
        byte[]? Zones,int[] Table,float[] Parameters,int Halo,int[]? Extra,float[]? Geometry=null);
    static readonly SemaphoreSlim gate=new(1,1);
    static volatile State status=new(false,"CPU");
    static Engine? engine;
    static SceneProfile? failed;
    static volatile string? requested;
    internal static State Status=>status;
    internal static long Dispatches, Samples, GeometrySamples;
    internal static string LastError { get; private set; }="";
    internal static event Action? Changed;
    internal static readonly Lazy<Card[]> Devices=new(()=>
    {
        try { return Enumerate(); }
        catch(Exception ex){ LastError=ex.ToString();return []; }
    });
    static Card Describe(IDXGIAdapter1 adapter)
    {
        var d=adapter.Description1;
        return new($"{d.VendorId:X4}-{d.DeviceId:X4}-{d.SubsystemId:X8}",
            d.Description.TrimEnd('\0',' '),checked((long)(ulong)d.DedicatedVideoMemory));
    }
    static Card[] Enumerate()
    {
        var result=new List<Card>();
        using var factory=CreateDXGIFactory1<IDXGIFactory1>();
        for(uint i=0;factory.EnumAdapters1(i,out var a).Success;i++)
        using(a)
        {
            if((a.Description1.Flags&AdapterFlags.Software)!=0)continue;
            var card=Describe(a);
            if(result.Any(x=>x.Id==card.Id))continue;
            result.Add(card);
        }
        return result.OrderByDescending(c=>c.Dedicated).ToArray();
    }

    static void Set(State s)
    {
        if(status==s)return;
        status=s;
        Changed?.Invoke();
    }
    static readonly Lazy<ReadOnlyMemory<byte>> kernel=Compile("Landscape");
    static readonly Lazy<ReadOnlyMemory<byte>> natural=Compile("Natural");
    static Lazy<ReadOnlyMemory<byte>> Compile(string name)=>new(()=>
    {
        using var resource=typeof(GpuTerrain).Assembly.GetManifestResourceStream("Director.Shaders."+name+".hlsl")
            ?? throw new InvalidDataException(Ui.T("缺少地形着色器"));
        using var reader=new StreamReader(resource);
        return Compiler.Compile(reader.ReadToEnd(),name,name+".hlsl","cs_5_0",ShaderFlags.OptimizationLevel3);
    });
    static bool Open(SceneProfile p)
    {
        if(failed?.Adapter==p.Adapter && failed.HasValue)return false;
        if(engine!=null && requested==p.Adapter)return true;
        engine?.Dispose();engine=null;
        Exception? last=null;
        foreach(var card in Devices.Value)
        {
            if(p.Adapter!=null && !StringComparer.OrdinalIgnoreCase.Equals(card.Id,p.Adapter))continue;
            try
            {
                engine=new(card,kernel.Value);
                requested=p.Adapter;
                LastError="";
                Set(new(true,card.Name,card.Id));
                return true;
            }
            catch(Exception ex){last=ex;}
        }
        Fail(p,last??new InvalidOperationException(p.Adapter!=null?Ui.T("未找到已选显卡"):Ui.T("未找到兼容显卡 ")+LastError));
        return false;
    }
    static void Fail(SceneProfile p,Exception error)
    {
        failed=p;
        LastError=error.ToString();
        Trace.WriteLine(error);
        engine?.Dispose();engine=null;
        Set(new(false,"CPU",null,error.Message));
    }
    sealed record Selection(bool Enabled,string? Id);
    static volatile Selection? selected;
    static bool Current(SceneProfile p)=>selected is {Enabled:true} s && s.Id==p.Adapter;
    internal static void WarmShaders(SceneProfile p)
    {
        if(!p.Gpu)return;
        // Compile once per process, including when moving between adapters.
        // An optional shader failure is handled by its normal CPU fallback.
        void Prepare(Action compile)=>_=Task.Run(()=>
        {
            try{ if(Current(p))compile(); }
            catch(Exception error){Trace.WriteLine(error);}
        });
        if(p.Quality==TerrainQuality.High)Prepare(()=>_=natural.Value);
        if(p.Quality!=TerrainQuality.Low && SceneWorkers.Logical>=4)
            Prepare(()=>_=projection.Value);
    }
    internal static Task Configure(SceneProfile p)
    {
        var selection=selected=new Selection(p.Gpu,p.Adapter);
        WarmShaders(p);
        return Task.Run(async ()=>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if(!ReferenceEquals(selection,selected))return;
                failed=null;
                if(p.Gpu)Open(p);
                else
                {
                    engine?.Dispose();engine=null;requested=null;
                    Set(new(false,"CPU"));
                }
            }
            catch(Exception ex){Fail(p,ex);}
            finally {gate.Release();}
        });
    }
    // Never tear down buffers in use by a concurrent render.
    internal static void ReleaseScratch()
    {
        if(!gate.Wait(0))return;
        try{engine?.ReleaseScratch();}
        finally{gate.Release();}
    }
    // A device-removed error, allocation failure or compiler failure leaves
    // the numerical terrain intact for a CPU re-render of the same request.
    internal static bool TryShade(SceneProfile profile,Pass pass,CancellationToken token)
    {
        if(!profile.Gpu || token.IsCancellationRequested)return false;
        // Never interpret a superseded view as a device failure.
        while(!gate.Wait(5))if(token.IsCancellationRequested)return false;
        try
        {
            if(token.IsCancellationRequested || !Current(profile) || !Open(profile))return false;
            return engine!.Dispatch(pass,token);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception ex){Fail(profile,ex);return false;}
        finally {gate.Release();}
    }
    internal static void Shutdown()
    {
        selected=null;
        if(!gate.Wait(300))return;
        try{ engine?.Dispose();engine=null; }
        finally{ gate.Release(); }
    }

    static IDXGIAdapter1 Adapter(string cardId)
    {
        using var factory=CreateDXGIFactory1<IDXGIFactory1>();
        for(uint i=0;factory.EnumAdapters1(i,out var adapter).Success;i++)
        {
            if(Describe(adapter).Id==cardId)return adapter;
            adapter.Dispose();
        }
        throw new InvalidOperationException(Ui.T("此显卡已断开连接"));
    }
    internal static IDXGIAdapter3 VideoAdapter(string cardId)
    {
        using var adapter=Adapter(cardId);
        return adapter.QueryInterface<IDXGIAdapter3>();
    }
    static (ID3D11Device,ID3D11DeviceContext) CreateDevice(string cardId, DeviceCreationFlags flags)
    {
        using var adapter=Adapter(cardId);
        D3D11CreateDevice(adapter,DriverType.Unknown,flags,[FeatureLevel.Level_11_0],
            out var gpu,out ID3D11DeviceContext ctx).CheckError();
        return (gpu,ctx);
    }

    sealed partial class Engine : IDisposable
    {
        readonly ID3D11Device device;
        readonly ID3D11DeviceContext context;
        readonly ID3D11ComputeShader shader;
        ID3D11ComputeShader? shape;
        readonly ID3D11Buffer constants;
        readonly int maxRows;
        Workspace? scratch;
        internal Engine(Card card,ReadOnlyMemory<byte> bytes)
        {
            (device,context)=CreateDevice(card.Id,DeviceCreationFlags.None);
            try
            {
                shader=device.CreateComputeShader(bytes.Span);
                constants=device.CreateBuffer(128,BindFlags.ConstantBuffer,ResourceUsage.Default,
                    CpuAccessFlags.None,ResourceOptionFlags.None,0);
                // Bound transient memory independently of the final grid.
                maxRows=256;
            }
            catch
            {
                shader?.Dispose();context.Dispose();device.Dispose();throw;
            }
        }

        internal void ReleaseScratch()
        {
            context.ClearState();
            rasterizer?.Dispose();rasterizer=null;
            scratch?.Dispose();scratch=null;
            context.Flush();
        }
        internal bool Dispatch(Pass p,CancellationToken token)
        {
            using var timing=RenderTrace.Measure("gpu.compute");
            int n=p.Side;
            int rows=Min(n,maxRows);
            int need=checked(n*Min(n,rows+2*p.Halo));
            if(scratch==null || scratch.Capacity<need)
            {
                scratch?.Dispose(); scratch=null;
                scratch=new Workspace(device,need);
            }
            var w=scratch;
            bool forms=p.Geometry!=null;
            if(forms)shape??=device.CreateComputeShader(natural.Value.Span);
            context.CSSetShader(forms?shape!:shader);
            context.CSSetConstantBuffer(0,constants);
            if(!ReferenceEquals(w.Table,p.Table))
            {
                w.Upload(context,4,p.Table.AsSpan());
                w.Table=p.Table;
            }
            context.CSSetShaderResources(0,w.Resources);
            // Issue the next band before reading the previous one. The
            // staging buffers rotate independently of the input scratch.
            int previous=0,offset=0,slot=0;
            for(int first=0;first<n;first+=rows)
            {
                if(token.IsCancellationRequested)return false;
                int end=Min(n,first+rows),top=Max(0,first-p.Halo),bottom=Min(n,end+p.Halo);
                int size=n*(bottom-top),start=n*top,length=(end-first)*n;
                var parameters=p.Parameters;
                parameters[28]=top; parameters[29]=first; parameters[30]=end; parameters[31]=length;
                context.UpdateSubresource(parameters,constants);
                w.Upload(context,0,p.Height.AsSpan(start,size));
                if(p.Smooth!=null)w.Upload(context,1,p.Smooth.AsSpan(start,size));
                if(p.Horizon!=null)w.Upload(context,2,p.Horizon.AsSpan(start,size));
                if(p.Extra!=null)w.Upload(context,3,p.Extra.AsSpan(first*n,length));
                else if(p.Zones!=null)
                {
                    // Pack four zone bytes per uint. Edge bands can end at
                    // unaligned byte offsets, so explicitly pad the final word.
                    var packed=MemoryMarshal.AsBytes(w.Zones.AsSpan(0,(length+3)/4));
                    p.Zones.AsSpan(first*n,length).CopyTo(packed);
                    w.Upload(context,3,w.Zones.AsSpan(0,(length+3)/4));
                }
                context.CSSetUnorderedAccessView(0,w.View);
                using(RenderTrace.Measure("gpu.compute.submit"))
                    context.Dispatch((uint)((n+15)/16),(uint)((end-first+15)/16),1);
                context.CSUnsetUnorderedAccessView(0);
                int count=p.Plan==null && !forms ? length : length*2;
                using(RenderTrace.Measure("gpu.compute.copy"))
                    context.CopySubresourceRegion(w.Readable[slot],0,0,0,0,w.Target,0,new Box(0,0,0,count*4,1,1));
                slot=1-slot;
                if(previous>0 && !Read(w.Readable[slot],offset,previous))return false;
                previous=length;offset=first*n;
            }
            return Read(w.Readable[1-slot],offset,previous);
            bool Read(ID3D11Buffer staging,int start,int length)
            {
                int count=p.Plan==null && !forms ? length : length*2;
                MappedSubresource read;
                using(RenderTrace.Measure("gpu.compute.map"))
                    read=context.Map(staging,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
                try
                {
                    using var transfer=RenderTrace.Measure("gpu.compute.read");
                    if(token.IsCancellationRequested)return false;
                    var values=read.AsSpan<int>(count);
                    values[..length].CopyTo(p.Colour.AsSpan(start,length));
                    if(p.Plan!=null)values[length..].CopyTo(p.Plan.AsSpan(start,length));
                    if(p.Geometry!=null)
                    {
                        MemoryMarshal.Cast<int,float>(values[length..]).CopyTo(p.Geometry.AsSpan(start,length));
                        Interlocked.Add(ref GeometrySamples,length);
                    }
                }
                finally{context.Unmap(staging);}
                Interlocked.Increment(ref Dispatches);
                Interlocked.Add(ref Samples,length);
                return !token.IsCancellationRequested;
            }
        }
        public void Dispose()
        {
            context.ClearState();
            rasterizer?.Dispose();scratch?.Dispose();constants.Dispose();shader.Dispose();shape?.Dispose();
            context.Dispose();device.Dispose();
        }
    }
    // Reuse the largest band. Only the live byte range is uploaded/mapped,
    // including when a 4K job is immediately followed by a 1K job.
    sealed class Workspace : IDisposable
    {
        internal readonly int Capacity;
        internal readonly ID3D11Buffer[] Inputs=new ID3D11Buffer[5];
        internal readonly ID3D11ShaderResourceView[] Resources=new ID3D11ShaderResourceView[5];
        internal readonly ID3D11Buffer Target;
        internal readonly ID3D11Buffer[] Readable=new ID3D11Buffer[2];
        internal readonly ID3D11UnorderedAccessView View;
        internal readonly int[] Zones;
        internal int[]? Table;
        internal Workspace(ID3D11Device d,int count)
        {
            Capacity=count;
            Zones=new int[(count+3)/4];
            try
            {
                ID3D11Buffer Buffer(uint size,BindFlags flags)=>d.CreateBuffer(size*4,flags,
                    ResourceUsage.Default,CpuAccessFlags.None,ResourceOptionFlags.BufferStructured,4);
                for(int i=0;i<Inputs.Length;i++)
                {
                    Inputs[i]=Buffer(i==4?100000u:(uint)count,BindFlags.ShaderResource);
                    Resources[i]=d.CreateShaderResourceView(Inputs[i]);
                }
                Target=Buffer(2*(uint)count,BindFlags.UnorderedAccess);
                View=d.CreateUnorderedAccessView(Target);
                for(int i=0;i<Readable.Length;i++)
                    Readable[i]=d.CreateBuffer((uint)(count*8),BindFlags.None,ResourceUsage.Staging,
                        CpuAccessFlags.Read,ResourceOptionFlags.None,0);
            }
            catch{Dispose();throw;}
        }
        internal void Upload<T>(ID3D11DeviceContext context,int slot,Span<T> data) where T:unmanaged
        {
            using var timing=RenderTrace.Measure("gpu.compute.upload");
            int bytes=MemoryMarshal.AsBytes(data).Length;
            if(bytes>Inputs[slot].Description.ByteWidth)throw new ArgumentException(Ui.T("地形数据超出显存缓冲"));
            context.UpdateSubresource(data,Inputs[slot],0,0,0,new Box(0,0,0,bytes,1,1));
        }
        public void Dispose()
        {
            foreach(var resource in Resources)resource?.Dispose();
            foreach(var buffer in Inputs)buffer?.Dispose();
            foreach(var staging in Readable)staging?.Dispose();
            View?.Dispose();Target?.Dispose();
        }
    }
}
