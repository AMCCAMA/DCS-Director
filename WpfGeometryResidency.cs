using System.Diagnostics;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace Director;

// UI thread only. The hidden visual keeps nearby frozen geometry on WPF's
// composition channel. It must stay beyond the far plane and contain no lights.
internal sealed class WpfGeometryResidency
{
    readonly Model3DGroup pool=new();
    readonly int fullMeshLimit;
    readonly Dictionary<Model3DGroup,Upload> staging=new(ReferenceEqualityComparer.Instance);
    Model3DGroup? incoming;
    bool enabled=true;

    internal ModelVisual3D Visual {get;}
    internal Action? CityStaged {get;set;}
    internal bool Enabled
    {
        get=>enabled;
        set
        {
            if(enabled==value)return;
            enabled=value;
            if(!enabled)Clear();
        }
    }

    internal WpfGeometryResidency(int fullMeshLimit)
    {
        this.fullMeshLimit=fullMeshLimit;
        var far=new Matrix3D();
        far.Scale(new(1e-7,1e-7,1e-7));
        far.Translate(new(0,0,-10000));
        Visual=new ModelVisual3D {Content=pool,Transform=new MatrixTransform3D(far)};
    }

    internal bool CityReady(Terrain scene)=>scene.BuildingsModel is {} city && pool.Children.Contains(city);
    internal bool Staging(Terrain scene)=>scene.BuildingsModel is {} city && staging.ContainsKey(city);

    // Early parts arrive during one serialized foreground bake. Until that
    // bake ends the incomplete group has no corresponding resident sheet.
    internal void StagePart(GeometryModel3D part)
    {
        if(!enabled)return;
        if(incoming==null)pool.Children.Add(incoming=new Model3DGroup());
        incoming.Children.Add(part);
    }

    internal void EndUpload(Model3DGroup? city)
    {
        if(incoming is not {} batch)return;
        incoming=null;
        if(!Start(city,batch))pool.Children.Remove(batch);
    }

    sealed class Upload(Model3DGroup? early)
    {
        internal readonly Model3DGroup Batch=early??new Model3DGroup();
        internal readonly HashSet<Model3D>? Seen=early==null?null:
            new HashSet<Model3D>(early.Children,ReferenceEqualityComparer.Instance);
        internal int Index;
        internal DispatcherOperation? Next;
        internal void Cancel()
        {
            var operation=Next;
            Next=null;
            operation?.Abort();
        }
    }

    internal void Stage(Model3DGroup? city)=>Start(city,null);

    bool Start(Model3DGroup? city,Model3DGroup? early)
    {
        if(!enabled || Visual.Dispatcher.HasShutdownStarted || city is not {Children.Count:>0} ||
            pool.Children.Contains(city) || staging.ContainsKey(city))return false;
        var upload=new Upload(early);
        staging.Add(city,upload);
        if(early==null)pool.Children.Add(upload.Batch);
        Queue(city,upload);
        return true;
    }

    void Queue(Model3DGroup city,Upload upload)
    {
        upload.Next=Visual.Dispatcher.BeginInvoke(DispatcherPriority.Background,
            new Action(()=>Advance(city,upload)));
    }

    // Issue at most one short slice per dispatcher operation. Identity matters
    // when a cancelled city has already been requested again.
    void Advance(Model3DGroup city,Upload upload)
    {
        if(!staging.TryGetValue(city,out var current) || !ReferenceEquals(upload,current))return;
        upload.Next=null;
        long start=Stopwatch.GetTimestamp();
        while(upload.Index<city.Children.Count)
        {
            var part=city.Children[upload.Index++];
            if(upload.Seen==null || upload.Seen.Add(part))upload.Batch.Children.Add(part);
            if(Stopwatch.GetElapsedTime(start).TotalMilliseconds>=2)break;
        }
        if(upload.Index<city.Children.Count)
        {
            Queue(city,upload);
            return;
        }
        if(!pool.Children.Contains(city))pool.Children.Add(city);
        staging.Remove(city);
        pool.Children.Remove(upload.Batch);
        CityStaged?.Invoke();
    }

    // Keep the parts already bound by either viewport alive until the next
    // residency trim. Reversing direction can reuse the same frozen meshes.
    internal void Pin(Terrain scene)
    {
        if (!enabled || (scene.MovingModel ?? scene.Model) is not Model3DGroup g) return;
        foreach (var part in g.Children)
            if (part is not Light && !pool.Children.Contains(part)) pool.Children.Add(part);
    }
    internal bool Uploaded(Terrain scene) => scene.Model is Model3DGroup {Children.Count:>0} group && pool.Children.Contains(group.Children[0]);
    internal void Retain(IEnumerable<Terrain> sheets, Terrain? active = null, bool prime = true,
        IEnumerable<Terrain>? residents = null)
    {
        if (!enabled) return;
        HashSet<Model3D> keep = new(ReferenceEqualityComparer.Instance);
        // Otherwise each short drag drops the full mesh from the compositor
        // and uploads hundreds of thousands of triangles on pointer release.
        if (active?.MovingModel != null && active.Model is Model3DGroup {Children.Count:>0} current)
            keep.Add(current.Children[0]);
        if (incoming != null) keep.Add(incoming);
        int full = 0;
        bool warmFull = prime;
        foreach (var t in sheets)
        {
            if ((t.MovingModel ?? t.Model) is not Model3DGroup g) continue;
            if (prime && !ReferenceEquals(t,active)) Stage(t.BuildingsModel);
            bool pending = Staging(t);
            if (pending) keep.Add(staging[t.BuildingsModel!].Batch);
            // Preserve existing uploads. At idle admit at most one new
            // full terrain mesh per pass, never alongside its pending city.
            if (t.MovingModel != null && full++ < fullMeshLimit && t.Model is Model3DGroup {Children.Count:>0} complete &&
                (warmFull && !pending || pool.Children.Contains(complete.Children[0])))
            {
                if (!pool.Children.Contains(complete.Children[0])) warmFull = false;
                keep.Add(complete.Children[0]);
            }
            foreach (var part in g.Children)
                if (part is not Light && (prime && !pending || ReferenceEquals(t,active) || pool.Children.Contains(part)))
                    keep.Add(part);
        }
        // The bounded resident list can outlive the nearest terrain
        // meshes. Keep its already-uploaded city batches until eviction so
        // reversing a wheel burst never has to send them all again at once.
        if (residents != null)
            foreach (var t in residents)
            {
                if (t.BuildingsModel is not { } city) continue;
                if (pool.Children.Contains(city)) keep.Add(city);
                if (staging.TryGetValue(city, out var upload)) keep.Add(upload.Batch);
            }
        foreach (var (city,upload) in staging.ToArray())
        {
            if (keep.Contains(upload.Batch)) continue;
            staging.Remove(city);
            upload.Cancel();
        }
        for (int i = pool.Children.Count - 1; i >= 0; i--)
            if (!keep.Remove(pool.Children[i])) pool.Children.RemoveAt(i);
        foreach (var part in keep) pool.Children.Add(part);
    }

    internal void Clear()
    {
        incoming=null;
        foreach(var upload in staging.Values)upload.Cancel();
        staging.Clear();
        pool.Children.Clear();
    }
}
