using System.Diagnostics;

namespace Director;

// DCS sampling is independent of camera presentation and local tile baking.
// The caller owns cancellation and decides when to publish a new local view.
internal sealed class TerrainSurvey(Atlas atlas,Server server,View view,Action<string>? info)
{
    internal async Task<string?> Collect(Func<Task> redraw,CancellationToken token)
    {
        var session=server.Current?.Session;
        var tiles=atlas.DetailedTiles(view.Center,Math.Ceiling(view.Width)).ToList();
        var watch=Stopwatch.StartNew();
        for(int i=0;i<tiles.Count;i++)
        {
            if(token.IsCancellationRequested)return null;
            CheckSession();
            var tile=tiles[i];
            info?.Invoke(Ui.F($"DCS 精采   {i+1} / {tiles.Count}   ·   目标间距 {tile.width/384d:0.##} m   ·   已用 {watch.Elapsed.TotalSeconds:0} 秒"));
            var part=await server.Sample(atlas.Region,tile.at,tile.width,token);
            CheckSession();
            atlas.Save(part);
            if((i==0 || (i+1)%10==0) && i+1<tiles.Count)await redraw();
        }
        await redraw();
        if(token.IsCancellationRequested)return null;
        return tiles.Count==0 ? Ui.T("该视野已有精采缓存，已直接复用") :
            Ui.F($"精采完成 · 已缓存 {tiles.Count} 块 DCS 地形 · 耗时 {watch.Elapsed.TotalSeconds:0.0} 秒");

        void CheckSession()
        {
            if(server.Current is not {} state || session!=state.Session || state.Theatre!=atlas.Region)
                throw new IOException(Ui.T("任务已更改，精采停止"));
        }
    }

    internal static bool Needed(Server? server,Atlas atlas,Terrain? visible,bool depth,bool refresh)=>
        refresh || depth && server is {Remote:false} && server.Current?.Theatre==atlas.Region && visible?.Data.Local==null;

    internal async Task<bool> Refine(Terrain visible,bool ultra,bool refresh,CancellationToken token)
    {
        var size=view.Width;
        if(server.Current?.Theatre!=atlas.Region)
            throw new InvalidOperationException(Ui.T("请先连接运行相同地图的 DCS 主机"));
        if(size>360000)throw new InvalidOperationException(Ui.T("请放大地图至采样范围小于 360 公里"));
        if(!refresh)
        {
            if(visible.Coarsest>0 && visible.Coarsest<=size/(ultra?710:380) && !visible.Overview)return false;
            if(!ultra && visible.Data.Dcs.Any(s=>s.Covers(view.Center,size-1) && s.Step<=size/380))return false;
        }
        if(!await SceneWorkers.Completed(Task.Delay(360,token)) || token.IsCancellationRequested)return false;
        info?.Invoke(visible.DisplaySource+Ui.T("  ·  正在读取 DCS 地形…"));
        await atlas.Refine(server,view.Center,(int)size,ultra,token,refresh);
        return !token.IsCancellationRequested;
    }
}
