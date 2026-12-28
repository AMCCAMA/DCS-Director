using static System.Math;

namespace Director;

// A resident terrain profile excludes the camera and transient mission layers.
internal readonly record struct ProfileKey(Atlas Source,string Style,bool Houses,bool Ultra,int Revision,
    MapLight Light,SceneProfile Graphics);

// The camera supplies the current footprint, not eviction policy. The
// cache owns all mutations and byte accounting for CPU terrain sheets.
internal sealed class TerrainResidency
{
    internal readonly record struct Focus(Terrain? Front,Terrain? Back,bool Depth,double Width,
        View Peer,SceneProfile PeerGraphics);
    readonly List<(ProfileKey key, Terrain sheet)> resident = [];
    // Leave room for DCS, fine frames and WPF's separate composition cache.
    // Protect the visible sheet ahead of speculative neighbours.
    internal static long Budget
    {
        get
        {
            var memory=GC.GetGCMemoryInfo();
            long available=memory.TotalAvailableMemoryBytes;
            long target=Clamp(available/112,96L<<20,180L<<20);
            // MemoryLoadBytes is a snapshot at the previous GC. Scale
            // gradually; an old high-water mark must not evict every
            // neighbour at once while a new level is still being built.
            if(memory.HighMemoryLoadThresholdBytes>0)
            {
                double ratio=(double)memory.MemoryLoadBytes/memory.HighMemoryLoadThresholdBytes;
                if(ratio>.94)target=(long)(target*Clamp(1-(ratio-.94)*6,.48,1));
            }
            return target;
        }
    }
    internal IReadOnlyList<(ProfileKey key,Terrain sheet)> Sheets=>resident;
    internal long Bytes {get;private set;}
    internal View? Origin {get;set;}
    View? lastSheet,priorSheet;
    internal bool Recent(View v)=>v==lastSheet || v==priorSheet;

    void Remove(int index)
    {
        Bytes-=resident[index].sheet.CacheBytes;
        resident.RemoveAt(index);
    }

    internal void Clear()
    {
        lastSheet=priorSheet=Origin=null;
        resident.Clear();
        Bytes=0;
    }

    internal void Trim(Terrain front,Terrain? back)
    {
        for(int i=resident.Count-1;i>=0;i--)
        {
            var sheet=resident[i].sheet;
            if(ReferenceEquals(sheet,front) || ReferenceEquals(sheet,back) ||
                sheet.Prepared && sheet.Texture.PixelWidth<=1025)continue;
            Remove(i);
        }
    }

    internal void InvalidateFailedAdapter(string? adapter,Action<ProfileKey,View> invalidateDetail)
    {
        for(int i=resident.Count-1;i>=0;i--)
        {
            var (key,sheet)=resident[i];
            if(!key.Graphics.Gpu || key.Graphics.Adapter!=adapter || sheet.Accelerated)continue;
            Remove(i);
            invalidateDetail(key,sheet.Bounds);
        }
    }

    internal Terrain? ForRelighting(ProfileKey key,View area,int side)=>resident.FirstOrDefault(pair=>
        pair.key with {Light=key.Light}==key && pair.sheet.Light!=key.Light &&
        pair.sheet.Bounds==area && pair.sheet.Texture.PixelWidth==side && pair.sheet.Model!=null &&
        !pair.sheet.Prepared && pair.sheet.Data.Local!=null).sheet;

    internal void Remember(ProfileKey key,Terrain sheet,bool prediction,Focus focus)
    {
        for (int i = resident.Count - 1; i >= 0; i--)
        {
            var (k, t) = resident[i];
            if (k.Source != key.Source || k.Revision != key.Revision ||
                k == key && t.Bounds == sheet.Bounds && (sheet.Model != null || t.Model == null))
            {
                Remove(i);
            }
        }
        resident.Insert(0, (key, sheet)); Bytes += sheet.CacheBytes;
        long limit=Budget;
        while (resident.Count > 4 || Bytes > limit && resident.Count > 1)
        {
            int drop=-1;
            double worst=double.NegativeInfinity;
            double width=focus.Width;
            for(int i=prediction?0:1;i<resident.Count;i++)
            {
                var (other,t)=resident[i];
                if(ReferenceEquals(t,focus.Front) || ReferenceEquals(t,focus.Back))continue;
                var v=t.Bounds;
                double off=Max(Abs(v.X(focus.Peer.Center)),Abs(v.Y(focus.Peer.Center)))/width;
                double zoom=Abs(Log2(v.Width/width));
                // Protect the two most recent input levels; speculative
                // completions must not evict the scale the user will undo to.
                double priority=v==lastSheet || v==Origin ? -2 :
                    v==priorSheet ? (zoom<1.06 && off<.66 ? -2 : -.35) : 0;
                // During one drag, favour the last fully built district over
                // another speculative neighbour of the same scale. A reversal
                // then needs neither a city bake nor another material upload.
                if(prediction && v==lastSheet && key==other && focus.Depth &&
                   !t.Prepared && t.CityCount>0 && zoom<1)priority-=3.9;
                // Distant previews arrive after the near neighbours. Recency
                // alone would drop a complete two-notch neighbour in favour
                // of an unfinished, more remote sheet on a dense city.
                if(v==focus.Peer && other.Style==key.Style && other.Houses==key.Houses && other.Light==key.Light &&
                    other.Graphics==focus.PeerGraphics && (focus.Depth || t.Model!=null))
                    priority-=2;
                double score=Min(3,zoom)+Min(3,off)*1.3+i*.08+priority+
                    (other!=key?2:0)+(focus.Depth&&t.Model==null?2:0)+(focus.Depth&&t.Prepared?.78:0);
                if(score>worst){drop=i;worst=score;}
            }
            if(drop<0)break;
            Remove(drop);
        }
    }
    internal void Touch(Terrain t,bool depth)
    {
        if (depth && t.Bounds != lastSheet)
        {
            priorSheet=lastSheet;
            lastSheet=t.Bounds;
        }
        int index = resident.FindIndex(x => ReferenceEquals(x.sheet, t));
        if (index <= 0) return;
        var entry = resident[index]; resident.RemoveAt(index); resident.Insert(0, entry);
    }
}
