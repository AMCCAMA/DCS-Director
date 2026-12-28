using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Director;

// Serialize foreground terrain bakes for a map. Only the dispatcher checks
// whether the result still belongs to its camera and accepts partial uploads.
internal sealed class TerrainBuildQueue(Dispatcher ui)
{
    readonly SemaphoreSlim gate=new(1,1);
    internal readonly record struct Request(ProfileKey Key,View Area,int Side,bool Depth,
        Terrain.LightingCache Lighting,bool KeepCity);

    internal async Task<Terrain?> Build(Request request,Terrain? prepared,Terrain? relight,
        Func<bool> current,Action<Terrain>? preview,WpfGeometryResidency? upload,CancellationToken token)
    {
        if(!await SceneWorkers.Enter(gate,token))return null;
        var key=request.Key;
        bool pending=true;
        Terrain? result=null;
        try
        {
            if(token.IsCancellationRequested || !current())return null;
            if(prepared!=null)return result=await Task.Run(()=>prepared.Detailed(token));
            // Do not post a WPF operation per building batch when only the
            // independent renderer will consume the completed city.
            result=await Task.Run(()=>Terrain.BuildVisible(key.Source,request.Area,request.Depth,
                key.Style,key.Houses,request.Side,token,request.Lighting,key.Light,key.Graphics,
                preview==null?null:PostPreview,relight,request.KeepCity,upload==null?null:PostPart));
            return result;
        }
        finally
        {
            pending=false;
            gate.Release();
            upload?.EndUpload(token.IsCancellationRequested?null:result?.BuildingsModel);
        }

        void PostPreview(Terrain quick)
        {
            if(token.IsCancellationRequested)return;
            ui.InvokeAsync(()=>
            {
                if(pending && !token.IsCancellationRequested && current())preview!(quick);
            },DispatcherPriority.Render);
        }
        void PostPart(GeometryModel3D part)
        {
            if(token.IsCancellationRequested)return;
            ui.InvokeAsync(()=>
            {
                if(pending && !token.IsCancellationRequested && current())upload!.StagePart(part);
            },DispatcherPriority.Background);
        }
    }
}
