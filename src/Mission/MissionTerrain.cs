namespace Director;

public partial class Main
{
    CancellationTokenSource? theatreLoad;
    async Task PrepareTheatre(CancellationTokenSource owner)
    {
        var atlas=Map.Atlas!;
        var ground=atlas.Ground!;
        theatreLoad=owner;
        TheatreName.Text=Ui.T("预载战区地表")+"  ·  "+atlas.Region;
        TheatreSkip.Content=Ui.T("跳过等待");
        TheatreProgress.IsIndeterminate=false;
        TheatreProgress.Value=0;
        TheatreLoading.Visibility=Visibility.Visible;
        TheatreSkip.Focus();
        var ct=owner.Token;
        var total=ground.NativeBytes;
        bool reading=true;
        void Update(int percent)
        {
            if(!reading || theatreLoad!=owner)return;
            TheatreProgress.Value=percent;
            TheatreStage.Text=$"{percent}%   ·   {total/1048576d:N0} MiB";
        }
        Update(0);
        try
        {
            if(!await ground.PreloadNative(ct,new Progress<int>(Update)) || ct.IsCancellationRequested)return;
            reading=false;
            TheatreProgress.IsIndeterminate=true;
            TheatreStage.Text=Ui.T("正在准备战区全景和地表索引…");
            if(atlas.Panorama is {} chart)await SceneWorkers.Completed(chart.WaitAsync(ct));
            if(!await SceneWorkers.Completed(atlas.Roads.WaitAsync(ct)) || ct.IsCancellationRequested)return;
            TheatreStage.Text=Ui.T("正在预载道路、桥梁和建筑…");
            await Task.Run(()=>
            {
                var roads=atlas.Roads.Result;
                if(roads!=null)roads.Records.Load(roads.Sources(),ct);
                if(!ct.IsCancellationRequested && atlas.Places.City is {} city)
                    city.Records.Load(city.Sources(),ct);
            });
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or AggregateException or OverflowException)
        {
            System.Diagnostics.Trace.WriteLine(ex);
        }
        finally {reading=false;}
    }
}

public sealed partial class MapPane
{
    internal async Task WaitForMissionView(CancellationToken token)
    {
        // Refresh publishes both the current material and the zoom pyramid.
        // Capture these jobs after the refresh, not at the start of the import.
        while(!token.IsCancellationRequested)
        {
            var visible=Pending;
            if(!await SceneWorkers.Completed(visible.WaitAsync(token)))return;
            var previews=PreviewPending;
            if(!await SceneWorkers.Completed(Task.WhenAll(previews,FinishPending).WaitAsync(token)))return;
            if(visible==Pending && previews==PreviewPending)return;
        }
    }
}
