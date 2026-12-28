using System.Runtime.InteropServices;
using System.Windows.Interop;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace Director;

// One texture for the lifetime of the WPF image. Rebinding alternating
// surfaces causes WPF to allocate another front buffer on every publish.
internal sealed class SharedMapSurface : IDisposable
{
    readonly int width, height;
    bool attached;
    nint device9, texture9, surface9;
    internal ID3D11Texture2D Texture { get; }

    internal SharedMapSurface(ID3D11Device device,int width,int height):this(device,width,height,0) { }

    internal SharedMapSurface Resize(ID3D11Device device,int width,int height)
    {
        ObjectDisposedException.ThrowIf(device9==0,this);
        return new(device,width,height,device9);
    }

    SharedMapSurface(ID3D11Device device,int width,int height,nint parent)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        this.width = width;
        this.height = height;
        try
        {
            if(parent==0)
            {
                using var dxgi=device.QueryInterface<IDXGIDevice>();
                using var card=dxgi.GetAdapter();
                device9=D3D9.Open(card.Description.Luid);
                RenderCounters.Count("interop.open");
            }
            else
            {
                // Only transfer the 9Ex device between consecutive sizes of
                // one layer, after the old WPF image has detached.
                Marshal.AddRef(parent);
                device9=parent;
                RenderCounters.Count("interop.resize");
            }

            // A legacy shared handle belongs to the allocation. It is not a
            // Win32 NT handle and must never be passed to CloseHandle.
            var handle = D3D9.CreateTarget(device9, (uint)width, (uint)height, out texture9, out surface9);
            Texture = device.OpenSharedResource<ID3D11Texture2D>(handle);
            var desc = Texture.Description;
            if (desc.Format != Format.B8G8R8A8_UNorm || (desc.BindFlags & BindFlags.RenderTarget) == 0)
                throw new NotSupportedException($"Unsupported shared target {desc.Format}, {desc.BindFlags}.");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // Dispatcher only. Never wait on the WPF render thread or a GPU query.
    static bool TryLock(D3DImage image)
    {
        image.VerifyAccess();
        if (image.TryLock(new Duration(TimeSpan.Zero))) return true;
        // WPF D3DImage.LockImpl increments its lock count even when
        // the wait times out. Balance it or a retry bypasses synchronization.
        image.Unlock();
        return false;
    }

    internal static bool TryBegin(D3DImage image)
    {
        if (!image.IsFrontBufferAvailable)
            throw new InvalidOperationException("D3DImage front buffer is unavailable.");
        return TryLock(image);
    }

    internal void Publish(D3DImage image)
    {
        ObjectDisposedException.ThrowIf(surface9 == 0, this);
        if(!attached)
        {
            image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surface9);
            attached=true;
            RenderCounters.Count("surface.bind");
        }
        image.AddDirtyRect(new Int32Rect(0, 0, width, height));
    }

    internal static bool TryDetach(D3DImage image)
    {
        if (!TryLock(image)) return false;
        try { image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0); }
        finally { image.Unlock(); }
        return true;
    }

    public void Dispose()
    {
        if (device9 == 0) return;
        Texture?.Dispose();
        if (surface9 != 0) Marshal.Release(surface9);
        if (texture9 != 0) Marshal.Release(texture9);
        Marshal.Release(device9);
        surface9 = texture9 = device9 = 0;
    }

    // Only D3DImage needs D3D9Ex. These five ABI slots follow d3d9.h,
    // including inherited IUnknown methods. No D3D9 rendering or swap chain
    // presentation occurs here.
    static class D3D9
    {
        const uint SdkVersion = 32, Hardware = 1, PreserveFpu = 2, Multithreaded = 4, HardwareVertexProcessing = 64;
        const uint Discard = 1, RenderTarget = 1, A8R8G8B8 = 21, DefaultPool = 0;

        [StructLayout(LayoutKind.Sequential)]
        struct PresentParameters
        {
            internal uint Width, Height, Format, Count, Multisample, Quality, SwapEffect;
            internal nint Window;
            internal uint Windowed, AutoDepth, DepthFormat, Flags, Refresh, Interval;
        }

        [DllImport("d3d9.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        static extern int Direct3DCreate9Ex(uint sdk, out nint api);
        [DllImport("user32.dll")]
        static extern nint GetDesktopWindow();

        delegate uint GetAdapterCount(nint api);
        delegate int GetAdapterLuid(nint api, uint index, out long luid);
        delegate int CreateDeviceEx(nint api, uint index, uint type, nint window, uint flags,
            ref PresentParameters present, nint fullscreen, out nint device);
        delegate int CreateTexture(nint device, uint w, uint h, uint levels, uint usage, uint format,
            uint pool, out nint texture, ref nint shared);
        delegate int GetSurfaceLevel(nint texture, uint level, out nint surface);

        static T Method<T>(nint instance, int slot) where T : Delegate =>
            Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

        static void Check(int result, string operation)
        {
            if (result < 0) throw new COMException($"D3D9Ex {operation} failed (0x{result:X8}).", result);
        }

        internal static nint Open(long adapter)
        {
            Check(Direct3DCreate9Ex(SdkVersion, out var api), nameof(Direct3DCreate9Ex));
            try
            {
                var count = Method<GetAdapterCount>(api, 4)(api);
                var luid = Method<GetAdapterLuid>(api, 21);
                for (uint index = 0; index < count; index++)
                {
                    if (luid(api, index, out var id) < 0 || id != adapter) continue;
                    var present = new PresentParameters
                    {
                        Width = 1, Height = 1, Count = 1, Windowed = 1,
                        SwapEffect = Discard, Window = GetDesktopWindow()
                    };
                    Check(Method<CreateDeviceEx>(api, 20)(api, index, Hardware, present.Window,
                        PreserveFpu | Multithreaded | HardwareVertexProcessing, ref present, 0, out var device),
                        nameof(CreateDeviceEx));
                    return device;
                }
                throw new NotSupportedException($"No D3D9Ex adapter matches DXGI LUID {adapter:X16}.");
            }
            finally { Marshal.Release(api); }
        }

        internal static nint CreateTarget(nint device, uint w, uint h, out nint texture, out nint surface)
        {
            nint shared = 0;
            Check(Method<CreateTexture>(device, 23)(device, w, h, 1, RenderTarget, A8R8G8B8, DefaultPool,
                out texture, ref shared), nameof(CreateTexture));
            if (shared == 0) throw new NotSupportedException("D3D9Ex returned no shared texture handle.");
            Check(Method<GetSurfaceLevel>(texture, 18)(texture, 0, out surface), nameof(GetSurfaceLevel));
            return shared;
        }
    }
}
