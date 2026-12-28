namespace Director;
public sealed partial class MapPane
{
    // A still is specific to a camera. The shaded ground it came from is
    // independent of that camera and can be projected again after a drag.
    // A gesture cancels this pass without blocking pointer input.
    static readonly SemaphoreSlim finishGate = new(1, 1);
    Terrain? finishBase, finish;
    bool UseMeshMaterial=>Depth && Mode=="relief" && Atlas?.Ground is {} ground && (ground.Preloaded || Live);
    CameraView? finishCamera;
    internal bool HasSharpFrame => finish?.Screen != null && ReferenceEquals(Camera, finishCamera);
    internal Task FinishPending { get; private set; } = Task.CompletedTask;
    internal int ColourSamples { get; private set; }
    internal int DetailBakes { get; private set; }
    internal int DetailReprojections { get; private set; }
    internal int DetailMotionFrames { get; private set; }
    internal void DescribeFinish()
    {
        if (finish is not { } enriched) return;
        int n = ColourSamples;
        var spacing = enriched.Data.Local?.Spacing;
        string type = enriched.Data.Local is { Regional: true } ? Ui.T("区域概览") : Ui.T("精细地表");
        FinishChanged?.Invoke(Ui.F($"{type}  ·  {n} × {n}  ·  栅格 {spacing:0.#} m"));
    }
    internal string? FinishError { get; private set; }
    void ClearFinish()
    {
        if (finishCamera != null) finishCamera.Fine = null;
        finishBase = finish = null;
        finishCamera = null;
        FinishPending = Task.CompletedTask;
        ColourSamples = 0;
        FinishError = null; FinishChanged?.Invoke("");
    }
    int MaterialSide(Terrain t,long budget)
    {
        if(Depth && Graphics.Quality==TerrainQuality.High && budget >= 12L << 30)return 4095;
        return budget >= 10L << 30 && ActualWidth >= 1200
            ? !Depth && ActualWidth < 2250 || t.Bounds.Width < 4800 ? 3073 : 4095
            : 2561;
    }
    Terrain.Still StillView(Terrain t,CameraView camera,View view)
    {
        double multiplier = Math.Min(2, Math.Max(1.5, VisualTreeHelper.GetDpi(this).DpiScaleX));
        multiplier = Math.Min(multiplier, Math.Sqrt(13500000 / Math.Max(1, ActualWidth * ActualHeight)));
        return new(t,camera,view,Vertical,(int)Math.Ceiling(ActualWidth*multiplier),(int)Math.Ceiling(ActualHeight*multiplier),Depth);
    }
    void QueueFinish(Terrain t, CancellationToken token)
    {
        if (ReferenceEquals(finishBase, t) && finish != null && ReferenceEquals(Camera, finishCamera)) return;
        ClearFinish();
        if (!Refine || Atlas is not { } atlas || Depth && (t.Model == null || t.Prepared) ||
           t.Data.Local == null || t.Bounds.Width > 360000 || t.Bounds.Width < 1500) return;
        long budget = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (budget < 4L << 30) return;
        bool deep = Depth;
        bool material = Mode == "relief";
        if (!material && (!deep || !SurfaceFrame.CanResolve(t))) return;
        int n = material ? MaterialSide(t,budget) : t.Texture.PixelWidth;
        var key = Key;
        var houses = Buildings;
        bool meshMaterial=UseMeshMaterial;
        if (Camera is not { } camera) return;
        finishCamera = camera;
        var request = StillView(t,camera,Presented);
        finishBase = t;
        var pose = new FramePose(Presented, request.Width, request.Height, Yaw, Pitch, Vertical, camera.Z);
        var hit = LookupDetail(key, t, pose, n, deep);
        if (hit != null)
        {
            Apply(hit);
            FinishPending=ground.WhenPlaced;
            return;
        }
        var grid = material && deep && SurfaceFrame.CanResolve(t) ? FindGrid(key, request, n) : null;
        // A new 4K material plus its elevation samples fills the detail
        // budget by itself. Drop the old CPU and WPF references before the
        // replacement allocates its working arrays, not after publication.
        if(n>=3073 && grid==null && recentDetail.Count>0)
        {
            recentDetail.RemoveAll(d=>!ReferenceEquals(d.Source,t));
            RetainGeometry();
        }
        if(grid==null)FinishChanged?.Invoke(Ui.T("正在细化地表与光照…"));
        FinishPending = Enrich();
        void Apply(Terrain enriched)
        {
            using var timing=RenderTrace.Measure("detail.apply");
            finish = enriched; ColourSamples = n;
            if(enriched.Grid?.Navigation is {} nav && !ground.Staging(nav))ground.Pin(nav);
            DescribeFinish();
            DrawPosted();
            Section.Rebuild(camera.Surface);
        }
        async Task Enrich()
        {
            try
            {
                if (grid == null)
                {
                    // Count the wheel interpolation and the foreground build
                    // toward the quiet period; avoid a second fixed wait.
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
                    if(token.IsCancellationRequested)return;
                    int elapsed = (int)Math.Min(68,System.Diagnostics.Stopwatch.GetElapsedTime(requestedAt).TotalMilliseconds);
                    if(!await SceneWorkers.Completed(Task.Delay(Math.Max(24,68-elapsed),token)))return;
                }
                if(!await SceneWorkers.Enter(finishGate,token))return;
                Terrain? enriched;
                try
                {
                    if(token.IsCancellationRequested)return;
                    enriched = await Task.Run(async () =>
                    {
                        if (grid?.Elevation.Local is { } field &&
                            SurfaceFrame.Resolve(request, grid.Bounds, grid.VisualHeights??field.Heights, grid.Pixels, grid.Side, token, true, available:grid.Coverage) is { } projected)
                            return t with { Screen = projected, Grid = grid, Data = grid.Elevation };
                        if(token.IsCancellationRequested)return null;
                        return material ? await t.RefineMaterial(atlas, houses, n, token, request,meshMaterial).ConfigureAwait(false)
                                        : SurfaceFrame.Reproject(request, token);
                    });
                }
                finally { finishGate.Release(); }
                if (enriched==null || token.IsCancellationRequested)return;
                if (Atlas != atlas || key != Key || !ReferenceEquals(t, Scene) || Depth != deep || !ReferenceEquals(t, finishBase) || !ReferenceEquals(Camera, camera)) return;
                if (ReferenceEquals(enriched, t)) { FinishChanged?.Invoke(Ui.T("保留常规地表")); return; }
                if(grid!=null && ReferenceEquals(enriched.Grid,grid))DetailReprojections++;
                else if(material)DetailBakes++;
                RememberDetail(key, pose, t, enriched, n, deep, budget);
                Apply(enriched);
                await ground.WhenPlaced;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) { FinishError = ex.Message; FinishChanged?.Invoke(Ui.T("已保留常规地表   ·   ") + ex.Message); } System.Diagnostics.Trace.WriteLine(ex); }
        }
    }
}
