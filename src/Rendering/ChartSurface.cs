using System.Diagnostics;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
namespace Director;

// A retained visual. Moving the camera doesn't invalidate the bitmap or
// re-submit the triangles. Only switching a cached level changes the content.
internal sealed class ChartSurface : Grid
{
    const int Side = 1024;
    readonly MatrixTransform placement = new();
    readonly ScaleTransform3D scale = new();
    readonly ModelVisual3D world = new();
    internal Model3D? ActiveModel=>SharedVisible?published:viewport.Visibility==Visibility.Visible?world.Content:null;
    readonly Viewport3D viewport = new() { IsHitTestVisible = false };
    readonly OrthographicCamera camera = new();
    readonly PerspectiveCamera lens = new();
    readonly WpfGeometryResidency geometry=new(SceneWorkers.Memory>=(16L<<30)?6:4);
    internal Action? CityStaged {get=>geometry.CityStaged; set=>geometry.CityStaged=value;}
    internal bool CityReady(Terrain scene)=>geometry.CityReady(scene);
    internal bool Staging(Terrain scene)=>geometry.Staging(scene);
    internal bool Uploaded(Terrain scene)=>geometry.Uploaded(scene);
    internal WpfGeometryResidency? EarlyUpload=>geometry.Enabled?geometry:null;
    internal void Stage(Model3DGroup? city)=>geometry.Stage(city);
    internal void Pin(Terrain scene)=>geometry.Pin(scene);
    internal void Retain(IEnumerable<Terrain> sheets,Terrain? active=null,bool prime=true,
        IEnumerable<Terrain>? residents=null)=>geometry.Retain(sheets,active,prime,residents);

    readonly Image plane = new()
    {
        Width = Side,
        Height = Side,
        Stretch = Stretch.Fill,
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false
    };
    readonly Image still=new() { IsHitTestVisible=false, Stretch=Stretch.Fill, Visibility=Visibility.Collapsed };
    readonly FrameSurfaceHost? shared;
    MapPresenter? presenter;
    public ChartSurface(bool foreground=false)
    {
        RangeOverlay=new(open=>!RendererOptions.GpuRanges?null:(open?GetPresenter():presenter)?.Layer(0));
        UnitOverlay=new(open=>!RendererOptions.GpuUnits?null:(open?GetPresenter():presenter)?.Layer(1));
        IsHitTestVisible = false; ClipToBounds = true;
        plane.RenderTransform = placement;
        RenderOptions.SetBitmapScalingMode(plane, BitmapScalingMode.Linear);
        world.Transform = scale; viewport.Camera = camera;
        viewport.Children.Add(geometry.Visual);
        RenderOptions.SetBitmapScalingMode(still,BitmapScalingMode.Linear);
        // An Image arranged directly by the grid can be clipped to the
        // window height before its render transform in a compact window.
        var sheet=new Canvas { IsHitTestVisible=false };
        sheet.Children.Add(plane);
        viewport.Children.Add(world); Children.Add(sheet); Children.Add(viewport); Children.Add(still);
        if(foreground && RendererOptions.Prototype)
        {
            Children.Add(shared=new());
            deadline=new(DispatcherPriority.Input,Dispatcher){Interval=TimeSpan.FromMilliseconds(72)};
            deadline.Tick+=(_,_)=>FlushPending();
            SizeChanged+=(_,e)=>
            {
                if(e.PreviousSize.Width<=0 || e.PreviousSize.Height<=0)return;
                resized=Stopwatch.GetTimestamp();
                ShowFallback();
                ClosePresenter();
            };
        }
        UpdateResidency();
        Loaded+=(_,_)=>{unloaded=false;UpdateResidency();};
        Unloaded+=(_,_)=>{unloaded=true;geometry.Enabled=false;ClosePresenter();};
    }

    internal Task WhenImagesIdle=>shared?.WhenIdle??Task.CompletedTask;

    bool unloaded;
    void UpdateResidency()
    {
        // GPU mode still places the active WPF model on demand for fallback.
        // Keep no off-camera models or queued uploads while it is active.
        geometry.Enabled=!closing && !unloaded && !(shared!=null && canOverlay && presenter is not {Available:false} &&
            GpuTerrain.Status is {Active:true,Id:not null}) &&
            (RenderCapability.Tier>>16)>=2;
    }

    long resized;
    internal bool SharedVisible=>shared?.Source!=null;
    internal ImageSource? StillImage=>still.Visibility==Visibility.Visible?still.Source:null;
    internal bool ShowingStill=>StillImage!=null;
    internal CameraView? MeshCamera=>requested?.Camera;
    internal readonly OverlaySlot RangeOverlay,UnitOverlay;
    internal Action? Committed;
    internal Func<OverlayMailbox,OverlayMailbox.Job?>? PrepareUnits;
    internal bool Deferred {get;private set;}
    TaskCompletionSource? completion;
    internal Task WhenPlaced=>Deferred?
        (completion??=new(TaskCreationOptions.RunContinuationsAsynchronously)).Task:Task.CompletedTask;
    readonly DispatcherTimer? deadline;
    Task retired=Task.CompletedTask;
    bool closing,canOverlay;
    MeshView? requested;
    Model3D? published;
    readonly record struct MeshView(Terrain Scene,Model3D Model,CameraView Camera,View Area,
        double Vertical,ChartSurface? Lower,Terrain? Back);

    internal Task StopAsync()
    {
        closing=true;
        geometry.Enabled=false;
        ClosePresenter();
        return retired;
    }

    void ClosePresenter()
    {
        CancelDeadline();
        canOverlay=false;
        if(presenter==null)return;
        var old=presenter;
        presenter=null;
        retired=retired.IsCompleted?old.Finished:Task.WhenAll(retired,old.Finished);
        try { shared!.Source=null; }
        finally { old.Dispose(); }
    }

    MapPresenter? GetPresenter()
    {
        // Avoid creating devices for intermediate sizes. A final redraw is
        // already scheduled by the pane when sizing ends.
        if(closing || shared==null || !IsLoaded || !canOverlay ||
            Stopwatch.GetElapsedTime(resized).TotalMilliseconds<160)return null;
        if(GpuTerrain.Status is not {Active:true,Id:{} adapter})return null;
        var dpi=VisualTreeHelper.GetDpi(this);
        int w=(int)Math.Round(ActualWidth*dpi.DpiScaleX),h=(int)Math.Round(ActualHeight*dpi.DpiScaleY);
        if(w<1 || h<1 || w>16384 || h>16384)return null;
        if(presenter!=null && !presenter.Matches(adapter,w,h))
        {
            ClosePresenter();
            canOverlay=true;
        }
        presenter??=new(shared,adapter,w,h,ShowGpu,DeviceFallback,slot=>Deferred ? PrepareUnits?.Invoke(slot):null);
        return presenter.Available?presenter:null;
    }

    void DeviceFallback()
    {
        // A lost device stays disabled until a deliberate restart. Restore
        // WPF residency and drop the dead image immediately.
        if(shared!=null)shared.Source=null;
        UpdateResidency();
        ShowFallback();
    }

    void CancelDeadline()
    {
        deadline?.Stop();
        Deferred=false;
        completion?.TrySetResult();
        completion=null;
    }

    bool TryPresent(MeshView next)
    {
        if(!SceneTile.Supports(next.Scene,next.Model,false) ||
            next.Back is {} back && !SceneTile.Supports(back,back.MovingModel??back.Model,true))
        {
            presenter?.Hide();
            using var timing=RenderTrace.Measure("viewport.unsupported");
            RenderCounters.Count("fallback.composite");
            return false;
        }
        var gpu=GetPresenter();
        if(gpu==null){presenter?.Hide();return false;}
        bool exact=gpu.Submit(next.Scene,(Model3DGroup)next.Model,next.Camera,next.Area,next.Vertical,
            next.Back,(next.Back?.MovingModel??next.Back?.Model) as Model3DGroup);
        if(exact){ShowGpu();return true;}
        if(!SharedVisible && !ShowingStill && (viewport.Visibility!=Visibility.Visible || world.Content==null))return false;
        // Keep the last complete composition (including its matching labels)
        // until the requested pose is ready. Never reset the deadline when a
        // newer input overtakes an upload; cold tiles must not stall a gesture.
        if(!Deferred)
        {
            Deferred=true;
            deadline!.Start();
        }
        return true;
    }

    void ShowGpu()
    {
        if(requested is not {} view || presenter is not {Available:true})return;
        bool redraw=Deferred;
        CancelDeadline();
        published=view.Model;
        if(!SharedVisible)
        {
            viewport.Visibility=Visibility.Collapsed;
            world.Content=null;
            still.Source=null;
            still.Visibility=Visibility.Collapsed;
            shared!.Source=presenter.Source;
            if(view.Lower?.Visibility==Visibility.Visible)view.Lower.Clear();
        }
        if(redraw)
        {
            RenderCounters.Count("viewport.skipped");
            Committed?.Invoke();
        }
    }

    internal void FlushPending()
    {
        if(!Deferred)return;
        using var timing=RenderTrace.Measure("viewport.timeout");
        RenderCounters.Count("fallback.deadline");
        ShowFallback();
    }

    void ShowFallback()
    {
        bool redraw=Deferred;
        CancelDeadline();
        if(requested is {} mesh)
        {
            if(shared!=null)shared.Source=null;
            published=null;
            if(still.Source!=null){still.Source=null;still.Visibility=Visibility.Collapsed;}
            PlaceLower(mesh.Lower,mesh.Back,mesh.Camera,mesh.Area,true,mesh.Vertical);
            PlaceViewport(mesh);
        }
        if(redraw)Committed?.Invoke();
    }

    void PlaceViewport(MeshView view)
    {
        using var timing=RenderTrace.Measure("viewport.fallback");
        if(shared!=null)RenderCounters.Count("viewport.placed");
        viewport.Visibility=Visibility.Visible;
        if(!ReferenceEquals(world.Content,view.Model))world.Content=view.Model;
        var b=view.Scene.Bounds;
        double unit=1/b.Width;
        scale.ScaleX=unit*Nav.XScale(view.Area.Center.Lat)/Nav.XScale(b.Center.Lat);
        scale.ScaleY=unit;scale.ScaleZ=unit*view.Vertical;
        ProjectionCamera next=view.Camera.Aperture>0?lens:camera;
        view.Camera.Camera(view.Scene,next);
        if(viewport.Camera!=next)viewport.Camera=next;
    }

    static void PlaceLower(ChartSurface? lower,Terrain? back,CameraView cam,View area,bool depth,double vertical)
    {
        if(lower==null)return;
        if(back!=null)lower.Place(back,cam,area,depth,vertical,true);
        else if(lower.Visibility!=Visibility.Collapsed)lower.Clear();
    }

    internal void Clear()
    {
        requested=null;
        published=null;
        ClosePresenter();
        geometry.Clear();
        plane.Source=null;still.Source=null;world.Content=null;Visibility=Visibility.Collapsed;
    }

    internal void Place(Terrain scene,CameraView cam,View v,bool depth,double vertical,bool moving,
        System.Windows.Media.Imaging.BitmapSource? plan=null,ChartSurface? lower=null,Terrain? back=null,
        bool gpu=false)
    {
        Visibility=Visibility.Visible;
        canOverlay=depth && gpu;
        UpdateResidency();
        if(depth && scene.Screen==null && scene.Model is {} model)
        {
            plane.Source=null;
            plane.Visibility=Visibility.Collapsed;
            var next=new MeshView(scene,moving?scene.MovingModel??model:model,cam,v,vertical,lower,back);
            requested=next;
            if(shared!=null)
            {
                if(canOverlay && TryPresent(next))return;
                if(!gpu)ClosePresenter();
            }
            ShowFallback();
            return;
        }
        requested=null;published=null;
        CancelDeadline();
        PlaceLower(lower,back,cam,v,depth,vertical);
        viewport.Visibility=Visibility.Collapsed;
        if(depth && scene.Screen!=null)
        {
            presenter?.Hide();
            if(shared!=null)
            {
                shared.Source=null;
                RenderCounters.Count("wpf.fine");
            }
            plane.Visibility=Visibility.Collapsed;
            still.Source=scene.Screen;still.Visibility=Visibility.Visible;
            if(canOverlay && scene.Grid?.Navigation is {} nav &&
               (nav.MovingModel??nav.Model) is Model3DGroup mesh && SceneTile.Supports(nav,mesh,false))
                GetPresenter()?.Warm(nav,mesh);
            return;
        }
        ClosePresenter();
        if(still.Source!=null){still.Source=null;still.Visibility=Visibility.Collapsed;}
        world.Content=null;
        plane.Visibility=Visibility.Visible;
        var src=plan??scene.Flat;
        if(!ReferenceEquals(plane.Source,src))plane.Source=src;
        var b=scene.Bounds;
        var ratio=Nav.XScale(v.Center.Lat)/Nav.XScale(b.Center.Lat);
        var at=cam.Project(b.Center,cam.Z);
        double size=b.Width*cam.Scale*src.PixelWidth/(src.PixelWidth-1d);
        placement.Matrix=new Matrix(size*ratio/Side,0,0,size/Side,at.X-size*ratio*.5,at.Y-size*.5);
    }
}
