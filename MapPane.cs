using System.Windows.Input;
using System.Diagnostics;
using static System.Math;
using static Director.Ink;
namespace Director;
public sealed class Layer : FrameworkElement
{
    public Action<DrawingContext>? Draw;
    DrawingVisual? retained;
    Func<bool>? waiting;
    internal long Holds {get;private set;}
    internal void RetainWhile(Func<bool> pending)
    {
        waiting=pending;
        AddVisualChild(retained=new DrawingVisual());
    }
    protected override int VisualChildrenCount=>retained==null?0:1;
    protected override Visual GetVisualChild(int index)=>index==0 && retained!=null
        ?retained:throw new ArgumentOutOfRangeException(nameof(index));
    protected override void OnRender(DrawingContext dc)
    {
        if(retained==null){Draw?.Invoke(dc);return;}
        // An invalidation may already be queued when the next pose arrives.
        // Leaving the child unopened keeps its complete prior display list.
        if(waiting!()){Holds++;return;}
        using var frame=retained.RenderOpen();
        Draw?.Invoke(frame);
    }
}
public sealed partial class MapPane : Grid
{
    readonly Layer layer = new();
    internal Task StopPresentationAsync()=>ground.StopAsync();
    internal Task PresentationPending=>ground.WhenPlaced;
    readonly ChartSurface behind = new(), ground = new(foreground:true);
    public Atlas? Atlas;
    public Terrain? Scene;
    public View Area = new(new(43.004, 42.724), 20000);
    public double Pitch = 36, Vertical = 1;
    double heading;
    // A plan always faces north. Retain the user's 3D bearing when they
    // briefly open a plan to edit a waypoint or check an instrument.
    public double Yaw { get => Depth ? heading : 0; set => heading = value; }
    public bool Depth = true, Ultra = true, Buildings = true, Names = true, ShowStatic = true, Live, Feet = true, Knots;
    public string Mode = "relief";
    Terrain.LightingCache lightCache=new();
    internal MapLight Light {get;private set;}=MapLight.Dusk;
    internal void Illuminate(MapLight light)
    {
        if(Light==light)return;
        Light=light;
        preloader?.Cancel();districtJob?.Cancel();
        PreloadStatus?.Invoke("");
        Atlas?.PrepareChart(Light);
        if(Depth && Atlas!=null)Schedule(6);
    }
    public Flight? Active;
    public int FocusIndex;
    internal int CurrentLeg=-1;
    internal double? DraftAltitude;
    internal bool DraftAgl;
    public List<Flight> Routes = [], Statics = [];
    public Group? Current;
    public List<Geo> Draft = [];
    public Town? Target;
    public double? Time;
    public string Tool = "选择";
    public bool ShowSpots = true;
    public readonly Profile Section = new();
    public Action<string>? Info, CursorInfo;
    internal Action<Geo,string,string>? CursorPosition;
    internal bool WindowOverlay;
    internal Thickness WorkspaceInsets;
    internal Action? CameraChanged;
    internal Action<string>? FinishChanged;
    public Action<Geo, int>? Clicked;
    public Action<Flight, int>? Chosen;
    public Action<Group>? Picked;
    public Action<string>? Error;
    public Task Pending = Task.CompletedTask;
    public Server? Server;
    CancellationTokenSource? work;
    public MapPane()
    {
        builds=new(Dispatcher);
        zoom=new(Dispatcher,ZoomFrame);
        ground.Committed=Overlay;
        if(RendererOptions.Prototype)
        {
            bool PendingFrame()=>ground.Deferred;
            layer.RetainWhile(PendingFrame);
            motionLayer.RetainWhile(PendingFrame);
            weaponLayer.RetainWhile(PendingFrame);
            if(RendererOptions.GpuUnits)ground.PrepareUnits=PrepareUnitFrame;
        }
        rangeFrames=new(Overlay,message=>Error?.Invoke(message),ground.RangeOverlay);
        Unloaded += (_, _) => zoom.Stop();
        ground.CityStaged = () =>
        {
            if (Depth && interactive && navigation && IsLoaded) RefreshCoverage();
        };
        ClipToBounds = true; Background = B("#091925");
        Children.Add(behind); Children.Add(ground); Children.Add(layer); Children.Add(motionLayer); Children.Add(weaponLayer);
        InitMotion();
        weaponLayer.Draw=DrawWeapons;
        weaponAnimation.Tick+=AnimateWeapons;
        Unloaded+=(_,_)=>weaponAnimation.Stop();
        layer.Draw = Draw;
        MouseLeave += (_, _) => { if (rubber != null) { rubber = null; Overlay(); } };
        MouseDown += Down; MouseMove += Move; MouseUp += Up;
        MouseWheel += (_, e) => { if (origin == null) WheelAt(e.GetPosition(this), e.Delta); e.Handled = true; };
        LostMouseCapture += (_, _) => { if (origin != null) { origin = null; moving = -1; dragPreview=null; movingDraft = null; movingGroup = null; Cursor = Cursors.Arrow; Schedule(0); } };
        SizeChanged += (_, e) =>
        {
            Redraw();
            if (Atlas != null && e.NewSize.Width > 0 && e.NewSize.Height > 0) Schedule(190);
        };
    }
    CameraView? cameraCache;
    (View view, double w, double h, double yaw, double pitch, double z, Terrain scene) previousCamera;
    CameraView? Camera
    {
        get
        {
            if (Scene == null) { cameraCache = null; previousCamera = default; return null; }
            bool model = Depth && Scene.Model != null;
            var key = (Presented, ActualWidth, ActualHeight, model ? Yaw : 0, model ? PresentedPitch : 90, Vertical, Scene);
            if (cameraCache == null || !ReferenceEquals(previousCamera.scene,Scene) || previousCamera != key)
            {
                previousCamera = key;
                cameraCache = new(Presented,Max(1,ActualWidth),Max(1,ActualHeight),previousCamera.yaw*Nav.Rad,
                    previousCamera.pitch*Nav.Rad,Vertical,Scene.Data,Scene.Bounds);
            }
            return cameraCache;
        }
    }
    public void Go(View v, bool reset = true, Geo[]? taskPoints = null)
    {
        if (reset) { Yaw = 0; Pitch = 36; Target = null; }
        preloader?.Cancel(); panSeed = null; PreloadStatus?.Invoke("");
        zoom.Reset();
        focusZones = taskPoints ?? [];
        navigation = false; backdrop = null;
        Area = v;
        if (Atlas != null && Scene != null) SelectResident(false);
        Present(true); Schedule();
    }
    public void SetAtlas(Atlas a)
    {
        if (Atlas == a) return;
        bool replacing = Atlas != null;
        if(Atlas?.Ground!=a.Ground)Atlas?.Ground?.ReleaseNative();
        Atlas?.Places.LoadedCity?.Records.Release();
        if(Atlas?.Roads is {IsCompletedSuccessfully:true} roads)roads.Result?.Records.Release();
        Cancel(); ResetResident(); rangeFrames.SetAtlas(a); lightCache=new(); ClearFinish(); Scene = null; previousCamera = default; cameraCache = null; airportHits.Clear(); Atlas = a; Target = null; Section.Clear();
        // A theatre switch drops hundreds of megabytes of large arrays and
        // meshes in one go. If the managed heap is already large, request an
        // non-compacting background collection here, never on a pointer
        // event. Optimized can skip the request even after multiple map
        // switches leave several GiB of discarded terrain in the LOH.
        if (replacing && GC.GetTotalMemory(false) >= Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 10,
            1536L << 20, 3072L << 20))
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking:false, compacting:false);
        a.PrepareChart(Light);
        if (Buildings) a.PrepareBuildings();
    }
    public void Redraw()
    {
        if (Depth && Scene is { Model:null } plan && Atlas != null)
        {
            SelectResident(false);
            // Keep the actual roofs on screen until their 3D counterparts
            // arrive. Never flash the empty theatre overview in between.
            if(Scene?.CityCount==0 && CoversPlan(plan))
            {
                Scene=plan;backdrop=null;
            }
        }
        Present(false);
    }
    public void Overlay()
    {
        // The accepted camera will invalidate every layer at commit.
        // A live snapshot must not move symbols over the preceding frame.
        if(ground.Deferred)return;
        layer.InvalidateVisual();
        motionLayer.InvalidateVisual();
        weaponLayer.InvalidateVisual();
    }
    bool cityMissing, reused;
    long elapsed;
    internal void DescribeMap()
    {
        if (Scene is not { } result) return;
        bool depth = Depth, hit = reused;
        string built = result.CityCount > 0 ? Ui.F($"  ·  楼体 {result.CityCount:N0} 栋") : cityMissing ? Ui.T("  ·  未读取 DCS 城市模型") : result.Houses.Count > 0 ? Ui.F($"  ·  {result.Houses.Count} 楼体") : "";
        string scale = depth ? Ui.F($"自适应 · {result.Triangles / 10000d:0.0} 万面") : $"{result.Flat.PixelWidth}²";
        string coarse = result.Coarsest > Max(60, Area.Width / 130) ? Ui.T(" · 局部粗采样，建议精采") : "";
        string backend = !Graphics.Gpu ? "CPU" :
            result.Accelerated && GpuTerrain.Status.Active ? "GPU" : Ui.T("CPU 回退");
        string quality = depth ? $"3D {Graphics.Grade}" : "2D";
        string loaded=Atlas?.Ground?.Preloaded==true ? Ui.T("  ·  全战区地表已预读") : "";
        Info?.Invoke($"{result.DisplaySource}  ·  {quality} / {backend}  ·  {scale}{built}  ·  {(hit ? Ui.T("复用") : elapsed + " ms")}{coarse}{loaded}");
    }
    internal bool SamplingArea => survey != null;
    public Action<bool>? Sampling;
    public Action<string>? SurveyStatus;
    CancellationTokenSource? survey;
    public void Cancel() { rangeFrames.CancelPrime(); ResetRanges(); zoom.Stop(); peer?.Owner.Cancel(); work?.Cancel(); survey?.Cancel(); preloader?.Cancel(); districtJob?.Cancel(); }
    public void ToggleSurvey()
    {
        if (survey != null) { survey.Cancel(); return; }
        if (Atlas == null || Scene == null) { Error?.Invoke(Ui.T("请等待地图载入")); return; }
        if (Server?.Current?.Theatre != Atlas.Region || Server.Current.Paused)
        {
            Error?.Invoke(Ui.T("精采需要运行同地图的主机。当前仍可浏览已保存的高程。")); return;
        }
        if (Area.Width > 150000) { Error?.Invoke(Ui.T("请先放大到 150 公里以内再精采")); return; }
        work?.Cancel(); survey = new();
        Sampling?.Invoke(true); Pending = Collect(Atlas, Server, Area, survey);
    }
    async Task Collect(Atlas atlas, Server server, View view, CancellationTokenSource current)
    {
        var token = current.Token;
        string? error = null;
        try
        {
            var sampler=new TerrainSurvey(atlas,server,view with {Width=FrameWidth()},Info);
            var status=await sampler.Collect(()=>Refresh(token,0,false,true),token);
            if(status!=null && survey==current)SurveyStatus?.Invoke(status);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { error = ex.Message; }
        finally
        {
            if (survey == current)
            {
                survey = null; Sampling?.Invoke(false);
                if (error != null || token.IsCancellationRequested)
                {
                    Info?.Invoke(Scene?.DisplaySource ?? Ui.T("已停止"));
                    if (error != null) Error?.Invoke(error);
                    else SurveyStatus?.Invoke(Ui.T("已停止精采，已完成的地形块已保留"));
                }
            }
            current.Dispose();
        }
    }
    long requestedAt;
    public void Schedule(int delay = 0, bool refresh = false)
    {
        requestedAt = Stopwatch.GetTimestamp();
        CancelUnusedPeer();
        // A projection or layer change should not compete with the previous
        // view's zoom pyramid while building its first visible sheet.
        if (preloader != null && (Atlas == null || loading != Key || acquiringDepth != Depth))
            preloader.Cancel();
        if (survey != null) { survey.Cancel(); survey = null; Sampling?.Invoke(false); }
        work?.Cancel(); work?.Dispose(); work = new(); Pending = Refresh(work.Token, delay, refresh);
    }
    async Task Refresh(CancellationToken token, int delay, bool refresh, bool cacheOnly = false)
    {
        try
        {
            Terrain? earlyTile = null;
            Task<Projection?>? early = null;
            if (delay > 0)
            {
                if (Depth && navigation && !refresh && !cacheOnly && Atlas != null)
                {
                    earlyTile = ReadySheet(Key,Area with { Width=FrameWidth() },false);
                    early = ProjectBase(earlyTile, token, delay>32 ? (zoom.Steps>=3?25:14) : 0);
                }
                if(!await SceneWorkers.Completed(Task.Delay(delay,token)))return;
                // Drain pending pointer input before committing to a new build.
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                if(token.IsCancellationRequested)return;
            }
            if (Atlas == null) return;
            var atlas = Atlas; bool depth = Depth, houses = Buildings, ultra = Refine;
            string mode = Mode;
            double size = FrameWidth();
            var v = Area with { Width = size };
            var n = Resolution;
            var fromInput = navigation;
            if (!fromInput) _ = PrepareDistrict();
            var watch = Stopwatch.StartNew();
            async Task Publish(Terrain result, bool hit)
            {
                if(token.IsCancellationRequested)return;
                var projection = ReferenceEquals(earlyTile,result) ? early : ProjectBase(result,token);
                if (depth && projection != null) ground.Stage(result.BuildingsModel);
                var frame = projection == null ? null : await projection;
                if (!fromInput && World == null && atlas.SafetyChart is { } safety &&
                    !await SceneWorkers.Completed(safety.WaitAsync(token)))return;
                if (token.IsCancellationRequested || Atlas != atlas || Depth != depth || Mode != mode || result.Revision != atlas.Revision) return;
                baseProjection = frame != null && frame.Matches(this) ? frame : null;
                backdrop = null;
                Scene = result; navigation = false; cache.Touch(result,Depth); RetainGeometry(); Section.Rebuild(result.Data); Redraw();
                PrepareSurround(!fromInput);
                if (!cacheOnly)
                {
                    QueueFinish(result,token);
                    TrimAfterMotion(token);
                }
                cityMissing = houses && atlas.Places.Direct && size <= CityScene.Extent && atlas.Places.City == null;
                elapsed = watch.ElapsedMilliseconds;
                reused = hit;
                DescribeMap();
                // A retained GPU frame commits later than scene selection.
                // CameraQuiet and export must see the actual overlay pose.
                await ground.WhenPlaced;
            }
            async Task Render(bool force)
            {
                var current = Key;
                var ready=force?null:await ResolveSheet(current,v,depth,fromInput,refresh || cacheOnly,token);
                if(token.IsCancellationRequested || Atlas!=atlas || current!=Key || depth!=Depth)return;
                if (ready != null && (!depth || !ready.Prepared))
                {
                    await Publish(ready, true); return;
                }
                // A fast first pass is useful for an empty map or an explicit jump.
                // During navigation it would replace an existing detailed foreground.
                bool keepCity=depth && Scene!=null && CoversPlan(Scene) && atlas.Places.Direct &&
                    size<=CityScene.Extent && mode!="sat";
                bool preview = !cacheOnly && !force && (!fromInput || Scene == null)
                    && ready == null && (keepCity || NeedsFirstPass(depth));
                void ShowFirst(Terrain quick)
                {
                    if(!ContainsFrame(quick,Area,Pitch))return;
                    if(keepCity)
                    {
                        if(quick.CityCount==0 || Scene==null || !CoversPlan(Scene))return;
                    }
                    else if(!NeedsFirstPass(depth))return;
                    Scene=quick;
                    backdrop=null;
                    DrawPosted();
                    Info?.Invoke(Ui.T("已载入地形，正在加载精细地形…"));
                }
                bool Current()=>Atlas==atlas && Depth==depth && Key==current;
                var relight=force || !depth || ready!=null ? null : cache.ForRelighting(current,v,n);
                var scene=await builds.Build(new(current,v,n,depth,lightCache,keepCity),ready,relight,
                    Current,preview?ShowFirst:null,depth?ground.EarlyUpload:null,token);
                if(scene==null || token.IsCancellationRequested || !Current())return;
                if(mode!="sat"||scene.Satellite is Terrain.Imagery.None or Terrain.Imagery.Complete)Remember(current,scene);
                await Publish(scene,ready!=null);
            }
            if (Scene == null) Info?.Invoke(Ui.T("正在生成地图…"));
            await Render(false);
            if(token.IsCancellationRequested)return;
            if(cacheOnly || !TerrainSurvey.Needed(Server,atlas,Scene,depth,refresh))return;
            if(Server==null)throw new InvalidOperationException(Ui.T("请先连接运行相同地图的 DCS 主机"));
            if(Scene==null)return;
            var sampler=new TerrainSurvey(atlas,Server,v,Info);
            if(!await sampler.Refine(Scene,ultra,refresh,token))return;
            watch.Restart();
            await Render(true);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!token.IsCancellationRequested) { Info?.Invoke(Scene?.DisplaySource ?? Ui.T("地图加载失败")); Error?.Invoke(ex.Message); } }
    }
    internal Action? FrameObserver { get; set; }
    internal Action<string>? WheelTiming { get; set; }
    readonly List<(Point center,Flight flight,int index)> waypointHits=[];
    bool HitNumber(Point p,out Flight flight,out int index)
    {
        var hit=waypointHits.LastOrDefault(h=>(p-h.center).Length<=17);
        flight=hit.flight;index=hit.index;return flight!=null;
    }
    void Draw(DrawingContext dc)
    {
        using var timing=RenderTrace.Measure("wpf.submit");
        long drawStart=WheelTiming==null?0:Stopwatch.GetTimestamp();
        FrameObserver?.Invoke();
        if (Camera is not { } cam || Scene == null || Atlas == null) return;
        waypointHits.Clear();
        var chart = new Chart(dc, cam, Presented, ActualWidth, ActualHeight, 1, cam.Fine!=null && finish!=null?finish:Scene){WaypointHits=waypointHits,DragPreview=dragPreview};
        if(WindowOverlay)chart.SetWorkspace(WorkArea);
        if (Mode=="relief" && cam.Aperture>0)
        {
            dc.PushOpacity(Min(1,cam.Aperture*2.85));
            dc.DrawRectangle(Sky.For(Scene.Light).Fog,null,new Rect(0,0,ActualWidth,ActualHeight));
            dc.Pop();
        }
        if (!Depth) chart.Ground(Mode, interactive, true);
        if (!Live && Ranges.Enabled) DrawRanges(dc,cam);
        else if(!Ranges.Enabled && (rangeFrames.Request!=null || RenderedRanges!=0)) ResetRanges();
        if (!Live) DrawMissionSymbols(dc,cam,chart);
        if (!Live)
        {
            DrawSupportRoutes(dc,cam,chart);
            foreach (var g in Routes.Where(Shows).OrderBy(g => g == Active ? 1 : 0))
                if(g==Active || Active?.SupportIds.Contains(g.Id)!=true)
                    chart.Route(g, g == Active ? FocusIndex : -1, Time);
            DrawSupportLabels(dc,chart);
            if (Active?.Frame is { } f && !Depth)
            {
                double size = 1424d * 40075016 * Cos(Nav.FromY(f.Y) * Nav.Rad) / f.Scale * cam.Scale;
                var p = cam.Project(new(Nav.FromY(f.Y), (f.X - .5) * 360));
                dc.DrawRectangle(null, new Pen(B(White), 1.5) { DashStyle = DashStyles.Dash }, new(p.X - size / 2, p.Y - size / 2, size, size));
            }
        }
        if (Target != null)
        {
            var p = cam.Project(Target.At);
            dc.DrawEllipse(null, new Pen(B(Gold), 2), p, 8, 8); chart.Pin(p, Target.DisplayName, Gold);
        }
        if(drawStart!=0)WheelTiming?.Invoke($"symbols {Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds:F2}");
        DrawInstruments(dc, cam, chart);
        chart.Runways(Atlas.Places, Names, airportHits);
        chart.Towns(Atlas.Places, Names, interactive);
        if(drawStart!=0)WheelTiming?.Invoke($"chart {Stopwatch.GetElapsedTime(drawStart).TotalMilliseconds:F2}");
        if (ShowSpots && Depth && !interactive) chart.Elevations(Scene.Spots);
        if (!WindowOverlay && !Section.B.HasValue) chart.ScaleBar(!Live && Offline?.Print.Nautical==true);
        Section.Draw(dc,cam,ActualWidth,ActualHeight,WindowOverlay?86:0);
        if (WindowOverlay)
        {
            if (Mode=="sat")
            {
                string credits=Scene.Satellite==Terrain.Imagery.Missing?Ui.T("卫星影像不可用，显示本机地形"):
                    (Scene.Satellite==Terrain.Imagery.Partial?Ui.T("部分影像不可用   /   "):"")+"Esri · Vantor · Earthstar Geographics · GIS User Community";
                var space=WorkArea;
                double w=Min(485,space.Width-95);
                if(w>=80)
                {
                    var text=PinLabel(credits,11.5,White,w);
                    var r=new Rect(space.Left+5,space.Bottom-27,text.Width+18,23);
                    dc.DrawRoundedRectangle(B("#CA0D2036"),null,r,8,8);
                    dc.DrawText(text,new(r.X+9,r.Top+3.5));
                }
            }
            return;
        }
        var center = new Point(ActualWidth - 38, 41);
        dc.DrawEllipse(B("#CB0B1824"), new Pen(B("#66FFFFFF"), 1), center, 26, 26);
        dc.PushTransform(new RotateTransform(-Yaw, center.X, center.Y));
        Text(dc, "N", center.X - 5, center.Y - 24, 11, Aqua, true);
        Line(dc, new(center.X, center.Y - 9), new(center.X, center.Y + 13), White, 2);
        Line(dc, new(center.X - 4, center.Y + 2), new(center.X, center.Y - 9), Aqua, 3);
        Line(dc, new(center.X + 4, center.Y + 2), new(center.X, center.Y - 9), Aqua, 3); dc.Pop();
        if (Mode == "sat") Text(dc, "Esri · Vantor · Earthstar Geographics · GIS User Community", Max(3, ActualWidth - 365), ActualHeight - 20, 11);
    }
    public string Readout(Member u) => (Knots ? $"{u.Speed / 1.852:0} kt" : $"{u.Speed:0} km/h") + "  " + (Feet ? $"{u.Alt / .3048:0} ft" : $"{u.Alt:0} m");
    Point anchor;
    View? origin;
    int moving = -1;
    Waypoint? dragPreview;
    Point dragStart;
    internal bool CancelWaypointDrag()
    {
        if(moving<0)return false;
        moving=-1;origin=null;dragPreview=null;ReleaseMouseCapture();Cursor=Cursors.Arrow;Overlay();
        return true;
    }
    internal bool StartWaypointDrag(Point p)
    {
        if(Live || PickingRange || !(Tool=="拖动" || !Depth&&Tool=="选择") || Camera is not {} cam)return false;
        if(!HitNumber(p,out var flight,out var i))
        {
            if(Depth)return false;
            foreach(var route in Routes.Where(Shows).OrderByDescending(g=>g==Active))
            {
                i=Enumerable.Range(0,route.Points.Count).OrderByDescending(n=>n==FocusIndex)
                    .FirstOrDefault(n=>(cam.Project(route.Points[n].Pos)-p).Length<14,-1);
                if(i>=0){flight=route;break;}
            }
            if(i<0||flight==null)return false;
        }
        Chosen?.Invoke(flight,i);
        var w=flight.Points[i];
        var ground=cam.Surface.Height(w.Pos);
        dragStart=cam.Project(w.Pos,w.Agl?ground+w.Alt:Max(ground,w.Alt));
        anchor=p;moving=i;Cursor=Cursors.SizeAll;
        return true;
    }
    internal void PreviewWaypointDrag(Point p,bool commit)
    {
        if(moving<0 || Active==null || moving>=Active.Points.Count || Camera is not {} cam)return;
        var w=Active.Points[moving];
        Point screen=dragStart+(p-anchor);
        var pos=w.Pos;
        for(int j=0;j<(cam.Three?5:1);j++)
        {
            double z=cam.Surface.Height(pos);
            pos=cam.OnPlane(screen.X-ActualWidth/2,screen.Y-ActualHeight/2,w.Agl?w.Alt+z:Max(w.Alt,z));
            if(!pos.Valid){CancelWaypointDrag();return;}
        }
        if(commit)
        {
            int point=moving;
            moving=-1;dragPreview=null;
            if(pos!=w.Pos)Clicked?.Invoke(pos,point);
        }
        else
        {
            dragPreview=w with {Lat=pos.Lat,Lon=pos.Lon};
            Cursor=Cursors.SizeAll;
            CursorInfo?.Invoke(Ui.F($"航点 {Active.PointLabel(moving)}   ·   {pos}    松开确认，Esc 取消"));
        }
        Overlay();
    }
    double startYaw, startPitch;
    bool rotate, moved;
    void Down(object sender, MouseButtonEventArgs e)
    {
        FinishWheel();
        ground.FlushPending();
        if (Camera is not { } cam) return;
        panSeed = null; anchor = e.GetPosition(this); origin = Presented; moving = -1; moved = false;
        startYaw = Yaw; startPitch = Pitch;
        rotate = IsOrbit(e.ChangedButton);
        movingGroup = null; movingDraft = null;
        if (rotate) Cursor = Cursors.SizeAll;
        pressedWeapon=e.ChangedButton==MouseButton.Left ? WeaponAt(anchor) : null;
        if(PickingRange && e.ChangedButton==MouseButton.Left)PrimeRangePick(anchor,cam);
        if (pressedWeapon==null && e.ChangedButton == MouseButton.Left && BeginDraftDrag(anchor)) Cursor = Cursors.SizeAll;
        if(e.ChangedButton==MouseButton.Left)StartWaypointDrag(anchor);
        CaptureMouse(); e.Handled = true;
    }
    void Move(object sender, MouseEventArgs e)
    {
        if (Camera is not { } cam) return;
        var p = e.GetPosition(this);
        if (origin == null)
        {
            if (watching) return;
            if (Section.Track(p)) { Overlay(); return; }
            var g = cam.Unproject(p);
            if (Measuring) { rubber = p; rubberGround = g; Overlay(); }
            string extra = "";
            if (Presented.Width < 6000 && (Scene!.Houses.Count > 0 || Scene.City != null))
            {
                var h = Scene.Houses.FirstOrDefault(h => h.Contains(g));
                if (h.Height > 0) extra = Ui.F($"  ·  {h.Native?.Name ?? Ui.T("楼体")} 约 {h.Width:0}×{h.Depth:0}×{h.Height:0} m");
                else if(Scene.City?.RoofAt(Scene.Bounds.X(g),Scene.Bounds.Y(g)) is { } r)
                    extra = Ui.F($"  ·  {Atlas?.Places.City?.BuildingName(r.Tag) ?? Ui.T("楼体")} 约 {2*r.V.Length():0}×{2*r.U.Length():0}×{r.Height:0} m");
            }
            var measurement = cam.Surface.Sample(g.Lat, g.Lon, Nav.MercY(g.Lat), out var spacing);
            var source = spacing > 0 ? $"DCS {spacing:0.##} m" : spacing == 0 ? Ui.T("无高程") : Ui.T("概览");
            string hydro = cam.Surface.ClassAt(g) switch { 1 => Ui.T("海面"), 2 => Ui.T("湖泊"), 4 => Ui.T("河流"), _ => Ui.T("海拔") };
            string level=!Live && Offline?.Print.Feet==true ? $"{measurement/.3048:0.0} ft":$"{measurement:0.0} m";
            CursorPosition?.Invoke(g,$"{hydro} {level}",source+extra);
            return;
        }
        var delta = p - anchor;
        if (!moved && delta.Length < 4) return;
        if (!moved && moving < 0) {survey?.Cancel();rangeFrames.CancelPrime();}
        moved = true;
        if (DragDraft(p)) return;
        if (moving >= 0) { PreviewWaypointDrag(p,false); return; }
        DragFrom(origin, delta, startYaw, startPitch, rotate);
    }
    void Up(object sender, MouseButtonEventArgs e)
    {
        ground.FlushPending();
        if (origin == null || Camera is not { } cam) return;
        origin = null; ReleaseMouseCapture(); Cursor = Cursors.Arrow;
        var p = e.GetPosition(this);
        if (EndDraftDrag(p)) return;
        if (moved)
        {
            if (moving >= 0) PreviewWaypointDrag(p,true);
            else Schedule();
        }
        else if (e.ChangedButton == MouseButton.Left)
        {
            if(moving>=0){moving=-1;return;}
            if(!Live && Tool=="选择支援"){PickSupport(p);return;}
            if (Tool == "剖面")
            {
                if (!Section.Track(p)) Section.Add(cam.Unproject(p),cam.Surface);
                Overlay(); return;
            }
            if (Measuring) { MeasurePick(p, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); return; }
            if(Live && Tool is "激光地点" or "消息地点" or "特效地点"){Clicked?.Invoke(cam.Unproject(p),-1);return;}
            if(Live && Tool is "激光目标" or "消息单位" or "收件组群"){HitUnit(p);return;}
            if(PickingRange){TryPickRange(p,cam);return;}
            var pin=DraftHit(p);
            if(pin>=0 && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)){EditPin?.Invoke(pin);return;}
            if (SelectWeapon(p,pressedWeapon))return;
            if (HitUnit(p)) return;
            if (moving < 0 && Tool == "选择") PickFeature(p,cam);
            if (moving < 0 && Tool != "选择") Clicked?.Invoke(cam.Unproject(p), -1);
        }
        moving = -1;
    }
}
