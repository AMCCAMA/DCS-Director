using System.Windows.Threading;
using System.Diagnostics;
using Vortice.DXGI;

namespace Director;

// Trace only. DXGI measures the selected adapter's local segment for this
// process, including WPF. Polling avoids a GPU fence and may miss short peaks.
internal sealed class VideoUsage : IDisposable
{
    readonly DispatcherTimer timer=new() { Interval=TimeSpan.FromMilliseconds(100) };
    readonly string path;
    IDXGIAdapter3? adapter;
    ulong peak,last;
    int samples;
    string? unavailable;
    readonly List<string> records=["qpc,request,local_mib,shared_mib,motion_payload_mib"];

    internal VideoUsage(string directory)
    {
        path=Path.Combine(directory,"video.txt");
        timer.Tick+=Poll;
        timer.Start();
    }

    void Poll(object? sender,EventArgs e)
    {
        if(GpuTerrain.Status is not { Active:true,Id:{} id })return;
        try
        {
            adapter??=GpuTerrain.VideoAdapter(id);
            last=adapter.QueryVideoMemoryInfo(0,MemorySegmentGroup.Local).CurrentUsage;
            var shared=adapter.QueryVideoMemoryInfo(0,MemorySegmentGroup.NonLocal).CurrentUsage;
            if(records.Count<16384)records.Add($"{Stopwatch.GetTimestamp()},{RenderTrace.RequestId},{last/1048576d:F3},{shared/1048576d:F3},{GpuTerrain.MotionRenderer.AllocatedBytes/1048576d:F3}");
            peak=Math.Max(peak,last);
            samples++;
        }
        catch(Exception ex)
        {
            unavailable=ex.Message;
            timer.Stop();
        }
    }

    public void Dispose()
    {
        timer.Stop();
        timer.Tick-=Poll;
        adapter?.Dispose();
        File.WriteAllText(path,ToString());
        File.WriteAllLines(Path.ChangeExtension(path,"csv"),records);
    }
    public override string ToString()=>samples>0
        ? $"vram_samples={samples} vram_peak_mib={peak>>20} vram_last_mib={last>>20}"
        : $"vram_unavailable={unavailable??"no-active-adapter"}";
}
