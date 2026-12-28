namespace Director;

// One owner per render device. Both layers borrow entries until the next
// Prepare, so promoting an overview never invalidates a neighbour. Weak keys
// let the CPU tile cache release frozen meshes and bitmaps independently.
internal sealed class MaterialResidency(long dedicated) : IDisposable
{
    sealed class Entry(object key,long bytes,bool overview,IDisposable resource,long stamp)
    {
        internal readonly WeakReference<object> Key=new(key);
        internal readonly long Bytes=bytes;
        internal readonly IDisposable Resource=resource;
        internal readonly bool Prefer=overview && bytes<=16L<<20;
        internal long Used=stamp,BackdropUntil;
    }

    const int MaxIdle=16,HoldMilliseconds=1800;
    const long LargeTexture=64L<<20,Neighbour=24L<<20;
    readonly List<Entry> entries=new(MaxIdle+4);
    long frame,largeFrame,holdUntil,reserve;
    internal long Bytes {get;private set;}
    internal int TrimDelay=>reserve==0 || Bytes<=SceneTile.Budget ? -1 :
        (int)Math.Max(0,holdUntil-Environment.TickCount64);

    // Invoked on the render thread even when there are no more gestures.
    // Active resources still belong to the last pair of material bindings.
    internal void TrimIdle()
    {
        reserve=0;
        long before=Bytes;
        Evict(SceneTile.Budget-Bytes,0);
        RenderCounters.Add("material.idleReleasedBytes",before-Bytes);
    }

    internal void Prepare(SceneTile front,SceneTile? back)
    {
        // Reserve the visible footprint before either layer uploads. An
        // oversized active set may render but cannot retain spare buffers.
        frame++;
        var city=front.City;
        var bridges=front.Bridges;
        var farCity=back?.City;
        var farBridges=back?.Bridges;
        long required=front.Payload+front.StructureBytes+32;
        if(back!=null)
        {
            if(!ReferenceEquals(front.Mesh,back.Mesh))required+=back.MeshBytes;
            if(!ReferenceEquals(front.Texture,back.Texture))required+=back.TextureBytes;
            if(farCity!=null && farCity!=city)required+=farCity.Bytes;
            if(farBridges!=null && farBridges!=bridges)required+=farBridges.Bytes;
        }
        // A 4095² navigation texture alone takes 85 MiB including mips.
        // If its active set overflows the normal budget, a quick reversal
        // would re-upload that texture on every foreground/backdrop switch.
        long now=Environment.TickCount64;
        if(now>=holdUntil)reserve=0;
        if(dedicated>=4L<<30)
        {
            if(required>SceneTile.Budget && (front.TextureBytes>=LargeTexture || back?.TextureBytes>=LargeTexture))
            {
                largeFrame=frame;
                holdUntil=now+HoldMilliseconds;
                reserve=front.StructureBytes>=8L<<20 ? 64L<<20 : 48L<<20;
            }
            else if(reserve<=Neighbour && front.TextureBytes>=16L<<20)
            {
                // One adjacent 2049² texture with mips for a reverse pan.
                reserve=Neighbour;
                holdUntil=now+HoldMilliseconds;
            }
        }
        long remaining=Math.Max(0,SceneTile.Budget+reserve-required);
        if(remaining==0)RenderCounters.Count("material.full");
        int idle=0;
        for(int i=entries.Count-1;i>=0;i--)
        {
            var entry=entries[i];
            if(!entry.Key.TryGetTarget(out var key)){Remove(i);continue;}
            bool behind=ReferenceEquals(key,back?.Mesh) || ReferenceEquals(key,back?.Texture) ||
                ReferenceEquals(key,farCity) || ReferenceEquals(key,farBridges);
            if(behind)ProtectBackdrop(entry);
            if(behind || ReferenceEquals(key,front.Mesh) || ReferenceEquals(key,front.Texture) ||
               ReferenceEquals(key,city) || ReferenceEquals(key,bridges))
                entry.Used=frame;
            else
            {
                remaining-=entry.Bytes;
                idle++;
            }
        }
        Evict(remaining,idle);
    }

    void ProtectBackdrop(Entry entry)
    {
        if(reserve>Neighbour && entry.Bytes<=Neighbour)entry.BackdropUntil=holdUntil;
    }

    int Priority(Entry entry,long now)
    {
        if(entry.Prefer || reserve>Neighbour && entry.BackdropUntil>now)return 2;
        return reserve>Neighbour && entry.Used==largeFrame ? 1 : 0;
    }

    void Evict(long remaining,int idle)
    {
        if(remaining>=0 && idle<=MaxIdle)return;
        long now=Environment.TickCount64;
        while(remaining<0 || idle>MaxIdle)
        {
            int oldest=-1,lowest=int.MaxValue;
            for(int i=0;i<entries.Count;i++)
            {
                var e=entries[i];
                if(e.Used==frame)continue;
                if(reserve<=Neighbour && e.Bytes>=LargeTexture){oldest=i;break;}
                int rank=Priority(e,now);
                if(rank<lowest || rank==lowest && e.Used<entries[oldest].Used)
                    (oldest,lowest)=(i,rank);
            }
            if(oldest<0)break;
            RenderCounters.Count("material.evictions");
            RenderCounters.Add("material.evictedBytes",entries[oldest].Bytes);
            remaining+=entries[oldest].Bytes;
            Remove(oldest);
            idle--;
        }
    }

    internal T? Find<T>(object key) where T:class,IDisposable
    {
        foreach(var entry in entries)
            if(entry.Key.TryGetTarget(out var source) && ReferenceEquals(source,key))return (T)entry.Resource;
        return null;
    }
    internal T Store<T>(object key,long bytes,bool overview,T resource,bool behind) where T:class,IDisposable
    {
        var entry=new Entry(key,bytes,overview,resource,frame);
        if(behind)ProtectBackdrop(entry);
        entries.Add(entry);
        Bytes+=bytes;
        return resource;
    }
    void Remove(int index)
    {
        var entry=entries[index];
        entries.RemoveAt(index);
        Bytes-=entry.Bytes;
        entry.Resource.Dispose();
    }
    public void Dispose()
    {
        while(entries.Count>0)Remove(entries.Count-1);
    }
}
