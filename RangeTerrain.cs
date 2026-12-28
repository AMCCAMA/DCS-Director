using static System.Math;
using static Director.RangeRenderer;
namespace Director;

// A site always uses the same geographic lattices, even on a theatre overview.
// Keep the finest data near the source: an error there changes the entire ray.
internal readonly record struct SightSurface(Elevation Near,Elevation? Middle=null,Elevation? Far=null)
{
    public static implicit operator SightSurface(Elevation data)=>new(data);
    internal double Height(Geo p)=>Sample(p.Lat,p.Lon,Nav.MercY(p.Lat),out _);
    internal double Sample(double lat,double lon,double merc,out double step)
    {
        static bool Covers(Elevation data,double lat,double lon) =>
            data.Region is {} b && Abs(lat-b.Center.Lat)*Nav.M<=b.Width*.5 &&
            Abs(lon-b.Center.Lon)*Nav.XScale(b.Center.Lat)<=b.Width*.5;
        var field=Middle==null || Covers(Near,lat,lon) ? Near :
            Far==null || Covers(Middle,lat,lon) ? Middle : Far;
        return field.Sample(lat,lon,merc,out step);
    }
}

// Convert the geographic position once for a local sample. Mercator is only
// needed for off-grid fallback rasters. Keep survey precedence and holes.
internal readonly struct SightSampler(SightSurface surface)
{
    readonly Lattice near=new(surface.Near),middle=new(surface.Middle),far=new(surface.Far);
    readonly struct Lattice(Elevation? data)
    {
        readonly GroundField? grid=data?.Dcs.Length==0?data.Local:null;
        readonly View? bounds=data?.Region;
        readonly double scale=Nav.XScale(data?.Region?.Center.Lat??0);
        internal bool Try(double lat,double lon,out double h,out double step)
        {
            h=step=0;
            if(bounds==null || grid==null)return false;
            int n=grid.W-1;
            double x=((lon-bounds.Center.Lon)*scale/bounds.Width+.5)*n;
            double y=((bounds.Center.Lat-lat)*Nav.M/bounds.Width+.5)*n;
            if(x<0 || x>n || y<0 || y>n)return false;
            if((grid.Types[(int)Round(y)*grid.W+(int)Round(x)]&15)!=0)
            {
                step=grid.Spacing;
                h=HeightFilter.Lattice(grid.Heights,grid.W,x,y);
            }
            return true;
        }
    }
    internal double Sample(double lat,double lon,out double step)
    {
        if(near.Try(lat,lon,out double h,out step))return h;
        if(surface.Near.Local!=null && surface.Near.Dcs.Length==0 && surface.Middle!=null)
        {
            if(middle.Try(lat,lon,out h,out step))return h;
            if(surface.Middle.Local!=null && surface.Middle.Dcs.Length==0 && far.Try(lat,lon,out h,out step))return h;
        }
        return surface.Sample(lat,lon,Nav.MercY(lat),out step);
    }
}

internal sealed class RangeTerrain(Atlas atlas)
{
    internal readonly int Revision=atlas.Revision;
    internal bool Current(Atlas? source)=>source==atlas && Revision==atlas.Revision;
    readonly List<(View Bounds,Elevation Data,long Size)> tiles=[];
    readonly HashSet<View> loading=[];
    static readonly int readers=SceneWorkers.Logical>=12 && SceneWorkers.Memory>=12L<<30?2:1;
    // Only immutable world geometry is retained. Filters, colours, camera
    // bitmaps and live-session identifiers never enter this cache.
    readonly Dictionary<RangeKey,(RangeVolume Volume,long Stamp)> volumes=[];
    const int maxVolumes=160;
    long stamp;
    internal RangeVolume? CachedVolume(RangeKey key)
    {
        lock(volumes)return volumes.TryGetValue(key,out var hit)?hit.Volume:null;
    }
    internal RangeVolume? Volume(RangeKey key,bool stationary,bool parallel,CancellationToken ct)
    {
        if(stationary)lock(volumes)
        {
            if(volumes.TryGetValue(key,out var hit))
            {
                volumes[key]=(hit.Volume,++stamp);
                return hit.Volume;
            }
        }
        if(For(key.At,key.Radius,ct) is not {} data)return null;
        var volume=RangeVolume.Build(data,key with {Altitude=key.HeightOn(data)},ct,parallel);
        if(ct.IsCancellationRequested)return null;
        if(stationary)lock(volumes)
        {
            volumes[key]=(volume,++stamp);
            if(volumes.Count>maxVolumes)volumes.Remove(volumes.MinBy(p=>p.Value.Stamp).Key);
        }
        return volume;
    }
    const long budget=192L<<20;
    long bytes;
    internal void ReleaseGrids()
    {
        lock(tiles){tiles.Clear();bytes=0;}
        atlas.Ground?.ReleaseRangeBuffers();
    }
    // Adjacent cells overlap. An emitter can move inside its cell without a
    // terrain read on each telemetry tick. No camera state enters this key.
    static View Cell(Geo at,double width)
    {
        double step=Min(32768,width*.48);
        double lat=Round(at.Lat*Nav.M/step)*step/Nav.M;
        double scale=Nav.XScale(lat);
        return new(new(lat,Round(at.Lon*scale/step)*step/scale),width);
    }
    internal static View NearCell(Geo at)=>Cell(at,16384);
    // A null result cancels the whole request. Never substitute a camera
    // surface or a partially loaded set of rings for a cancelled read.
    internal SightSurface? For(Geo at,double radius,CancellationToken ct,bool cachedOnly=false)
    {
        Elevation? Tile(View bounds)
        {
            if(!cachedOnly)return Read(bounds,ct);
            lock(tiles)return tiles.Find(t=>t.Bounds==bounds).Data;
        }
        bool Covers(View b)=>Abs(b.X(at))+radius*Nav.XScale(b.Center.Lat)/Nav.XScale(at.Lat)<b.Width*.5 &&
                Abs(b.Y(at))+radius<b.Width*.5;
        var inner=NearCell(at);
        if(Covers(inner))
        {
            if(Tile(inner) is not {} local)return null;
            return new SightSurface(local);
        }
        var mid=Cell(at,65536);
        // Beyond the local terrain, use the installed theatre grid. Keep a
        // margin for the longitude scale difference at the cell boundary.
        double span=131072;
        while(span<radius*2.1+32768)span*=2;
        var outer=Covers(mid)?null:Cell(at,span);
        Elevation? near=null,middle=null,far=null;
        void ReadOuter()
        {
            middle=Tile(mid);
            if(middle!=null && outer!=null)far=Tile(outer);
        }
        bool cold;
        lock(tiles)cold=!cachedOnly && readers>1 && !loading.Contains(inner) && !tiles.Any(t=>t.Bounds==inner);
        if(cold)Parallel.Invoke(()=>near=Tile(inner),ReadOuter);
        else {near=Tile(inner);ReadOuter();}
        if(near==null || middle==null || outer!=null && far==null)return null;
        return new SightSurface(near,middle,far);
    }

    // Hold the lock only to claim a tile or publish its completed data.
    // Readers of the same tile share the work. A cancelled owner leaves
    // the tile available for a newer request to retry.
    Elevation? Read(View bounds,CancellationToken ct)
    {
        if(ct.IsCancellationRequested)return null;
        lock(tiles)
        {
            while(true)
            {
                if(ct.IsCancellationRequested)return null;
                int index=tiles.FindIndex(t=>t.Bounds==bounds);
                if(index>=0)
                {
                    var hit=tiles[index];
                    if(index>0){tiles.RemoveAt(index);tiles.Insert(0,hit);}
                    return hit.Data;
                }
                if(loading.Count<readers && loading.Add(bounds))break;
                Monitor.Wait(tiles,12);
            }
        }
        try
        {
            using var read=RenderTrace.Measure("range.ground");
            GroundField? field=null;
            if(atlas.Ground is {} ground)
            {
                try
                {
                    if(bounds.Width>65536)
                    {
                        var warm=ground.Warm().WaitAsync(ct);
                        if(!SceneWorkers.Completed(warm).GetAwaiter().GetResult() || ct.IsCancellationRequested)return null;
                        if(warm.Result!=null)field=ground.Overview(bounds,2049,ct);
                    }
                    else
                    {
                        var pending=ground.Read(bounds,2049,ct,true,heightsOnly:true);
                        if(!SceneWorkers.Completed(pending).GetAwaiter().GetResult() || ct.IsCancellationRequested)return null;
                        field=pending.Result;
                    }
                }
                catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
                { System.Diagnostics.Trace.WriteLine(ex); }
            }
            if(ct.IsCancellationRequested)return null;
            var data=atlas.Slice(bounds.Center,bounds.Width,field?.Spacing??double.PositiveInfinity);
            if(ct.IsCancellationRequested)return null;
            if(field!=null){field.Shore=null;field.Zones=null;}
            data.Local=field;data.Region=bounds;
            long size=1024+(field?.Heights.Length??0)*5L+data.Dcs.Sum(s=>4L*s.Values.Length);
            lock(tiles)
            {
                if(ct.IsCancellationRequested)return null;
                tiles.Insert(0,(bounds,data,size));bytes+=size;
                while(bytes>budget && tiles.Count>1)
                {
                    bytes-=tiles[^1].Size;tiles.RemoveAt(tiles.Count-1);
                }
            }
            return data;
        }
        finally
        {
            lock(tiles){loading.Remove(bounds);Monitor.PulseAll(tiles);}
        }
    }
}
