using System.Collections.Concurrent;

namespace Director;

// These switches are available to the local review commands only. No settings
// file is written and ordinary mission/console startup never opts in.
internal static class RendererOptions
{
    internal static bool Prototype { get; private set; }
    internal static bool DisableRangeReuse { get; private set; }
    internal static bool SimulateUnitLoss {get;private set;}
    internal static bool SimulateBusy {get;private set;}
    internal static bool SimulateFailure { get; private set; }
    internal static bool MaterialAudit {get;private set;}
    internal static bool GpuRanges {get;private set;}
    internal static bool GpuUnits {get;private set;}

    internal static bool Initialize(string[] args)
    {
        DisableRangeReuse=args.Contains("--no-range-reuse");
        if(args.Length<2 || args[0] is not ("--map-preview" or "--map-speed" or "--range-qa" or "--switch-qa" or
            "--resident-qa" or "--gestures" or "--projection-qa"))return false;
        bool requested=args.Contains("--d3d11-map");
        Prototype=requested && args.Contains("--gpu");
        MaterialAudit=Prototype && args.Contains("--material-audit");
        GpuRanges=Prototype && !args.Contains("--wpf-ranges");
        GpuUnits=Prototype && !args.Contains("--wpf-units");
        SimulateUnitLoss=GpuUnits && args.Contains("--simulate-unit-loss");
        SimulateBusy=Prototype && args.Contains("--simulate-overlay-busy");
        SimulateFailure=Prototype && args.Contains("--simulate-device-loss");
        if(requested && !Prototype)RenderCounters.Count("fallback.gpu-disabled");
        return true;
    }

    internal static void Report(string[] args,string label,string? id,bool active)
    {
        bool requested=args.Contains("--d3d11-map");
        var counts=RenderCounters.Totals;
        string route=counts.ContainsKey("published") ? "D3D11/D3DImage + WPF" : "WPF";
        Directory.CreateDirectory(args[1]);
        File.WriteAllLines(Path.Combine(args[1],"backend.txt"),
            new[] { $"requested={(requested?"D3D11":"WPF")} actual={route}",
                $"device={label} id={id} gpu={active} rangeReuse={!DisableRangeReuse}" }
            .Concat(counts.OrderBy(p=>p.Key).Select(p=>$"{p.Key}={p.Value}")));
    }
}

// Hot-path diagnostics are write-only for the device and the UI layers.
// Benchmark switches and the output file belong to the review command.
internal static class RenderCounters
{
    static readonly ConcurrentDictionary<string,long> counts=new();
    internal static IReadOnlyDictionary<string,long> Totals=>counts;
    internal static void Count(string key)=>Add(key,1);
    internal static void Add(string key,long value)=>counts.AddOrUpdate(key,static (_,v)=>v,static (_,n,v)=>n+v,value);
}
