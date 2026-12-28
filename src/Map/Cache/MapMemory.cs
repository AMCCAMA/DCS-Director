using System.Diagnostics;
using System.Windows.Threading;
namespace Director;

public sealed partial class MapPane
{
    // Keep the frame in the viewport. WPF also owns native copies of the
    // off-camera staging meshes and textures until the staging pins go away.
    long lastTrim,allocatedAtTrim;
    void TrimAfterMotion(CancellationToken token)
    {
        var pending=FinishPending;
        _=Trim();
        async Task Trim()
        {
            try
            {
                if(!await SceneWorkers.Completed(pending.WaitAsync(token)))return;
                if(!await SceneWorkers.Completed(Task.Delay(950,token)))return;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if(token.IsCancellationRequested || navigation || Scene==null || !IsLoaded)return;
                // Do not keep the last city's models pinned outside the
                // viewport once the user has moved to a different area.
                ground.Retain([],prime:false);
                if(!visibilityOptions.HeightSlice)rangeFrames.ReleaseIdleGrids();
                LocalGround.ReleaseProjectionBuffers();
                MapBuffer<int>.Trim();MapBuffer<float>.Trim();MapBuffer<byte>.Trim();
                recentDetail.RemoveAll(d=>d.Bounds!=Scene.Bounds || d.Key!=Key || d.Depth!=Depth);
                cache.Trim(Scene,backdrop);
                if(GC.GetTotalAllocatedBytes()-allocatedAtTrim<384L<<20 ||
                   Stopwatch.GetElapsedTime(lastTrim).TotalSeconds<5)return;
                if(!await SceneWorkers.Completed(Task.Delay(200,token)) || navigation || token.IsCancellationRequested)return;
                lastTrim=Stopwatch.GetTimestamp();
                allocatedAtTrim=GC.GetTotalAllocatedBytes();
                // Return unused LOH segments after a heavy render. Never
                // trim the Windows working set or page out the visible view.
                await Task.Run(()=>
                {
                    GpuTerrain.ReleaseScratch();
                    if(!token.IsCancellationRequested)
                        GC.Collect(GC.MaxGeneration,GCCollectionMode.Aggressive,blocking:true,compacting:true);
                });
            }
            catch(Exception ex){Trace.WriteLine(ex);}
        }
    }
}
