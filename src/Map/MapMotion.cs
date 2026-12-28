using System.Diagnostics;
using static System.Math;
namespace Director;
public sealed partial class MapPane
{
    internal double PixelRatio(Terrain t) =>
        t.Bounds.Width / (t.Texture.PixelWidth - 1) / (FrameWidth() / (Resolution - 1));
    internal bool IsOrbit(System.Windows.Input.MouseButton b) => Depth && b == System.Windows.Input.MouseButton.Middle;
    bool interactive;
    internal View Presented { get; private set; } = new(new(43.004, 42.724), 20000);
    internal double PresentedPitch { get; private set; } = 53;
    double Ratio => Max(.25, ActualHeight / Max(1, ActualWidth));
    double FarScale(double metres,double pitch)
    {
        double angle=pitch*Nav.Rad;
        return 1/(1-CameraView.Lens(metres,Ratio,angle,Vertical)*Ratio/Tan(angle));
    }
    double Diagonal(double pitch, double width,bool depth) => depth ? Sqrt(1 + Pow(Ratio / Max(.15, Sin(pitch * Nav.Rad)), 2))*FarScale(width,pitch) : Max(1, Ratio);
    double FrameWidth() => FrameWidth(Area.Width);
    (Atlas? Atlas,View View,double Drop) guard;
    double ReliefDrop(View view)
    {
        if(Atlas==null || view.Width>120000 || view.Width<1)return 0;
        if(guard.Atlas==Atlas && guard.View==view)return guard.Drop;
        double z=Atlas.TerrainHint(view.Center);
        double drop=0;
        if(z>100)
        {
            for(int i=-1;i<=1;i++)for(int j=-1;j<=1;j++)
            {
                if(i==0&&j==0)continue;
                var p=view.Offset(view.Width*i*.7,view.Width*j*.7);
                drop=Max(drop,z-Atlas.TerrainHint(p));
            }
            drop=Min(view.Width*.60,drop*1.13);
        }
        guard=(Atlas,view,drop);
        return drop;
    }
    // At an exposed summit the far corners of a pitched camera look into
    // a lower valley. Extend the tile along the actual downward ray.
    double FrameWidth(double width)=>FrameWidth(width,Depth);
    double FrameWidth(double width,bool depth)
    {
        double diagonal=Diagonal(Pitch,width,depth);
        double baseSize=width*Max(diagonal*(depth?1.15:1.24),depth?1.55:1.24);
        if(depth)
        {
            double angle=Pitch*Nav.Rad;
            double extra=2*ReliefDrop(Area with { Width=width })*Vertical/Sin(angle);
            double reach=diagonal*width+extra*(Cos(angle)+diagonal*CameraView.Lens(width,Ratio,angle,Vertical));
            baseSize=Max(baseSize,reach*1.036);
        }
        return Ceiling(baseSize);
    }
    (double x, double y) Footprint(double pitch, View view)
    {
        if (!Depth) return (1, Ratio);
        double s=Abs(Sin(Yaw*Nav.Rad)),c=Abs(Cos(Yaw*Nav.Rad)),angle=pitch*Nav.Rad;
        double z=Ratio/Sin(angle),far=FarScale(view.Width,pitch);
        double extra=2*ReliefDrop(view)*Vertical/(view.Width*Sin(angle));
        double reach=far*(1+extra*CameraView.Lens(view.Width,Ratio,angle,Vertical));
        double rise=extra*Cos(angle);
        return (Max((c+s*(z+.112))*far,(c+s*z)*reach+s*rise),
                Max((s+c*(z+.112))*far,(s+c*z)*reach+c*rise));
    }
    bool ContainsFrame(Terrain scene, View v, double pitch)
    {
        if (Depth && scene.Model == null) return false;
        return ContainsFrame(scene.Bounds, v, pitch);
    }
    bool ContainsFrame(View b, View v, double pitch)
    {
        var (x, y) = Footprint(pitch,v);
        return Abs(b.X(v.Center)) + .5 * v.Width * x * Nav.XScale(b.Center.Lat) / Nav.XScale(v.Center.Lat) <= b.Width * .500001 &&
            Abs(b.Y(v.Center)) + .5 * v.Width * y <= b.Width * .500001;
    }
    internal bool CoversFrame(Terrain scene) => ContainsFrame(scene, Presented, PresentedPitch) ||
        backdrop != null && ContainsFrame(backdrop, Presented, PresentedPitch);
    readonly WheelNavigation zoom;
    bool watching=>zoom.Active;
    void ZoomFrame()
    {
        if(!watching || !navigation || Scene==null){zoom.Stop();return;}
        var next=zoom.Interpolate(Area);
        Presented=ContainsFrame(Scene,next,Pitch) || backdrop!=null && ContainsFrame(backdrop,next,Pitch)?next:Area;
        DrawPosted();
    }
    // A pointer press takes ownership of the camera. The last fraction
    // of a wheel step must not run behind the pointer or its hit test.
    internal void FinishWheel()
    {
        if (!watching) return;
        zoom.Stop();
        Presented = Area;
        DrawPosted();
    }
    void Present(bool moving)
    {
        zoom.Stop();
        interactive = moving;
        // The camera belongs to the user. Missing data never adjusts the
        // requested centre, pitch or scale and never blocks input.
        Presented = Area; PresentedPitch = Pitch;
        if (moving && navigation) SelectResident(true);
        DrawPosted();
    }
    void DrawPosted()
    {
        using var timing=RenderTrace.Measure("wpf.place");
        long drawStart=Terrain.TrackBake == null ? 0 : Stopwatch.GetTimestamp();
        CameraChanged?.Invoke();
        if (Scene != null && ActualWidth > 0 && ActualHeight > 0 && Camera is { } cam)
        {
            var front=ReferenceEquals(Scene,finishBase) && finish!=null && !interactive && ReferenceEquals(cam,finishCamera) ? finish : Scene;
            // Keep the high resolution material on the moving mesh and
            // during the handover to the next camera's supersampled frame.
            var detail=ReferenceEquals(front,Scene)?NavigationDetail(Scene):null;
            if(detail!=null){front=detail;if(interactive)DetailMotionFrames++;}
            cam.Fine=ReferenceEquals(front,Scene)?null:front.Data;
            if (!interactive && ReferenceEquals(front,Scene) && baseProjection is { } projected &&
                ReferenceEquals(projected.Source, Scene) && projected.Matches(this))
                front = projected.Frame;
            if(WheelTiming!=null && Depth)
                WheelTiming($"present {front.Bounds.Width:F0} uploaded={ground.Uploaded(front)} city={front.CityCount} ready={ground.CityReady(front)} moving={front.MovingModel!=null} tri={front.Triangles}");
            ground.Place(front, cam, Presented, Depth, Vertical, interactive || detail!=null, MovingPlan(front),behind,backdrop,Graphics.Gpu);
            if (Depth && interactive)
            {
                ground.Pin(front);
                if (backdrop != null) ground.Pin(backdrop);
            }
            if (drawStart!=0 && Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds>=3)
                Terrain.TrackBake?.Invoke($"place {Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds:F2} tier={RenderCapability.Tier>>16} {front.Bounds.Width:F0} city={front.CityCount} back={backdrop?.Bounds.Width:F0}");
        }
        if(!ground.Deferred)Overlay();
    }
    void MoveScene(bool wheel = false)
    {
        navigation = true;
        if(peer!=null)CancelUnusedPeer();
        if (!wheel || Scene == null) { Present(true); return; }
        interactive = true;
        PresentedPitch=Pitch;
        SelectResident(true,true);
        zoom.Start(Presented,!Depth || !Ranges.Enabled || RenderedRanges<=64,RendererOptions.Prototype && Depth);
    }
    void ApplyZoom()
    {
        double spacing=zoom.Record();
        bool burst=spacing<115;
        MoveScene(true);
        // Start expensive work within the animation, not at the end of it.
        // Exact hits can let the interpolation play through without swapping
        // a moving mesh for a static one between two consecutive notches.
        var request=Area with { Width=FrameWidth() };
        var ready = Atlas == null ? null : ReadySheet(Key,request,false);
        // A wheel burst can generate a different target every 10–20 ms.
        // Coalesce work on those intermediate views while keeping the camera live.
        bool needsUpload=Depth && ready?.MovingModel!=null && !ground.Uploaded(ready);
        int wait = ready == null || Depth && ready.Prepared ? (burst ? 32 : 8) : needsUpload ? 17 : 49;
        if(ready==null && zoom.Steps>=3 && spacing is >=46 and <83)wait=66;
        if(Atlas!=null && preloader is {IsCancellationRequested:false} &&
            loading==Key && acquiringDepth==Depth)
        {
            // Join the exact build immediately. An intermediate notch must
            // not cancel both useful levels just before the user reverses.
            if(ready==null && acquiring.Keys.Any(v=>CanSupply(Key,v,acquiringSide,request)))wait=0;
            else if(burst && ready==null)wait=68;
            else if(burst && needsUpload)wait=42;
        }
        // Hundreds of projected ranges can outlive a wheel notch. Keep
        // using the covering terrain until the current interpolation ends
        // instead of uploading a fresh full-detail scene for each notch.
        if(Ranges.Enabled && RenderedRanges>64 && Scene is {} sheet && ContainsFrame(sheet,Area,Pitch))
            wait=Max(wait,burst?115:70);
        Schedule(wait);
    }
    internal void ZoomBy(double factor)
    {
        zoom.ClearAnchors();
        Area = Area with { Width = Clamp(Area.Width * factor, 390, 1700000) };
        ApplyZoom();
    }
    internal void WheelAt(Point cursor,int delta)
    {
        using var timing=RenderTrace.Measure("camera.wheel");
        if(delta==0)return;
        Area=zoom.At(Area,cursor,delta,new(Atlas==null?null:Key,Depth,Yaw,Pitch,Vertical,RenderSize),
            Scene,Area==Presented?Camera:null);
        ApplyZoom();
    }
    internal void DragFrom(View initial, Vector delta, double yaw, double pitch, bool orbit)
    {
        using var timing=RenderTrace.Measure(orbit?"camera.orbit":"camera.pan");
        zoom.Reset();
        if (work is { IsCancellationRequested: false }) work.Cancel();
        if (orbit && Depth)
        {
            Yaw = ((yaw - delta.X * .44) % 360 + 360) % 360; Pitch = Clamp(pitch + delta.Y * .32, 18, 89);
        }
        else
        {
            double s = Depth ? Sin(yaw * Nav.Rad) : 0, c = Depth ? Cos(yaw * Nav.Rad) : 1;
            double px = Max(1, ActualWidth) / initial.Width;
            double x = -delta.X / px, y = delta.Y / (px * (Depth ? Sin(pitch * Nav.Rad) : 1));
            Area = new(initial.Offset(x * c + y * s, y * c - x * s), initial.Width);
        }
        MoveScene();
        if (!orbit) PrimePan(initial,delta,yaw,pitch);
    }
}
