namespace Director;

internal sealed partial class LocalGround
{
    readonly SceneRecords native=new();
    internal bool Preloaded=>native.Ready;
    internal long NativeBytes=>tiles.Sum(t=>16L*(t.Nodes+t.Faces));
    internal int SurfaceOpens=>native.Opens;
    SceneRecords.Reader OpenSource()=>native.Open(path);
    internal void ReleaseNative()=>native.Release();

    IEnumerable<SceneRecords.Record> Channels()
    {
        foreach(var t in tiles)
        {
            yield return new(path,t.Vertices,12*t.Nodes);
            yield return new(path,t.Depth,4*t.Nodes);
            yield return new(path,t.Flags,4*t.Faces);
            yield return new(path,t.Indices,12*t.Faces);
        }
    }
    internal Task<bool> PreloadNative(CancellationToken ct,IProgress<int>? progress=null)=>
        ct.IsCancellationRequested?Task.FromResult(false):Preloaded?Task.FromResult(true):
            Task.Run(()=>native.Load(Channels(),ct,progress));
}
