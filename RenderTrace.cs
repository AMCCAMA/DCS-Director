using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows.Threading;

namespace Director;

// Only the opt-in map/range benchmarks create this recorder. Keep sampling off
// the I/O path. All times are wall times on the CPU, including GPU API waits.
internal sealed class RenderTrace : IDisposable
{
    readonly int maxSamples;
    static RenderTrace? active;
    readonly AsyncLocal<int> origin=new();
    readonly Dispatcher dispatcher=Dispatcher.CurrentDispatcher;
    readonly ConcurrentDictionary<DispatcherOperation,Interval> queued=new();
    readonly ConcurrentQueue<Sample> samples=new();
    readonly string directory;
    readonly long epoch=Stopwatch.GetTimestamp();
    readonly TimeSpan initialPause=GC.GetTotalPauseDuration();
    readonly long initialBytes=GC.GetTotalAllocatedBytes();
    int latest,count;

    internal RenderTrace(string directory,int cycles=1)
    {
        this.directory=directory;
        // Multi-cycle map runs use one recorder. Grow only as samples
        // arrive and keep the same bounded limit for a single pass.
        maxSamples=65536*Math.Clamp(cycles,1,10);
        if(Interlocked.CompareExchange(ref active,this,null)!=null)
            throw new InvalidOperationException("Only one renderer benchmark can run at a time.");
        dispatcher.Hooks.OperationPosted+=Posted;
        dispatcher.Hooks.OperationStarted+=Started;
        dispatcher.Hooks.OperationAborted+=Aborted;
    }

    // Camera callbacks can be coalesced by WPF. Tag them with the latest
    // input on the UI thread. Task.Run inherits the submitting input via
    // ExecutionContext so a late worker does not move to a newer gesture.
    int Current=>dispatcher.CheckAccess()?latest:origin.Value;
    internal static int RequestId=>Volatile.Read(ref active)?.Current??0;
    // An async render loop can resume on the dispatcher under the original
    // ExecutionContext. Set the origin locally before it submits child jobs.
    internal static void SetWorkerOrigin(int input)
    {
        if(Volatile.Read(ref active) is {} trace && !trace.dispatcher.CheckAccess())
            trace.origin.Value=input;
    }

    internal void Input(string name)
    {
        origin.Value=++latest;
        using var marker=Measure(name,latest);
    }

    readonly record struct Sample(int Request,string Stage,long Start,long End,int Thread,
        TimeSpan Pause,TimeSpan TotalPause);

    internal readonly struct Interval : IDisposable
    {
        readonly RenderTrace? owner;
        readonly int request;
        readonly string stage;
        readonly long start;
        readonly TimeSpan pause;
        internal Interval(RenderTrace owner,string stage,int request)
        {
            this.owner=owner;
            this.request=request;
            this.stage=stage;
            pause=GC.GetTotalPauseDuration();
            start=Stopwatch.GetTimestamp();
        }
        public void Dispose()
        {
            if(owner==null)return;
            long end=Stopwatch.GetTimestamp();
            var now=GC.GetTotalPauseDuration();
            if(Interlocked.Increment(ref owner.count)<=owner.maxSamples)
                owner.samples.Enqueue(new(request,stage,start,end,Environment.CurrentManagedThreadId,
                    now-pause,now-owner.initialPause));
        }
    }

    internal static Interval Measure(string stage,int? request=null) =>
        Volatile.Read(ref active) is {} trace ? new(trace,stage,request??trace.Current) : default;

    void Posted(object? sender,DispatcherHookEventArgs e)
    {
        var stage=e.Operation.Priority switch
        {
            DispatcherPriority.Render=>"ui.queue.render",
            DispatcherPriority.Input=>"ui.queue.input",
            DispatcherPriority.Normal=>"ui.queue.normal",
            _=>null
        };
        if(stage!=null)queued.TryAdd(e.Operation,new(this,stage,Current));
    }
    void Started(object? sender,DispatcherHookEventArgs e)
    {
        if(queued.TryRemove(e.Operation,out var interval))interval.Dispose();
    }
    void Aborted(object? sender,DispatcherHookEventArgs e)=>queued.TryRemove(e.Operation,out _);

    public void Dispose()
    {
        if(Interlocked.CompareExchange(ref active,null,this)!=this)return;
        dispatcher.Hooks.OperationPosted-=Posted;
        dispatcher.Hooks.OperationStarted-=Started;
        dispatcher.Hooks.OperationAborted-=Aborted;
        queued.Clear();
        var elapsed=Stopwatch.GetElapsedTime(epoch);
        var pause=GC.GetTotalPauseDuration()-initialPause;
        long allocated=GC.GetTotalAllocatedBytes()-initialBytes;
        using var process=Process.GetCurrentProcess();
        using var report=new StreamWriter(Path.Combine(directory,"trace-summary.txt"));
        report.WriteLine($"wall_ms={elapsed.TotalMilliseconds:F2} gc_ms={pause.TotalMilliseconds:F2} allocated_mib={allocated/1048576d:F1} working_mib={process.WorkingSet64>>20} peak_mib={process.PeakWorkingSet64>>20} dropped={Math.Max(0,count-maxSamples)}");
        report.WriteLine($"epoch={epoch} frequency={Stopwatch.Frequency}");
        report.WriteLine("Input and region markers are timestamps in trace.csv, not measured latencies.");
        report.WriteLine("Overlapping CPU intervals, not additive. GC pauses are process-wide. GPU calls time submission or waits, not GPU execution. WPF submission is not display presentation.");
        using var csv=new StreamWriter(Path.Combine(directory,"trace.csv"));
        csv.WriteLine("request,stage,start_ms,elapsed_ms,gc_ms,cumulative_gc_ms,end_thread");
        var rows=samples.ToArray();
        static double Duration(Sample s)=>Stopwatch.GetElapsedTime(s.Start,s.End).TotalMilliseconds;
        foreach(var s in rows.OrderBy(s=>s.Start))
            csv.WriteLine($"{s.Request},{s.Stage},{Stopwatch.GetElapsedTime(epoch,s.Start).TotalMilliseconds:F4},{Duration(s):F4},{s.Pause.TotalMilliseconds:F4},{s.TotalPause.TotalMilliseconds:F4},{s.Thread}");
        foreach(var group in rows.GroupBy(s=>s.Stage).OrderBy(g=>g.Key))
        {
            if(group.Key.StartsWith("input.") || group.Key.StartsWith("region.") || group.Key.StartsWith("range.input."))continue;
            var values=group.Select(Duration).Order().ToArray();
            double P(double p)=>values[(int)Math.Ceiling(values.Length*p)-1];
            report.WriteLine($"{group.Key} n={values.Length} p50={P(.50):F3} p95={P(.95):F3} p99={P(.99):F3} max={values[^1]:F3} over50={values.Count(v=>v>50)}");
        }
    }
}
