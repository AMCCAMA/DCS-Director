namespace Director;

// Both workspaces share one bounded atlas cache. The map pane owns which
// atlas is visible. A completed load by itself must never change the camera.
internal sealed class AtlasCache
{
    const int Capacity=3;
    readonly Dictionary<string,Task<Atlas>> entries=new(StringComparer.Ordinal);
    readonly LinkedList<string> recent=new();
    readonly Func<string,Task<Atlas>> open;
    int generation;

    internal AtlasCache():this(name=>Task.Run(()=>new Atlas(name))) {}
    internal AtlasCache(Func<string,Task<Atlas>> openAtlas)=>open=openAtlas;

    // Operations and continuations are serialized on the UI dispatcher.
    // An in-flight lookup is shared. Failed tasks are never cached.
    internal async Task<Atlas> Load(string name)
    {
        while(true)
        {
            int requested=generation;
            if(!entries.TryGetValue(name,out var task))
            {
                task=open(name);
                entries.Add(name,task);
            }
            recent.Remove(name);
            recent.AddFirst(name);
            if(recent.Count>Capacity)
            {
                entries.Remove(recent.Last!.Value);
                recent.RemoveLast();
            }
            try
            {
                var atlas=await task;
                if(requested==generation)return atlas;
            }
            catch
            {
                if(entries.GetValueOrDefault(name)==task)
                {
                    entries.Remove(name);
                    recent.Remove(name);
                }
                if(requested==generation)throw;
            }
            // DCS directory changed during construction. Resolve again from
            // the new root, even if the previous directory returned an error.
        }
    }

    internal void Clear()
    {
        generation++;
        entries.Clear();
        recent.Clear();
    }
}
