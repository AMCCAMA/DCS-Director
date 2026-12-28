using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Net.Http;
using static System.Math;

namespace Director;
public record View(Geo Center, double Width)
{
    public double X(Geo p) => (p.Lon - Center.Lon) * Nav.XScale(Center.Lat);
    public double Y(Geo p) => (p.Lat - Center.Lat) * Nav.M;
    public Geo Offset(double east, double north) => new(Clamp(Center.Lat + north / Nav.M, -81, 81), Clamp(Center.Lon + east / Nav.XScale(Center.Lat), -179, 179));
    public static View Fit(IEnumerable<Geo> points, double ratio = 1)
    {
        var a = points.ToList(); if (a.Count == 0) return new(new(43.004, 42.724), 21000);
        var c = new Geo((a.Min(p => p.Lat) + a.Max(p => p.Lat)) * .5, (a.Min(p => p.Lon) + a.Max(p => p.Lon)) * .5);
        return new(c, Clamp(1.34 * Max((a.Max(p => p.Lat) - a.Min(p => p.Lat)) * Nav.M * ratio, (a.Max(p => p.Lon) - a.Min(p => p.Lon)) * Nav.XScale(c.Lat)), 3200, 1700000));
    }
}
public sealed class Satellite
{
    static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(6) };
    static readonly SemaphoreSlim slots = new(5);
    // Retain a complete high-resolution frame when relighting it. Reusing
    // the first free Dictionary slot on eviction can pin old tiles forever.
    // At 256² Bgr32 pixels per tile this LRU caps stored imagery at 90 MiB.
    const int MaxTiles = 360;
    readonly record struct Tile(int Level, int X, int Y);
    static readonly LinkedList<Tile> recent = new();
    static readonly Dictionary<Tile, (int[] Pixels, LinkedListNode<Tile> Node)> cache = [];
    static int requests;
    internal static int Requests => Volatile.Read(ref requests);
    static int[]? Cached(Tile key)
    {
        lock (cache)
        {
            if (!cache.TryGetValue(key, out var entry)) return null;
            recent.Remove(entry.Node);
            recent.AddFirst(entry.Node);
            return entry.Pixels;
        }
    }
    static void Store(Tile key, int[] pixels)
    {
        lock (cache)
        {
            if (cache.ContainsKey(key)) return;
            if (cache.Count == MaxTiles)
            {
                cache.Remove(recent.Last!.Value);
                recent.RemoveLast();
            }
            cache.Add(key, (pixels, recent.AddFirst(key)));
        }
    }
    readonly Dictionary<(int, int), int[]> tiles = [];
    int world;
    public int Count => tiles.Count;
    public bool Partial;
    // A short interruption should not leave a hole until the next pan.
    // Retry a single transient failure. Neither user cancellation nor a
    // permanent HTTP error (including rate limiting) should be retried.
    internal static async Task<int[]> ReadTile(Func<Task<int[]>> read, CancellationToken ct)
    {
        try { return await read().ConfigureAwait(false); }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex switch
        {
            HttpRequestException http => http.StatusCode == null || (int)http.StatusCode is 408 or >= 500,
            IOException or OperationCanceledException or InvalidDataException or FileFormatException => true,
            _ => false
        })
        {
            await Task.Delay(220, ct).ConfigureAwait(false);
            return await read().ConfigureAwait(false);
        }
    }
    static async Task<int[]> Download(Tile key, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref requests);
        var uri = $"https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{key.Level}/{key.Y}/{key.X}";
        using var ms = new MemoryStream(await client.GetByteArrayAsync(uri, ct).ConfigureAwait(false));
        var img = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (img.PixelWidth != 256 || img.PixelHeight != 256) throw new InvalidDataException();
        var pixels = new int[65536];
        new FormatConvertedBitmap(img, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, 1024, 0);
        return pixels;
    }
    public async Task Load(View view, int side, CancellationToken ct)
    {
        // Bound the whole view, not just each of the hundreds of tile calls.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(35));
        var token = budget.Token;
        int consecutiveFailures = 0;
        int z = Clamp((int)Ceiling(Log2(360 * Nav.XScale(view.Center.Lat) * side / (256 * view.Width))), 1, 17);
        world = 1 << z;
        int X(double lon) => (int)((.5 + lon / 360) * world);
        int Y(double lat) => (int)(Nav.MercY(lat) * world);
        var a = view.Offset(-view.Width * .5, view.Width * .5); var b = view.Offset(view.Width * .5, -view.Width * .5);
        async Task Fetch(int x, int y)
        {
            ct.ThrowIfCancellationRequested();
            var key = new Tile(z, x, y);
            int[]? pixels = Cached(key);
            if (pixels == null)
            {
                bool entered = false;
                try
                {
                    await slots.WaitAsync(token).ConfigureAwait(false);
                    entered = true;
                    pixels = Cached(key);
                    if (pixels == null)
                    {
                        pixels = await ReadTile(() => Download(key, token), token).ConfigureAwait(false);
                        Store(key, pixels);
                        Interlocked.Exchange(ref consecutiveFailures, 0);
                    }
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or InvalidDataException or FormatException or NotSupportedException or OperationCanceledException)
                {
                    Partial = true;
                    if (!token.IsCancellationRequested &&
                        (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }
                        || Interlocked.Increment(ref consecutiveFailures) >= 5)) budget.Cancel();
                    return;
                }
                finally { if (entered) slots.Release(); }
            }
            lock (tiles) tiles[(x, y)] = pixels;
        }
        var tasks = new List<Task>();
        for (int y = Y(a.Lat); y <= Y(b.Lat); y++) for (int x = X(a.Lon); x <= X(b.Lon); x++) tasks.Add(Fetch(x, y));
        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();
    }
    // Longitude is constant down a column. A row crosses only a handful
    // of 256px tiles; avoid a dictionary lookup for every output pixel.
    internal int[] Columns(double centre, int count, double increment)
    {
        var x = new int[count];
        for (int i=0; i<count; i++)
        {
            double lon = centre+(i-count/2)*increment;
            x[i] = (int)((lon/360+.5)*world*256);
        }
        return x;
    }
    internal void FillRow(int[] x, double mercY, int[] target, int start)
    {
        int y=(int)(mercY*world*256), offset=(y&255)*256;
        int last=int.MinValue;
        int[]? row=null;
        for (int i=0; i<x.Length; i++)
        {
            int tile = x[i] >> 8;
            if (tile != last)
            {
                tiles.TryGetValue((tile,y >> 8),out row);
                last=tile;
            }
            target[start+i]=row == null ? -1 : row[offset+(x[i]&255)]&0xffffff;
        }
    }
    public int At(double lon, double mercY)
    {
        int x = (int)((lon / 360 + .5) * world * 256), y = (int)(mercY * world * 256);
        return tiles.TryGetValue((x >> 8, y >> 8), out var arr) ? arr[(y & 255) * 256 + (x & 255)] & 0xffffff : -1;
    }
}

public partial record Terrain(View Bounds, Elevation Data, BitmapSource Texture, Model3D? Model, List<Building> Houses, string Source, int Vertices)
{
    internal SceneProfile Profile { get; init; }
    internal bool Accelerated { get; init; }
    internal enum Imagery { None, Complete, Partial, Missing }
    internal TerrainDetails? Details { get; init; }
    internal Imagery Satellite => Details?.Satellite ?? Imagery.None;
    internal bool Overview => Details?.Overview == true;
    internal string DisplaySource => Details?.Describe() ?? Source;
    internal BitmapSource? Plan { get; init; }
    internal BitmapSource? Screen { get; init; }
    internal NaturalRelief? Nature { get; init; }
    internal float[]? VisualHeights => Nature?.Geometry;
    internal Model3DGroup? BuildingsModel { get; init; }
    internal sealed record MaterialGrid(View Bounds, int Side, Elevation Elevation, int[] Pixels, SurfaceFrame.Coverage Coverage,
        float[]? VisualHeights,Terrain? Navigation);
    internal MaterialGrid? Grid { get; init; }
    internal MapLight Light {get;init;}
    internal record Still(Terrain Source,CameraView Camera,View View,double Vertical,int Width,int Height,bool Depth);
    internal BitmapSource Flat => Plan ?? Texture;
    internal Model3D? MovingModel { get; init; }
    internal bool Prepared { get; init; }
    internal long CacheBytes => (long)Texture.PixelWidth * Texture.PixelHeight * (Plan == null ? 9 : 13)
        + (VisualHeights?.LongLength??0)*8 + Vertices * 48L + Triangles * 12L + CityFaces * 140L + Houses.Count * 300L + (City?.Roofs.Length??0)*40L + (MovingModel != null ? 8L << 20 : 0L);
    public double Finest { get; init; }
    public Spot[] Spots { get; init; } = [];
    public double Coarsest { get; init; }
    public double Simplification { get; init; }
    internal List<BridgeDeck> Decks { get; init; } = [];
    internal int DeckCount => Decks.Count;
    internal CityScene.Layout? City { get; init; }
    internal int DistrictCount { get; init; }
    public int CityCount { get; init; }
    public int CityFaces { get; init; }
    public int Revision { get; init; }
    public int Triangles => Model is Model3DGroup g && g.Children[0] is GeometryModel3D { Geometry: MeshGeometry3D mesh } ? mesh.TriangleIndices.Count / 3 : 0;

    internal static long BuildCount;
    internal static Action<string>? TrackBake { get; set; }
    public static async Task<Terrain> Build(Atlas atlas, View v, bool depth, string style, bool buildings, int n, CancellationToken ct, bool motion = false, bool offlineOverview = false,MapLight light=MapLight.Dusk, Action<Terrain>? preview=null,SceneProfile profile=default,bool context=false)
        => await TryBuild(atlas,v,depth,style,buildings,n,ct,motion,offlineOverview,light,preview,profile,context).ConfigureAwait(false)
            ?? throw new OperationCanceledException(ct);

    // Background views can be superseded while the terrain is baking.
    // Keep the public Build contract for callers that require a complete map.
    internal static Task<Terrain?> TryBuild(Atlas atlas, View v, bool depth, string style, bool buildings, int n, CancellationToken ct, bool motion = false, bool offlineOverview = false,MapLight light=MapLight.Dusk, Action<Terrain>? preview=null,SceneProfile profile=default,bool context=false)
        => Bake(new(atlas,v,depth,style,buildings,n,profile,light)
        {
            Motion=motion,OfflineOverview=offlineOverview,Context=context,Preview=preview
        },ct);

    // One visible grid per pane, independent of the number of zoom levels
    // in the pyramid. Its field identity ties it to a specific data revision.
    internal sealed record LightInputs(GroundField Field, WaterMask? Shore, byte[]? Zones, byte[]? Banks, float[] Smooth,
        RoadStroke? Streets=null, RoadNetwork? Roads=null);
    internal sealed class LightingCache
    {
        internal volatile LightInputs? Last;
    }
    internal static Task<Terrain?> BuildVisible(Atlas atlas,View v,bool depth,string style,bool buildings,int n,
        CancellationToken ct,LightingCache cache,MapLight light,SceneProfile profile,Action<Terrain>? preview=null,Terrain? relight=null,bool keepCity=false,Action<GeometryModel3D>? cityReady=null)
        => Bake(new(atlas,v,depth,style,buildings,n,profile,light)
        {
            Preview=preview,Relight=relight,Cache=cache,KeepCity=keepCity,CityReady=cityReady
        },ct);

    internal Task<Terrain?> RefineMaterial(Atlas atlas, bool buildings, int resolution, CancellationToken ct, Still still,bool full=false)
    {
        // On a resident map bake once for the entire geographic mesh. The
        // same frozen material is valid across pans, zooms and rotations.
        full=still.Depth && (full || atlas.Ground?.Preloaded==true);
        return Bake(new(atlas,full?Bounds:SurfaceFrame.Footprint(still),still.Depth,"relief",buildings,resolution,Profile,Light)
        {
            Projection=still,FullMaterial=full
        },ct);
    }

    // Visible maps, previews and material refinements use the same pipeline.
    // Keep optional stages named: a preview must not inherit a live cache
    // or a callback that would publish a partially built foreground.
    sealed record BakeRequest(Atlas Atlas,View Bounds,bool Depth,string Style,bool Buildings,
        int Resolution,SceneProfile Profile,MapLight Lighting)
    {
        internal bool Motion {get;init;}
        internal bool OfflineOverview {get;init;}
        internal bool Context {get;init;}
        internal bool KeepCity {get;init;}
        internal Still? Projection {get;init;}
        internal bool FullMaterial {get;init;}
        internal GroundField? FirstPass {get;init;}
        internal Terrain? Relight {get;init;}
        internal LightingCache? Cache {get;init;}
        internal Action<Terrain>? Preview {get;init;}
        internal Action<GeometryModel3D>? CityReady {get;init;}
    }

    static async Task<Terrain?> Bake(BakeRequest request,CancellationToken ct)
    {
        if(ct.IsCancellationRequested)return null;
        using var timing=RenderTrace.Measure(request.Projection!=null?"bake.detail":request.Motion?"bake.preview":"bake.foreground");
        var (atlas,v,depth,style,buildings,n,profile,lighting)=request;
        bool motion=request.Motion,offlineOverview=request.OfflineOverview,context=request.Context;
        var still=request.Projection;
        var firstPass=request.FirstPass;
        var cache=request.Cache;
        var relight=request.Relight;
        var surface=still?.Source;
        var watch = TrackBake != null ? System.Diagnostics.Stopwatch.StartNew() : null;
        var steps = watch == null ? null : new List<string>();
        double previous = 0;
        void Mark(string stage)
        {
            if (watch == null) return;
            double now = watch.Elapsed.TotalMilliseconds;
            steps!.Add($"{stage}={now - previous:F1}");
            previous = now;
        }
        void Report()
        {
            if (watch == null) return;
            Mark("upload");
            TrackBake?.Invoke($"{atlas.Region} {(depth?"3D":"2D")} {n} {(surface!=null?"finish":motion?"warm":"base")} {v.Width:F0} {watch.Elapsed.TotalMilliseconds:F1} {string.Join(" ",steps!)}");
        }
        var sky=Sky.For(lighting);
        if(surface==null && firstPass==null) Interlocked.Increment(ref BuildCount);
        int revision = atlas.Revision;
        // Request only tiles in this view. Network I/O can overlap terrain,
        // model and lighting work without prefetching off-screen imagery.
        var sat = new Satellite();
        var imagery = style == "sat" ? sat.Load(v,n,ct) : null;
        bool keepLight=cache!=null && depth && style=="relief" && n<=1025 && SceneWorkers.Memory>=8L<<30;
        var saved=keepLight && cache!.Last is { } last && ReferenceEquals(last.Field,relight?.Data.Local)
            ? last : null;
        var priorStreets=atlas.RoadsEnabled ? saved?.Streets : null;
        using var roadPass = priorStreets == null && firstPass == null && atlas.RoadsEnabled && v.Width < 210000
            ? new RoadPass(atlas, v, n, still is { Depth:false } ? Clamp(n/1950d,1,1.7) : 1, ct) : null;
        // Only numeric, independently owned data may cross a layer boundary.
        // A cancelled scene can leave a sibling task completing after its owner.
        Task<T> Layer<T>(Func<T> create)
        {
            var task = Task.Run(create, ct);
            _ = task.ContinueWith(t => System.Diagnostics.Trace.WriteLine(t.Exception), CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
        var instances = buildings && !atlas.Places.Direct && v.Width <= CityScene.Extent ? Layer(() => atlas.Places.Scene(v.Center,v.Width,ct)) : null;
        var cityLayer = buildings && atlas.Places.Direct && v.Width<=CityScene.Extent
            ? Layer(()=>CityLayer.Prepare(atlas.Places.City,v,n,depth,surface==null,sky,surface?.City??relight?.City,ct,context,profile.Quality==TerrainQuality.Low,relight?.BuildingsModel,request.CityReady)) : null;
        var settlements = buildings && style == "relief" && v.Width is > CityScene.Extent and < 200000 && atlas.Places.Direct
            ? Layer(() => atlas.Places.City?.District(v,n,ct)) : null;
        GroundField? local = firstPass??saved?.Field;
        if (local == null && atlas.Ground != null)
        {
            using var reading=RenderTrace.Measure("ground.read");
            try { local = await atlas.Ground.Read(v,n,ct,surface!=null).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { atlas.Ground.Issue = ex.Message; }
        }
        if(ct.IsCancellationRequested)return null;
        if(surface!=null && local==null)return surface;
        if (local!=null && request.Preview!=null && (n-1)%512==0)
            StartFirstPass(atlas, v, depth, style, lighting, local, request.Preview, ct,request.KeepCity ? cityLayer : null);
        var data = offlineOverview ? atlas.OfflineSlice(v) : local == null ? atlas.Slice(v.Center, v.Width) :
            local.Regional ? atlas.OfflineSlice(v) : atlas.Slice(v.Center, v.Width, local.Spacing);
        Mark(saved==null?"ground":"reuseGround");
        var count = n * n;
        bool relief = style == "relief";
        var heights = local?.Heights ?? new float[count];
        var palette = TerrainColors.Tints(atlas.Region);
        var kinds = local?.Types ?? new byte[count];
        double step = v.Width / (n - 1), dy = step / Nav.M, dx = step / Nav.XScale(v.Center.Lat);
        var options = SceneWorkers.Options(ct,n,motion ? 32 : 64);
        var samples=TerrainSampling.Read(data,local,v,n,style=="sat",heights,kinds,options);
        if(ct.IsCancellationRequested)return null;
        // No pass below modifies the height lattice. Build geometry in
        // parallel with lighting so its upload is not on the lighting tail.
        bool enhance = depth && !context && relief && profile.Quality==TerrainQuality.High &&
            local!=null && !offlineOverview && firstPass==null && step<120;
        float[] display=heights;
        var natureTask=enhance ? relight?.Nature is { } cachedNature ? Task.FromResult(cachedNature)
            : Layer(()=>NaturalRelief.Create(v,atlas.Region,n,heights,kinds,local!.Zones,ct,motion,profile)) : null;
        (MeshGeometry3D mesh,double tolerance,MeshGeometry3D? smaller)? Geometry()
        {
            using var geometryTime=RenderTrace.Measure("mesh.create");
            return TerrainMesh.Create(display,n,v.Width,motion,profile.Quality==TerrainQuality.High && firstPass==null,
                relight?.Model,relight?.MovingModel,relight?.Simplification??0,ct,
                singleMesh:atlas.Ground?.Preloaded==true && relief);
        }
        var geometry = depth && surface == null && !enhance ? Layer(Geometry) : null;
        var interval = step > 100 ? 200 : step > 30 ? 100 : step > 10 ? 50 : step > 4 ? 25 : 10;
        // A short separable filter acts on normals only. Triangle vertices retain
        // the original sampled heights. Compute the horizon in terrain metres.
        using var work = new MapBuffer<float>(n);
        using var shore = saved==null && samples.HasWater ? new MapBuffer<byte>(n) : null;
        if (shore != null) BankDistances(kinds,shore.Data,work.Data,n,ct);
        var banks=shore?.Data??saved?.Banks;
        if(ct.IsCancellationRequested)return null;
        Mark("water");
        using var filtered = saved==null ? new MapBuffer<float>(n) : null;
        var tmp = work.Data; var smooth = saved?.Smooth??filtered!.Data;
        int radius = Clamp((int)Round((relief ? 16 : 34) / step), 1, 44);
        if(saved==null)
        {
            TerrainNormals.Blur(heights,smooth,tmp,n,radius,options);
            if (radius > 1 && !ct.IsCancellationRequested) TerrainNormals.Blur(smooth,smooth,tmp,n,radius,options);
        }
        if(ct.IsCancellationRequested)return null;
        var horizon = tmp;
        var rays=depth?sky:Sky.For(MapLight.Dusk);
        if (depth) rays.Horizon(smooth,horizon,n,step,ct);
        if(ct.IsCancellationRequested)return null;
        Mark("normals");
        int[]? columns = null;
        if (imagery != null)
        {
            await imagery.ConfigureAwait(false);
            columns = sat.Columns(v.Center.Lon,n,dx);
            Mark("imagery");
        }
        // Near and broad relief in physical metres. On zoom the ground
        // represented by a pixel changes, but illumination is world-fixed.
        int a = Clamp((int)Round(95 / step), 3, 45);
        int b = Clamp((int)Round(360 / step), 9, 115);
        // Only the fine bridge approach mask is consulted while shading.
        // All other road overlays can finish concurrently with the land.
        var decks = priorStreets!=null ? relight!.Decks : roadPass?.Decks ?? [];
        var strokeLayer = priorStreets ?? (roadPass != null && step < 1.8 ? await roadPass.Ready.ConfigureAwait(false) : null);
        if(ct.IsCancellationRequested)return null;
        if(priorStreets==null)strokeLayer?.Attach(v,local,decks);
        var coverage = saved?.Shore??local?.Shore;
        Mark("roads");
        // Leave the grid buffers available to concurrent mesh work until
        // shading actually begins. Cancelled tiles need neither raster.
        using var raster = new MapBuffer<int>(n);
        using var daylight = depth && surface==null && relight?.Plan==null ? new MapBuffer<int>(n) : null;
        var pixels = raster.Data;
        var flatInk = daylight?.Data;
        var finish = relief ? new MapPalette(v,atlas.Region,step,sky,enhance) : null;
        var zones = saved?.Zones??local?.Zones;
        var perspective=!request.FullMaterial && still is {Depth:true} && SurfaceFrame.CanResolve(still.Source);
        if(perspective)Array.Clear(pixels);
        bool gpu=false;
        if(profile.Gpu && firstPass==null && n>=513)
        {
            using var imageryPixels=columns==null ? null : new MapBuffer<int>(n);
            if(imageryPixels!=null)
                SceneWorkers.ForRows(0,n,options,row=>sat.FillRow(columns!,Nav.MercY(v.Center.Lat+(n/2-row)*dy),imageryPixels.Data,row*n));
            var brush=finish??new MapPalette(v,atlas.Region,step,sky);
            var parameters=brush.Parameters(n,style,depth,flatInk!=null,step,a,b,interval,zones!=null);
            gpu=GpuTerrain.TryShade(profile,new(n,pixels,flatInk,heights,smooth,depth?horizon:null,zones,
                brush.Lookup(relief?null:palette),parameters,b,imageryPixels?.Data),ct);
            if(ct.IsCancellationRequested)return null;
            Mark(gpu?"gpu":"cpu-retry");
        }
        NaturalRelief? nature=null;
        if(natureTask!=null)
        {
            nature=await natureTask.ConfigureAwait(false);
            if(ct.IsCancellationRequested)return null;
            display=nature.Geometry;
            if(surface==null)geometry=Layer(Geometry);
            Mark(nature.ComputedByGpu?"gpuShape":"canopy");
        }
        var projection=perspective?SurfaceFrame.Index(still!,v,display,n,ct,true):null;
        if(ct.IsCancellationRequested)return null;
        // Shade the collar too. A pan or orbit within this grid then needs
        // only a new projection, including areas outside the first frustum.
        bool residentMaterial=projection!=null && SceneWorkers.Memory>=10L<<30;
        if(residentMaterial)projection!.Clip.Include(0,0,n-1,n-1);
        if (!motion || firstPass != null) options.MaxDegreeOfParallelism = SceneWorkers.Count(n);
        TerrainShading.Apply(
            new(n,v,step,heights,kinds,smooth,horizon,banks,zones,coverage),
            new(style,depth,sky,rays,palette,finish,interval,a,b,atlas.RoadsEnabled,strokeLayer),
            new(pixels,flatInk,gpu,projection),sat,columns,options);
        if(ct.IsCancellationRequested)return null;
        Mark("shading");
        if(nature!=null)
        {
            nature.Light(pixels,heights,smooth,horizon,sky,projection?.Clip,coverage,ct,motion);
            Mark("material");
        }
        // Hand scratch arrays straight to the mesh builder and neighbouring
        // jobs; declarations above still guarantee release on cancellation.
        LightInputs? toCache=null;
        if(keepLight && saved==null && local is {Spacing:>0})
        {
            if(ct.IsCancellationRequested)return null;
            toCache = new(local,coverage,zones,shore?.Take(),filtered!.Take());
        }
        work.Dispose(); filtered?.Dispose(); shore?.Dispose();
        coverage = null;
        if (local != null && saved==null) { local.Shore = null; local.Zones = null; }
        if(ct.IsCancellationRequested)return null;
        var houses = instances == null ? [] : await instances.ConfigureAwait(false);
        int districtCount=0;
        if (settlements != null && await settlements.ConfigureAwait(false) is { } marks)
        {
            if(ct.IsCancellationRequested)return null;
            districtCount=marks.Sum(block=>block.Count);
            CityScene.PaintDistrict(marks,n,kinds,flatInk??(depth?null:pixels),depth?pixels:null,ct,sky);
        }
        Mark("instances");
        if (roadPass != null && step >= 1.8)
        {
            strokeLayer = await roadPass.Ready.ConfigureAwait(false);
            if(ct.IsCancellationRequested)return null;
            strokeLayer?.Attach(v,local,decks);
        }
        var roads = priorStreets!=null ? saved!.Roads : roadPass?.Roads;
        if(toCache!=null)
        {
            if(ct.IsCancellationRequested)return null;
            cache!.Last=toCache with {Streets=strokeLayer?.Retain(),Roads=roads};
        }
        strokeLayer?.Composite(ct,pixels,daylight:relief&&!depth,moon:depth&&lighting==MapLight.Moon);
        if(flatInk!=null)strokeLayer?.Composite(ct,flatInk,relief);
        int segments = (strokeLayer?.Segments ?? 0) + decks.Count;
        bool raised = depth && local is { Regional:false } && v.Width/((surface?.Texture.PixelWidth??n)-1)<=3.5 && decks.Count>0;
        if (!raised) foreach (var deck in decks) deck.Paint(v,n,pixels);
        var runways = Airfield.Paint(atlas.Places.Airports, v, pixels, n, local, ct,depth&&lighting==MapLight.Moon);
        if (flatInk!=null)
        {
            foreach (var deck in decks) deck.Paint(v,n,flatInk);
            Airfield.Paint(atlas.Places.Airports,v,flatInk,n,local,ct);
        }
        Mark("features");
        int placed = 0, cityFaces = 0;
        var buildingsLayer=cityLayer==null ? null : await cityLayer.ConfigureAwait(false);
        if(ct.IsCancellationRequested)return null;
        var urban=buildingsLayer?.Mesh;
        BitmapSource? plan = relight?.Plan;
        BitmapSource DeckPlan(UrbanRelief? rooftops)
        {
            var flat=flatInk??(int[])pixels.Clone();
            if (raised && flatInk==null) foreach (var deck in decks) deck.Paint(v,n,flat);
            rooftops?.Paint(flat,ct);
            var top = BitmapSource.Create(n,n,96,96,PixelFormats.Bgr32,null,flat,n*4);
            top.Freeze();
            return top;
        }
        if (buildingsLayer is { } layer)
        {
            houses=layer.Layout.Models;
            placed=layer.Visible; cityFaces=layer.Faces;
            var drawing=layer.Shadow;
            drawing.Footprints(pixels,flatInk,kinds,sky,ct);
            if(layer.Plan!=null)plan=DeckPlan(layer.Plan);
            drawing.Paint(pixels,ct);
            if (depth && relief && lighting==MapLight.Moon) drawing.GroundGlow(pixels,kinds,ct);
        }
        if (surface==null && (raised || flatInk!=null) && plan==null) plan=DeckPlan(null);
        daylight?.Dispose();
        if(ct.IsCancellationRequested)return null;
        Mark("city");
        if(still is {Depth:true} && projection != null)
        {
            var image=SurfaceFrame.Resolve(still,v,display,pixels,n,ct,relief,projection);
            if(ct.IsCancellationRequested)return null;
            if(image==null)return still.Source;
            Terrain? navigation=null;
            if(residentMaterial && (still.Source.MovingModel??still.Source.Model) is Model3DGroup basisModel)
            {
                // Same UVs, mesh and city instances as the regular view. Upload
                // the frozen texture before input, never stretch a camera frame.
                var texture=NavigationTexture(still.Source,v,n,pixels,ct);
                if(texture==null)return null;
                var render=Retexture(basisModel,texture,still.Source.Texture.PixelWidth);
                navigation=still.Source with {MovingModel=render,Data=v==still.Source.Bounds?data:still.Source.Data};
            }
            Mark("project"); Report();
            return still.Source with { Screen=image, Data=data, Grid=new MaterialGrid(v,n,data,raster.Take(),projection.Clip,nature?.Geometry,navigation) };
        }
        if(surface!=null && v!=surface.Bounds)return surface;
        BitmapSource tex;
        using(RenderTrace.Measure("texture.create"))
        {
            tex = BitmapSource.Create(n, n, 96, 96, PixelFormats.Bgr32, null, pixels, n * 4); tex.Freeze();
        }
        raster.Dispose();
        if (surface!=null || !depth) Report();
        if(surface!=null && !depth)return surface with {Plan=tex,Data=data};
        if (surface?.Model is Model3DGroup basis)
        {
            if(ct.IsCancellationRequested)return null;
            var render=Retexture(basis,tex,surface.Texture.PixelWidth);
            return surface with { Model=render, Data=data,MovingModel=request.FullMaterial?null:surface.MovingModel };
        }
        int dcs=samples.Used, none=samples.Missing;
        double best=samples.Finest, worst=samples.Coarsest;
        var details = new TerrainDetails(dcs, none, count, best, worst, local?.Regional, local?.Spacing,
            segments > 0, decks.Count > 0, roads?.Issue.Length > 0, runways, style is "relief" or "contour" ? interval : 0,
            style != "sat" ? Imagery.None : sat.Count == 0 ? Imagery.Missing : sat.Partial ? Imagery.Partial : Imagery.Complete);
        string src = details.Describe();
        if (!depth) return new(v, data, tex, null, houses, src, 0) { Details=details, Profile=profile, Accelerated=gpu, Light=lighting, Decks = decks, City=buildingsLayer?.Layout, DistrictCount=districtCount, CityCount = placed, CityFaces = cityFaces, Finest = best, Coarsest = worst, Revision = revision };
        // The mesh worker may resume this method on another thread. All
        // WPF objects crossing that boundary must already be immutable.
        if(ct.IsCancellationRequested)return null;
        var completed = geometry == null ? Geometry() : await geometry.ConfigureAwait(false);
        if(completed is not { } meshes || ct.IsCancellationRequested)return null;
        var (mesh, tol, navMesh) = meshes;
        Mark("mesh");
        using var modelTime=RenderTrace.Measure("model.create");
        var model = new Model3DGroup();
        // The hillshade is baked into the map. WPF adds an emissive pass to
        // the existing framebuffer, including any wider chart below this one.
        // Write opaque black only on the mesh first. Outside its silhouette
        // the overview stays visible, and building lights remain independent.
        model.Children.Add(new GeometryModel3D(mesh, OpaqueRelief(tex,n)));
        model.Children.Add(new AmbientLight(sky.Ambient));
        model.Children.Add(new DirectionalLight(sky.Key,sky.Direction));
        if (raised) model.Children.Add(BridgeDeck.Build(v,decks));
        if (urban is { Children.Count: >0 }) model.Children.Add(urban);
        else if (houses.Count > 0 && !atlas.Places.Direct)
        {
            placed=houses.Count;cityFaces=houses.Count*10;
            if(FallbackBuildings(houses,v,data,ct) is not {} buildingsModel)return null;
            model.Children.Add(buildingsModel);
        }
        model.Freeze();
        var moving=navMesh==null?null:ReplaceGround(model,new GeometryModel3D(navMesh,
            ((GeometryModel3D)model.Children[0]).Material));
        Report();
        return new(v, data, tex, model, houses, src, mesh.Positions.Count) { Details=details, Nature=nature, BuildingsModel=urban, Profile=profile, Accelerated=gpu, Light=lighting, Plan = plan, MovingModel = moving, Prepared = motion, Decks = decks, City=buildingsLayer?.Layout, DistrictCount=districtCount, CityCount = placed, CityFaces = cityFaces, Finest = best, Coarsest = worst, Simplification = tol, Revision = revision, Spots = motion ? [] : relight?.Spots??SpotHeights.Select(v, n, heights) };
    }

    static GeometryModel3D? FallbackBuildings(List<Building> houses,View v,Elevation data,CancellationToken ct)
    {
        var faces = new MeshGeometry3D();
        foreach (var house in houses)
        {
            if(ct.IsCancellationRequested)return null;
            double x = v.X(house.At), y = v.Y(house.At), z = data.Height(house.At), c = Cos(house.Angle), s = Sin(house.Angle);
            var corners = new Point3D[8]; int pos = 0;
            foreach (var level in new[] { -Max(3, house.Height * .25), house.Height })
                for (int i = 0; i < 4; i++)
                {
                    double dx1 = (i == 0 || i == 3 ? -.5 : .5) * house.Width, dy1 = (i < 2 ? -.5 : .5) * house.Depth;
                    corners[pos++] = new(x + c * dx1 + s * dy1, y - s * dx1 + c * dy1, z + level);
                }
            void Quad(int a, int b, int c1, int d)
            {
                int k = faces.Positions.Count;
                faces.Positions.Add(corners[a]); faces.Positions.Add(corners[b]); faces.Positions.Add(corners[c1]); faces.Positions.Add(corners[d]);
                foreach (int index in new[] { 0, 1, 2, 0, 2, 3 }) faces.TriangleIndices.Add(k + index);
            }
            for (int i = 0; i < 4; i++) Quad(i, (i + 1) % 4, (i + 1) % 4 + 4, i + 4);
            Quad(4, 5, 6, 7);
        }
        return new GeometryModel3D(faces,new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(223,196,160))));
    }

    static Model3DGroup Retexture(Model3DGroup basis,BitmapSource image,int uvSize)
    {
        var ground=(GeometryModel3D)basis.Children[0];
        return ReplaceGround(basis,new GeometryModel3D(ground.Geometry,OpaqueRelief(image,uvSize)));
    }

    // Relighting, resolution changes and moving meshes must retain exactly
    // the same lights, bridge decks and buildings in the same render order.
    static Model3DGroup ReplaceGround(Model3DGroup basis,GeometryModel3D ground)
    {
        var result=new Model3DGroup();
        result.Children.Add(ground);
        for(int i=1;i<basis.Children.Count;i++)result.Children.Add(basis.Children[i]);
        result.Freeze();
        return result;
    }

    // Keep the mapping between the WPF material and its GPU counterpart
    // next to the builder. Unknown material types stay on the WPF path.
    internal static bool TryRelief(Model3DGroup model,out MeshGeometry3D mesh,out ImageBrush brush)
    {
        if(model.Children.Count>0 && model.Children[0] is GeometryModel3D
            { Geometry: MeshGeometry3D geometry, Material: MaterialGroup material } &&
            material.Children.Count==2 && material.Children[0] is DiffuseMaterial &&
            material.Children[1] is EmissiveMaterial { Brush: ImageBrush { ImageSource: BitmapSource texture } image } &&
            (texture.Format==PixelFormats.Bgr32 || texture.Format==PixelFormats.Bgra32))
        {
            mesh=geometry; brush=image;
            return true;
        }
        mesh=null!; brush=null!;
        return false;
    }
    static Material OpaqueRelief(BitmapSource texture,int uvSize)
    {
        var brush=new ImageBrush(texture);
        if(uvSize!=texture.PixelWidth)
        {
            double span=(1-1d/uvSize)/(1-1d/texture.PixelWidth);
            brush.Viewport=new(.5*(1-span),.5*(1-span),span,span);
        }
        var mat=new MaterialGroup();
        mat.Children.Add(new DiffuseMaterial(Brushes.Black));
        mat.Children.Add(new EmissiveMaterial(brush));
        return mat;
    }
}
