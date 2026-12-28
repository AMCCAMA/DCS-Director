using static System.Math;
namespace Director;

public enum TerrainQuality { Medium, Low, High }

// All background work holds an immutable copy. A view cannot accidentally
// pick up a newly selected material set halfway through an older bake.
public readonly record struct SceneProfile(TerrainQuality Quality = TerrainQuality.Medium,
    bool Gpu = false, string? Adapter = null)
{
    internal string Grade => Quality switch { TerrainQuality.Low => Ui.T("低"), TerrainQuality.High => Ui.T("高"), _ => Ui.T("中") };
    internal SceneProfile For(bool depth) => this with
    {
        Quality = depth ? Quality : TerrainQuality.Medium,
        Adapter = Gpu ? Adapter : null
    };
}

internal static class SceneSettings
{
    internal static SceneProfile Current { get; private set; }
    static readonly JsonSerializerOptions format = new() { WriteIndented = true,
        Converters = { new JsonStringEnumConverter<TerrainQuality>() } };
    static string? file;
    internal static bool SavePreferences=>file!=null;
    internal static void Initialize(bool test, string[] args)
    {
        // Test commands never inherit or overwrite a player's preferences.
        if (test)
        {
            file = null;
            var quality = args.Contains("--low") ? TerrainQuality.Low :
                args.Contains("--high") ? TerrainQuality.High : TerrainQuality.Medium;
            Current = new(quality,args.Contains("--gpu"),args.FirstOrDefault(s=>s.StartsWith("--adapter=",StringComparison.Ordinal))?[10..]);
            return;
        }
        file = Path.Combine(DirectorInfo.Local, "landscape.json");
        Current = Read(file);
    }
    internal static SceneProfile Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return default;
            var p = JsonSerializer.Deserialize<SceneProfile>(File.ReadAllText(path),format);
            return Enum.IsDefined(p.Quality) ? p : default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { System.Diagnostics.Trace.WriteLine(ex); return default; }
    }
    internal static void Write(string path, SceneProfile p)
    {
        string tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllText(tmp,JsonSerializer.Serialize(p,format));
        File.Move(tmp,path,true);
    }
    internal static void Change(SceneProfile profile)
    {
        if (!Enum.IsDefined(profile.Quality)) throw new ArgumentOutOfRangeException(nameof(profile));
        if(file!=null) Write(file,profile);
        Current = profile;
    }
}

// Environment.ProcessorCount respects process affinity and processor limits.
// Allocate more workers to the displayed sheet. Concurrent speculative sheets
// split a smaller share so the input dispatcher and the simulator can run.
internal static class SceneWorkers
{
    internal static readonly int Logical = Environment.ProcessorCount;
    internal static readonly long Memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
    internal static readonly int Foreground = Capacity(Logical);
    internal static int Capacity(int logical) => Max(1,logical - Max(1,logical / 12));
    // A speculative terrain job can fork bitmap, DEM, roads and urban work.
    // Keep those loops from simultaneously claiming the whole thread pool.
    static readonly AsyncLocal<bool> predicting=new();
    internal static Task<T> Preload<T>(bool speculative,Func<Task<T>> build)=>Task.Run(()=>
    {
        predicting.Value=speculative;
        return build();
    });
    internal static int Count(int available, int percent = 100)
    {
        int n=Clamp((Foreground * percent + 99) / 100,1,Max(1,available));
        return predicting.Value?Min(n,Max(1,Logical/4)):n;
    }
    // A viewport may disappear while a previous bake still owns the slot.
    // Avoid a throwing cancellable semaphore wait inside the thread pool.
    // Recheck ownership after every bounded, asynchronous wait.
    internal static async ValueTask<bool> Enter(SemaphoreSlim gate,CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            if(!await gate.WaitAsync(16).ConfigureAwait(false))continue;
            if(!token.IsCancellationRequested)return true;
            gate.Release();
        }
        return false;
    }

    // A new gesture can cancel a pending timer. Propagate real faults.
    internal static async ValueTask<bool> Completed(Task wait)
    {
        await wait.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if(wait.IsCanceled)return false;
        wait.GetAwaiter().GetResult();
        return true;
    }

    // For discardable scene passes only. Stop scheduling new work and join
    // active writers before returning pooled buffers. Real failures propagate.
    internal static bool ForRows(int first,int end,ParallelOptions options,Action<int> row)
    {
        var token=options.CancellationToken;
        if(token.IsCancellationRequested)return false;
        var workers=new ParallelOptions {MaxDegreeOfParallelism=options.MaxDegreeOfParallelism};
        Parallel.For(first,end,workers,(i,state)=>
        {
            if(token.IsCancellationRequested){state.Stop();return;}
            row(i);
        });
        return !token.IsCancellationRequested;
    }

    internal static ParallelOptions Options(CancellationToken token,int items,int percent=100)
        => new() { CancellationToken=token, MaxDegreeOfParallelism=Count(items,percent) };
}

public sealed partial class MapPane
{
    internal SceneProfile Graphics { get; private set; } = SceneSettings.Current;
    internal bool Refine => Depth ? Graphics.Quality!=TerrainQuality.Low : Ultra;

    internal void UseProfile(SceneProfile profile)
    {
        if (Graphics == profile) return;
        var old=Graphics;
        Graphics=profile;
        if (Atlas==null)return;
        if (old.For(Depth)==profile.For(Depth))
        {
            if(!Depth && old.Quality!=profile.Quality)
            {
                CancelUnusedPeer();
            }
            return;
        }
        // Keep the current image while the next profile loads at this pose.
        // A cache entry is eligible only when its full profile matches.
        zoom.Stop(); ClearFinish(); preloader?.Cancel(); districtJob?.Cancel();
        // Retrying after a missing / disconnected adapter must perform a
        // new dispatch, even at an otherwise identical camera.
        if(profile.Gpu)
        {
            cache.InvalidateFailedAdapter(profile.Adapter,
                (key,bounds)=>recentDetail.RemoveAll(d=>d.Key==key && d.Bounds==bounds));
            if(district is {Accelerated:false})district=null;
        }
        zoom.ClearAnchors(); navigation=false; backdrop=null;
        baseProjection=null;
        Redraw(); Schedule();
    }
}
