using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

public partial record Terrain
{
    // The full height field and the final texture survive across zoom levels.
    // Only refine triangles when a light navigation mesh becomes stationary.
    internal Terrain? Detailed(CancellationToken token)
    {
        if(token.IsCancellationRequested)return null;
        if (!Prepared || Data.Local == null || Model is not Model3DGroup old) return this;
        int side = Data.Local.W;
        if(ReliefMesh.Create(VisualHeights??Data.Local.Heights, side, Bounds.Width, token, side, fine:Profile.Quality==TerrainQuality.High) is not {} result)return null;
        var (mesh,tol)=result;
        var original = (GeometryModel3D)old.Children[0];
        var detailed=ReplaceGround(old,new GeometryModel3D(mesh,original.Material));
        return this with
        {
            Model = detailed,
            MovingModel = old,
            Prepared = false,
            Simplification = tol,
            Vertices = mesh.Positions.Count,
            Spots = SpotHeights.Select(Bounds, side, Data.Local.Heights)
        };
    }
}

public sealed partial class MapPane
{
    ProfileKey Key => new(Atlas!, Mode, Buildings, Refine, Atlas!.Revision,Light,Graphics.For(Depth));
    readonly TerrainResidency cache=new();
    IReadOnlyList<(ProfileKey key,Terrain sheet)> resident=>cache.Sheets;
    internal Geo[] focusZones = [];
    internal Action<string>? PreloadStatus;
    internal int ResidentCount => resident.Count;
    internal int PrefetchedSheets {get;private set;}
    internal long ResidentBytes => cache.Bytes;
    internal Task PreviewPending = Task.CompletedTask;
    CancellationTokenSource? preloader;
    readonly SemaphoreSlim warmGate = new(1,1);
    readonly TerrainBuildQueue builds;
    // A medium-distance mission sheet bridges the large gap between the
    // theatre and street/topographic levels. It stays resident while nearby.
    Terrain? district;
    ProfileKey? districtKey;
    CancellationTokenSource? districtJob;
    View? districtTarget;
    Task districtReady = Task.CompletedTask;
    readonly SemaphoreSlim districtGate = new(1, 1);
    // The wider street context has the same grid and overview volumes
    // across grades. It can show the new viewing angle immediately while
    // the exact 3D foreground is still being generated from a flat plan.
    bool SharesStreetContext(ProfileKey key) =>
        key.Houses && key.Source.Places.Direct && Area.Width<24500 &&
        district is {Texture.PixelWidth:1025} && district.Bounds.Width<=CityScene.Extent &&
        districtKey is { } old && old with { Ultra=key.Ultra,
            Graphics=old.Graphics with { Quality=key.Graphics.Quality } }==key;

    Task PrepareDistrict()
    {
        if (Atlas?.Ground == null || Mode == "sat" || Area.Width > 92000) return Task.CompletedTask;
        var key = Key;
        // The regional backing chart must also carry buildings. Otherwise
        // slow CPUs can expose bare streets for several frames on a long
        // drag, especially when no neighbouring sheet is available yet.
        bool streets=key.Houses && key.Source.Places.Direct && Area.Width<24500;
        var width=streets ? Clamp(Ceiling(Area.Width*6.3),17500,CityScene.Extent) :
            Area.Width<=30000 ? 86000 : Ceiling(Area.Width*2.2);
        int side=1025;
        var target = new View(Area.Center, width);
        bool Fits(View b) => b.Width >= width * .81 && b.Width <= width * 1.55 &&
            Max(Abs(b.X(Area.Center)), Abs(b.Y(Area.Center))) < b.Width * .18;
        if (district != null && Fits(district.Bounds) && (districtKey==key || SharesStreetContext(key)))
        {
            districtKey=key;
            return Task.CompletedTask;
        }
        if (districtJob is { IsCancellationRequested: false } && districtKey == key && districtTarget != null && Fits(districtTarget)) return districtReady;
        districtJob?.Cancel();
        var owner = districtJob = new CancellationTokenSource();
        district = null; districtKey = key; districtTarget = target;
        return districtReady = Fill();
        async Task Fill()
        {
            var ct = owner.Token;
            try
            {
                // The wide fallback is unrelated to the current foreground
                // frame. Give the visible surface and its nearest scales a head start.
                if(!await SceneWorkers.Completed(Task.Delay(SceneWorkers.Logical<=6 ? 350 : streets ? 174 : 330, ct)))return;
                if(!await SceneWorkers.Enter(districtGate,ct))return;
                Terrain? tile;
                try
                {
                    if(ct.IsCancellationRequested)return;
                    tile = await Task.Run(() => Terrain.TryBuild(key.Source,target,true,key.Style,streets,side,ct,true,light:key.Light,profile:key.Graphics,context:true));
                }
                finally { districtGate.Release(); }
                if (tile==null || ct.IsCancellationRequested || Atlas == null || key != Key) return;
                district = tile;
                if (Depth) ground.Stage(tile.BuildingsModel);
                RetainGeometry(true);
                if (interactive && navigation && !ground.Staging(tile)) RefreshCoverage();
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
            finally { if (districtJob == owner) districtJob = null; owner.Dispose(); }
        }
    }
    sealed record ProjectionPeer(ProfileKey Key,View Bounds,bool Depth,CancellationTokenSource Owner,Task<Terrain?> Pending);
    ProjectionPeer? peer;
    internal bool PreparingProjection=>peer!=null;
    internal int JoinedProjections {get;private set;}
    void CancelUnusedPeer()
    {
        if(peer is not { } item)return;
        if(Atlas==null || Depth!=item.Depth || Key!=item.Key || Area with { Width=FrameWidth() }!=item.Bounds)
            item.Owner.Cancel();
    }
    // Prefer a compatible peer already being baked. A speculative acquisition
    // may outlive the gesture, so validate the profile before caching a hit.
    async ValueTask<Terrain?> ResolveSheet(ProfileKey key,View view,bool depth,bool fromInput,
        bool localOnly,CancellationToken token)
    {
        var ready=ReadySheet(key,view,!fromInput || localOnly);
        if(ready!=null || localOnly)return ready;
        bool Current()=>!token.IsCancellationRequested && Atlas==key.Source && key==Key && depth==Depth;
        if(peer is {} item && !item.Owner.IsCancellationRequested && item.Key==key &&
           item.Bounds==view && item.Depth==depth)
        {
            try
            {
                var pending=item.Pending.WaitAsync(token);
                if(await SceneWorkers.Completed(pending) && await pending is {} built &&
                   Current() && !item.Owner.IsCancellationRequested && built.Revision==key.Revision)
                {
                    Remember(key,built);
                    JoinedProjections++;
                    return built;
                }
            }
            catch(Exception error) when(error is not OperationCanceledException)
            {
                System.Diagnostics.Trace.WriteLine(error);
            }
        }
        if(!fromInput || Scene==null || !Current())return null;
        await AcquireNearby(key,view,token);
        return Current()?ReadySheet(key,view,false):null;
    }

    Terrain? backdrop;
    ProfileKey? loading;
    Dictionary<View,Task> acquiring = [];
    bool navigation;
    int Resolution => Refine ? (Depth ? 2049 : 1537) : 1025;
    Terrain? World => Atlas?.CurrentChart;
    void ResetResident()
    {
        recentDetail.Clear(); zoom.Reset();
        baseProjection = null;
        preloader?.Cancel(); districtJob?.Cancel(); district = null; districtKey = null; cache.Clear(); backdrop = null; loading = null; acquiring = [];
        panSeed = null; predicted = null;
        ground.Clear(); behind.Clear(); focusZones = []; PreloadStatus?.Invoke(""); PreviewPending = Task.CompletedTask;
    }
    void RetainGeometry(bool background = false)
    {
        if (Atlas == null) { ground.Retain([]); return; }
        var key = Key;
        if (!Depth)
        {
            // Keep the already uploaded neighbourhood alive when changing
            // projection, without uploading speculative 3D meshes in 2D.
            var last = resident.Where(x => x.key.Source==key.Source && x.key.Revision==key.Revision &&
                x.key.Style==key.Style && x.key.Houses==key.Houses && x.key.Graphics==Graphics.For(true) &&
                x.key.Light==key.Light && x.sheet.Model!=null && ground.Uploaded(x.sheet))
                .OrderByDescending(x=>cache.Recent(x.sheet.Bounds))
                .Take(8).Select(x=>x.sheet);
            ground.Retain(last,prime:false);
            return;
        }
        // Preserve the last two user-visible meshes across prefetch insertions.
        // A reversal can return to the previous scale in one wheel event.
        double width=Max(1,FrameWidth());
        var nearby = resident.Where(x => x.key == key && x.sheet.Model != null)
            .Select(x => x.sheet).OrderByDescending(t => cache.Recent(t.Bounds))
            .ThenBy(t=>Abs(Log(t.Bounds.Width/width))+.6*Max(Abs(t.Bounds.X(Area.Center)),Abs(t.Bounds.Y(Area.Center)))/width)
            .Take(2);
        bool prime = background && !navigation && System.Diagnostics.Stopwatch.GetElapsedTime(requestedAt).TotalMilliseconds >= 128;
        var detailed=recentDetail.Where(d=>d.Key==key && d.Depth)
            .Select(d=>d.Grid?.Navigation??(UseMeshMaterial?d.Model:null))
            .OfType<Terrain>().DistinctBy(t=>t.MovingModel??t.Model);
        ground.Retain((districtKey == key && district != null ? nearby.Append(district) : nearby).Concat(detailed),
            navigation || baseProjection != null ? null : Scene, prime,
            resident.Where(x => x.key == key).Select(x => x.sheet));
    }
    void Remember(ProfileKey key,Terrain sheet,bool prediction=false)
    {
        var peerArea=Area with {Width=FrameWidth(Area.Width,!Depth)};
        cache.Remember(key,sheet,prediction,new(Scene,backdrop,Depth,FrameWidth(),peerArea,Graphics.For(!Depth)));
    }
    bool CanSupply(ProfileKey key, View bounds, int samples, View request)
    {
        if (key.Houses && bounds.Width > CityScene.Extent && request.Width <= CityScene.Extent) return false;
        if ((bounds.Width < 210000) != (request.Width < 210000)) return false;
        if (bounds.Width < request.Width * .61 ||
            bounds.Width * (Resolution - 1) > 1.30 * request.Width * (samples - 1)) return false;
        return ContainsFrame(bounds, Area, Pitch);
    }
    bool acquiringDepth;
    int acquiringSide;
    // Join only the single tile needed by this camera. Never wait for the
    // rest of a prefetch queue, and never block the UI while it is produced.
    async Task AcquireNearby(ProfileKey key, View request, CancellationToken token)
    {
        if (loading != key || preloader is not { IsCancellationRequested:false }) return;
        var job = Depth && !acquiringDepth ? null :
            acquiring.FirstOrDefault(item => CanSupply(key,item.Key,acquiringSide,request)).Value;
        if (job == null)
        {
            // The foreground view takes precedence over now-unrelated work.
            preloader.Cancel();
            return;
        }
        try { await SceneWorkers.Completed(job.WaitAsync(token)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { System.Diagnostics.Trace.WriteLine(ex); }
    }
    Terrain? ReadySheet(ProfileKey key, View request, bool precise)
    {
        if(!precise && UseMeshMaterial && Scene is {Prepared:false,FirstPass:false} current &&
            NavigationDetail(current)!=null && CanSupply(key,current.Bounds,current.Texture.PixelWidth,request))
            return current;
        Terrain? best = null;
        double score = double.PositiveInfinity;
        foreach (var (k, t) in resident)
        {
            if (k != key || Depth && t.Model == null) continue;
            if (t.Bounds == request && t.Texture.PixelWidth>=Resolution) return t;
            // 2D can draw the 2049² plan of a 3D tile. Compare metres per
            // texel rather than rejecting a larger but denser patch. Never
            // borrow a distant settlement texture in place of city models.
            if (precise || t.Data.Local == null || !CanSupply(key,t.Bounds,t.Texture.PixelWidth,request)) continue;
            double ratio = t.Bounds.Width * (Resolution - 1) / (request.Width * (t.Texture.PixelWidth - 1));
            if (t.Data.Local.Regional && request.Width < 85000 && t.Bounds.Width > request.Width) continue;
            double value = ratio + (Depth && t.Prepared ? .19 : 0);
            // A minor texel difference is less useful than a fully resident,
            // already uploaded mesh. Preserve the same density guard above.
            if(Depth && ground.Uploaded(t))value-=.085;
            if(Depth && NavigationDetail(t)!=null)value-=ReferenceEquals(Scene,t)?.48:.39;
            // A matching sharp view can be displayed immediately on a
            // reversal even when a new, slightly denser base tile arrived.
            if (Refine && (!Depth || !t.Prepared) && recentDetail.Any(d => d.Key == key && d.Depth == Depth &&
                d.Bounds == t.Bounds && d.Pose.View == Area && (!Depth || d.Pose.Yaw == Yaw &&
                    d.Pose.Pitch == Pitch && d.Pose.Exaggeration == Vertical))) value -= 1;
            if (value < score) { best = t; score = value; }
        }
        return best;
    }
    static bool Nearby(View existing, View target)
    {
        return existing.Width / target.Width is > .85 and < 1.20 &&
            Abs(existing.X(target.Center)) < target.Width * .11 && Abs(existing.Y(target.Center)) < target.Width * .11;
    }
    // Districts carry only a navigation mesh and coarse urban volumes. They can
    // fill the background but cannot satisfy a nearby full-detail request.
    bool Cached(ProfileKey key, View v,bool precise=false) => resident.Any(x => x.key == key &&
        (!Depth || x.sheet.Model != null) && (precise ?
            (!Depth || !x.sheet.Prepared) && Abs(x.sheet.Bounds.Width/v.Width-1)<.024 &&
            Max(Abs(v.X(x.sheet.Bounds.Center)),Abs(v.Y(x.sheet.Bounds.Center)))<v.Width*.026 :
            Nearby(x.sheet.Bounds, v)));

    // Anchor the pyramid at the mission instead of at the latest mouse event.
    // Adjacent sheets overlap. A drag across the same boundary in reverse
    // can immediately reuse the old side of the boundary.
    View Aligned(View desired)
    {
        var seed = cache.Origin ?? desired;
        var level = Round(Log2(desired.Width / seed.Width) * 1.5) / 1.5;
        double width = Ceiling(seed.Width * Pow(2, level));
        double step = width / 4;
        return new(seed.Offset(Round(seed.X(desired.Center) / step) * step, Round(seed.Y(desired.Center) / step) * step), width);
    }
    void PrepareSurround(bool initial)
    {
        if (Atlas == null || Scene == null || !IsLoaded || Atlas.Ground == null || Mode == "sat") return;
        var key = Key;
        var here = Area with { Width = FrameWidth() };
        if (initial || cache.Origin == null) cache.Origin = here;
        // Once the user stops panning, the next closer scale should be centred
        // on the new area. The old pyramid can still supply the wider views.
        if (!initial && cache.Origin is { } seed && here.Width / seed.Width is > .58 and < 1.65
            && Max(Abs(seed.X(here.Center)),Abs(seed.Y(here.Center))) > here.Width * .075)
        {
            double close = FrameWidth(Area.Width * WheelNavigation.Ratio * WheelNavigation.Ratio);
            double span = Ceiling(close * (Depth || !Refine ? 1.27 : 1.40));
            if (key.Houses && close <= CityScene.Extent) span = Min(span,CityScene.Extent);
            var next = new View(here.Center,span);
            if (span is >= 540 and <= 180000 && !Cached(key, next)
                && !(loading == key && acquiring.Keys.Any(job => job.Width / next.Width is > .83 and < 1.22 &&
                     Max(Abs(job.X(next.Center)),Abs(job.Y(next.Center))) < next.Width*.19)))
            {
                StartPreload(key,[next],4,true);
                return;
            }
        }
        // Prepare the closest scales first and one wider map for long routes.
        var requests = new List<View>();
        var levels = initial && Depth && Area.Width>=30000 ? new[] { -2,1,-5 } : new[] { -2,1 };
        foreach (var notches in levels)
        {
            double multiplier = Pow(WheelNavigation.Ratio, notches);
            double side = FrameWidth(Area.Width * multiplier);
            // Reserve a collar around the next inward step.
            if (initial && notches == 1)
            {
                double closer = FrameWidth(Area.Width * WheelNavigation.Ratio * WheelNavigation.Ratio);
                if (!Depth) side = Min(side, Ceiling(closer * 1.25));
                if (key.Houses && closer <= CityScene.Extent)
                    side = Min(side,CityScene.Extent);
            }
            if (side < 540 || side > 650000 || multiplier > 4 && side > 170000) continue;
            var v = new View(here.Center, side);
            if (!initial)
            {
                if (multiplier < .5 || multiplier > 2) continue;
                v = Aligned(v);
            }
            if (!Cached(key, v,initial && Abs(notches)<=2) && !requests.Contains(v)) requests.Add(v);
        }
        if (initial && focusZones.Length > 0 && Area.Width > 9500 && Atlas.Ground?.Preloaded!=true)
        {
            // Focused flight departure and arrival (or the initial live view).
            // Avoid loading every unrelated group in a large mission.
            foreach (var p in new[] { focusZones[0], focusZones[^1] })
            {
                if (!p.Valid) continue;
                var close = new View(p, 8400);
                if (!Cached(key, close) && !requests.Any(r => Nearby(r, close))) requests.Add(close);
            }
        }
        if (requests.Count == 0 && !initial) return;
        if (!initial && cache.Origin is { } origin && here.Width / origin.Width is > .38 and < 2.8 &&
            Abs(origin.X(here.Center)) + Abs(origin.Y(here.Center)) < origin.Width * .95) return;
        if (!initial && loading == key && preloader is { IsCancellationRequested: false }) return;
        StartPreload(key, requests, initial ? 4 : 150,anchor:initial);
    }

    View? panSeed, predicted;
    Vector lastDelta;
    long lastDrag;
    double dragInterval;
    // Look ahead along the actual drag, in world metres. Do not move the
    // camera or discard the current tile while acquiring a neighbour.
    void PrimePan(View start, Vector delta, double yaw, double pitch)
    {
        if (Atlas?.Ground == null || Scene == null || Mode == "sat" || Area.Width > 180000) return;
        if (panSeed != start) { panSeed = start; lastDelta = default; lastDrag = 0; dragInterval = 16; }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (lastDrag != 0)
            dragInterval = dragInterval * .65 + .35 * Clamp(System.Diagnostics.Stopwatch.GetElapsedTime(lastDrag,now).TotalMilliseconds,3,80);
        lastDrag = now;
        bool first = lastDelta == default;
        var step = delta-lastDelta;
        lastDelta = delta;
        // A single jump is not a velocity sample. Its destination takes
        // priority over a speculative sheet several hundred pixels beyond it.
        if(first)
        {
            // A large initial pointer delta has a known destination, even
            // though a velocity estimate is not yet available. Prime the
            // next inward level from that centre during the gesture.
            if(delta.Length>ActualWidth*.14 && ContainsFrame(Scene,Area,Pitch) &&
                preloader is not {IsCancellationRequested:false})
                PrepareSurround(false);
            return;
        }
        if (step.LengthSquared < 1 || delta.Length < ActualWidth*.028) return;
        double rad = Depth ? yaw*Nav.Rad : 0;
        bool dense=Scene.CityCount>5000 || Depth && Graphics.Quality==TerrainQuality.High;
        double lead = Clamp(step.Length * (dense ? 335 : Depth ? 255 : 180) / dragInterval, ActualWidth*.10, ActualWidth*(dense?.46:.38));
        double units = lead/step.Length*Area.Width/Max(1,ActualWidth);
        var x = -step.X*units;
        var y = step.Y*units/(Depth ? Sin(pitch*Nav.Rad) : 1);
        var at = Area.Offset(x*Cos(rad)+y*Sin(rad),y*Cos(rad)-x*Sin(rad));
        double side = FrameWidth();
        var next = new View(at,Area.Width);
        if (PixelRatio(Scene) <= 1.30 && ContainsFrame(Scene,next,pitch)) return;
        var key = Key;
        // Only one predictive job at a time. Large jumps can still interrupt
        // it through RequestEdge when the overview becomes the only cover.
        if (preloader is { IsCancellationRequested: false } && loading == key && predicted != null) return;
        var span = Ceiling(side * (Depth || !Refine ? 1.26 : 1.56));
        if (side <= CityScene.Extent && Buildings) span = Min(span,CityScene.Extent);
        var target = new View(at,span);
        foreach (var (k,t) in resident)
        {
            if (k!=key || PixelRatio(t)>1.30 || Depth && t.Model == null) continue;
            if (ContainsFrame(t,next,pitch) || Nearby(t.Bounds,target)) return;
        }
        StartPreload(key,[target],3,true);
    }

    void RequestEdge(ProfileKey key)
    {
        if (key.Source.Ground == null || Mode == "sat" || Area.Width > 650000) return;
        if (loading == key && predicted != null && preloader is { IsCancellationRequested:false }
            && predicted.Width / FrameWidth() is > .85 and < 1.65
            && Max(Abs(predicted.X(Area.Center)),Abs(predicted.Y(Area.Center))) < predicted.Width * .38) return;
        double span = Max(FrameWidth() * 1.27, Area.Width * 1.96);
        var target = Aligned(Area with { Width = span });
        if (Cached(key, target)) return;
        if (loading == key && preloader is { IsCancellationRequested: false } && acquiring.Keys.Any(job =>
            Nearby(job, target) || Abs(job.X(Area.Center)) + Abs(job.Y(Area.Center)) < job.Width * .18 &&
                job.Width / span is > .6 and < 2.2)) return;
        // A debounce here affects background work only, never the camera.
        StartPreload(key, [target], 18);
    }
    void StartPreload(ProfileKey key, List<View> targets, int delay, bool pan = false,bool anchor=false)
    {
        preloader?.Cancel();
        var owner = preloader = new CancellationTokenSource();
        loading = key;
        var jobs = acquiring = new Dictionary<View,Task>();
        predicted = pan ? targets[0] : null;
        var three = acquiringDepth = Depth;
        // Predict with compact meshes, keeping the original texture density
        // for wide zoom-outs and the final view.
        var side=acquiringSide=!key.Ultra || anchor && Area.Width<30000 ? 1025 : 2049;
        var referenceWidth = FrameWidth();
        PreviewPending = Task.WhenAll(Preload(), districtReady);
        async Task Preload()
        {
            var ct = owner.Token;
            try
            {
                bool report = targets.Count > 1;
                int done = 0;
                async Task Load(View tile, int slot)
                {
                    if (done == 0 && !await SceneWorkers.Completed(Task.Delay(delay, ct)))return;
                    if (report && !interactive) PreloadStatus?.Invoke(Ui.F($"后台预渲染　{slot + 1} / {targets.Count}　·　可直接操作"));
                    if(!await SceneWorkers.Enter(warmGate,ct))return;
                    Terrain? sheet;
                    try
                    {
                        if(ct.IsCancellationRequested)return;
                        bool nearby = !anchor && (!report || slot < (three ? 4 : 2) && tile.Width / referenceWidth is > .49 and < 1.85);
                        sheet = await SceneWorkers.Preload(!anchor,() => Terrain.TryBuild(key.Source, tile, three, key.Style, key.Houses,
                            side, ct, !pan && !nearby, light:key.Light,profile:key.Graphics));
                    }
                    finally { warmGate.Release(); }
                    if (sheet==null || ct.IsCancellationRequested || Atlas == null || Key != key || sheet.Revision != key.Revision) return;
                    Remember(key,sheet,prediction:true);
                    PrefetchedSheets++;
                    if (Depth) ground.Stage(sheet.BuildingsModel);
                    RetainGeometry(true);
                    // The wheel already has a covering foreground and will
                    // publish the exact projection. Do not upload another
                    // moving model in the middle of that handover.
                    if (interactive && navigation && !ground.Staging(sheet) && Scene != null && !(Depth && zoom.HasInput &&
                        !Scene.FirstPass && (Scene.CityCount>0 || sheet.CityCount==0) && CoversFrame(Scene)))
                    {
                        RefreshCoverage();
                    }
                }
                // One neighbour at a time. Never allocate two spare meshes
                // alongside the full-resolution foreground and its material.
                foreach(var tile in targets)
                {
                    if(ct.IsCancellationRequested || Atlas==null || Key!=key)return;
                    if(Cached(key,tile,anchor && tile.Width/referenceWidth is >.49 and <1.85))continue;
                    var next=Load(tile,done);
                    done++;
                    jobs[tile]=next;
                    await next;
                    jobs.Clear();
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            finally
            {
                if (preloader == owner) { preloader = null; loading = null; jobs.Clear(); predicted = null; PreloadStatus?.Invoke(""); }
                owner.Dispose();
            }
        }
    }
    // Build a second projection only on pointer or keyboard intent.
    internal void PrimeSwitch(bool targetDepth)
    {
        if(Depth==targetDepth || !CanPreparePeer() || navigation || Scene==null ||
            work is not {IsCancellationRequested:false})return;
        _=Prime(Key,Area,Depth,work.Token);
        async Task Prime(ProfileKey key,View pose,bool depth,CancellationToken token)
        {
            try {await PrepareProjectionPeer(key,pose,depth,token);}
            catch(OperationCanceledException) { }
            catch(Exception ex) {System.Diagnostics.Trace.WriteLine(ex);}
        }
    }
    bool CanPreparePeer()
    {
        if(Atlas?.Ground==null || !IsLoaded || Mode=="sat" || Area.Width>300000 || Pitch<28 ||
            SceneWorkers.Logical<8 || SceneWorkers.Memory<10L<<30)return false;
        var info=GC.GetGCMemoryInfo();
        return info.HighMemoryLoadThresholdBytes<=0 ||
            info.MemoryLoadBytes<info.HighMemoryLoadThresholdBytes*.94;
    }

    // One requested job for the other projection at exactly this centre.
    // Do not fetch online imagery or create a second pyramid. Every change
    // of input or profile is checked before accepting the result.
    async Task PrepareProjectionPeer(ProfileKey source,View view,bool depth,CancellationToken token)
    {
        if(!CanPreparePeer())return;
        var other=source with { Graphics=Graphics.For(!depth),Ultra=depth?Ultra:Graphics.Quality!=TerrainQuality.Low };
        var bounds=view with { Width=FrameWidth(view.Width,!depth) };
        int side=other.Ultra ? depth ? 1537 : 2049 : 1025;
        bool ReadyOrBusy()=>peer is {Owner.IsCancellationRequested:false} ||
            resident.Any(r=>r.key==other && r.sheet.Bounds==bounds && (depth || r.sheet.Model!=null));
        if(ReadyOrBusy())return;
        long start=requestedAt;
        bool Current()=>!token.IsCancellationRequested && Atlas==source.Source && Key==source &&
            view==Area && requestedAt==start && Depth==depth && !navigation && Graphics.For(!depth)==other.Graphics;
        if(!Current() || !CanPreparePeer() || ReadyOrBusy())return;
        // The projection selector takes over a matching in-flight job.
        // Its lifetime must not end with the previous zoom pyramid.
        using var owner=new CancellationTokenSource();
        var build=Task.Run(()=>Terrain.BuildVisible(source.Source,bounds,!depth,source.Style,source.Houses,
            side,owner.Token,lightCache,source.Light,other.Graphics));
        var current=peer=new(other,bounds,!depth,owner,build);
        Terrain? tile;
        try { tile=await build; }
        catch(OperationCanceledException) when(owner.IsCancellationRequested){return;}
        finally { if(peer==current)peer=null; }
        if(tile!=null && !owner.IsCancellationRequested && Current() && tile.Revision==other.Revision)
        {
            Remember(other,tile);
            if(!depth)
            {
                var keep=resident.Where(r=>r.key==other && r.sheet.Model!=null && ground.Uploaded(r.sheet))
                    .Take(5).Select(r=>r.sheet);
                ground.Retain(keep.Prepend(tile),prime:true);
            }
        }
    }

    void RefreshCoverage()
    {
        var previous = Scene;
        var underlay = backdrop;
        SelectResident(false);
        if (!ReferenceEquals(previous, Scene) || !ReferenceEquals(underlay, backdrop)) DrawPosted();
    }

    // An overview can be underneath a partially visible detailed patch.
    // Both surfaces use the exact same camera and altitude reference.
    void SelectResident(bool request, bool wheel = false)
    {
        if (Scene == null || Atlas == null) return;
        var key = Key;
        if(Depth && navigation && !Scene.Prepared && !Scene.FirstPass && !ground.Staging(Scene) &&
            NavigationDetail(Scene)!=null && CanSupply(key,Scene.Bounds,Scene.Texture.PixelWidth,Area with {Width=FrameWidth()}))
        {
            // Do not swap an already textured neighbourhood for a different
            // pyramid level on each pointer tick just because it is smaller.
            backdrop=null;
            return;
        }
        Terrain? cover = null, centre = null;
        double span = FrameWidth();
        double best = double.PositiveInfinity;
        foreach (var (k, t) in resident)
        {
            if (k != key || Depth && t.Model == null) continue;
            // ProjectBase may have already displayed a still of a tile whose
            // 3D batches are in flight. During the handover keep the previous
            // complete city if it covers this camera at a comparable scale.
            if (Depth && navigation && ground.Staging(t) &&
                (!ReferenceEquals(t, Scene) || resident.Any(r => r.key == key && r.sheet.CityCount > 0 &&
                    r.sheet.Bounds.Width <= 1.30 * t.Bounds.Width && ground.CityReady(r.sheet) &&
                    ContainsFrame(r.sheet, Area, Pitch)))) continue;
            var b = t.Bounds;
            // Keep the visible city over the overview for a five-notch zoom
            // out while its regional replacement is still being prepared.
            if (b.Width < Area.Width * .68 && !(Depth && t.CityCount>0 && Area.Width <= CityScene.Extent && b.Width >= Area.Width * .28)) continue;
            if (ContainsFrame(t, Area, Pitch))
            {
                if (cover == null || b.Width < cover.Bounds.Width ||
                    b.Width==cover.Bounds.Width && ReferenceEquals(t,Scene)) cover = t;
            }
            else
            {
                double off = Max(Abs(b.X(Area.Center)), Abs(b.Y(Area.Center))) / b.Width;
                double score = Abs(Log(b.Width / span)) + off * 1.3;
                if (off < (t.CityCount>0?.73:.43) && b.Width <= span * 1.6 && score < best) { centre = t; best = score; }
            }
        }
        if (district is { } region && !(Depth && navigation && ground.Staging(region)) && (districtKey==key || Depth && SharesStreetContext(key)) &&
            ContainsFrame(region, Area, Pitch) && (cover==null || region.Bounds.Width<cover.Bounds.Width))
            cover=region;
        var world = World;
        if (cover == null && world != null)
        {
            cover=world;
            if (!ContainsFrame(world,Area,Pitch) && Atlas.OuterChart is {IsCompletedSuccessfully:true,Result:{} outer} &&
                ContainsFrame(outer,Area,Pitch))
            {
                // Prefer the normal panorama in front when there is room
                // for only two layers at the transition to theatre scale.
                centre=world;
                cover=outer;
            }
        }
        backdrop = null;
        if (centre != null && cover != null && (ReferenceEquals(centre,world) || cover.Bounds.Width > span * 1.50 && centre.Bounds.Width < .8 * cover.Bounds.Width))
        {
            Scene = centre; backdrop = cover;
        }
        else if (cover != null) Scene = cover;
        else if (centre != null) Scene = centre;
        if (!request) return;
        // Rapid inward steps keep full geographic cover. Don't cancel the
        // wider neighbour on each notch, especially while scrolling back.
        // Keep the two near scales alive through the first few notches
        // of a burst. A transient wider edge is already being prepared
        // by the district worker. The final pose can still supersede it.
        if (wheel && zoom.HasInput && zoom.Steps>=2 && loading==key &&
            preloader is { IsCancellationRequested:false } && acquiring.Count>0 && districtKey==key &&
            (districtJob is { IsCancellationRequested:false } || Depth && district!=null && ground.Staging(district)) &&
            (!Depth || Scene.CityCount>0 && districtTarget!=null && ContainsFrame(districtTarget,Area,Pitch))) return;
        if (wheel && (cover != null && cover != world && ContainsFrame(cover,Area,Pitch)
            || loading == key && preloader is { IsCancellationRequested:false }
                && acquiring.Keys.Any(job=>ContainsFrame(job,Area,Pitch)))) return;
        if (cover == null || cover == world || cover.Bounds.Width > span * 2.15 || !ContainsFrame(cover, Area, Pitch))
            RequestEdge(key);
    }
}
