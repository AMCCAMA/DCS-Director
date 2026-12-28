using System.Windows.Threading;
namespace Director;

// A manual, local review session. The regular executable keeps its normal
// single-instance, saved graphics settings and host-discovery behaviour.
internal static class RendererPreview
{
    internal static async Task Run(Main window,string[] args)
    {
        if(!window.IsVisible)return;
        var closed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.Closed+=(_,_)=>closed.TrySetResult();
        var map=window.Map;
        await window.CameraQuiet();
        if(args.Contains("--preview-smoke") && !closed.Task.IsCompleted)
        {
            var cursor=new Point(map.ActualWidth*.5,map.ActualHeight*.5);
            map.WheelAt(cursor,120);
            await window.CameraQuiet();
            map.DragFrom(map.Area,new Vector(88,26),map.Yaw,map.Pitch,false);
            await map.PresentationPending.WaitAsync(TimeSpan.FromSeconds(3));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Directory.CreateDirectory(args[1]);
            File.WriteAllText(Path.Combine(args[1],"preview.txt"),
                $"visible={window.IsVisible} depth={map.Depth} shared={map.SharedVisible} loaded={map.Scene!=null} savedSettings={SceneSettings.SavePreferences}");
            if(!window.IsVisible || map.Scene==null || SceneSettings.SavePreferences)
                throw new InvalidDataException("Preview startup did not complete");
            window.Close();
        }
        await closed.Task;
    }
}

internal sealed partial record ReviewCommand(bool StartWorkspace, Func<Main, Task> Run)
{
    internal static ReviewCommand? Resolve(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--map-preview")
            return new(true, window => RendererPreview.Run(window, args));
        ReviewCommand? command = null;
        ResolveLocal(args, ref command);
        return command;
    }

    static partial void ResolveLocal(string[] args, ref ReviewCommand? command);
}

public sealed partial class MapPane
{
    internal bool SharedVisible => ground.SharedVisible;

    // RenderTargetBitmap also reads hidden surfaces. Wait for outstanding GPU
    // writes without requesting any new terrain or range computation.
    internal async Task WaitForCapture()
    {
        if (ground.WhenImagesIdle.IsCompleted) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        while (ground.WhenImagesIdle is { IsCompleted: false } busy)
            await busy.WaitAsync(deadline.Token);
    }
}

public partial class Main
{
    internal async Task CameraQuiet()
    {
        for (int i = 0; i < 4; i++)
        {
            UpdateLayout();
            var task = Map.Pending;
            await task;
            await Map.FinishPending;
            await Map.PresentationPending;
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Map.RangePending;
            await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            if (Map.Pending == task && Map.FinishPending.IsCompleted && Map.PresentationPending.IsCompleted && Map.RangePending.IsCompleted) break;
        }
        if (Map.FinishError != null || Map.Scene == null) throw new IOException(Map.FinishError ?? Status.Text);
        UpdateLayout();
        await Map.WaitForCapture();
    }
}
