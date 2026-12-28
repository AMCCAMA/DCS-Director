using System.Runtime.CompilerServices;
using static System.Math;

namespace Director;

internal sealed partial class LocalGround
{
    const int BandRows = 96;
    // One shared pool for terrain reads and a separate pool per active
    // range analysis. Each retains at most 32 MiB of idle arrays. The
    // 16 MiB batch estimate does not bound active or oversized blocks.
    static readonly ProjectionBuffers ordinary = new(SceneWorkers.Memory>=16L<<30);
    internal static void ReleaseProjectionBuffers()=>ordinary.Clear();
    internal static string ProjectionBufferReport=>ordinary.Report("terrainBuffers");
    readonly ProjectionBuffers rangeBuffers = new(!RendererOptions.DisableRangeReuse);
    internal string RangeBufferReport => rangeBuffers.Report("rangeBuffers");
    internal long RangeBufferHits => rangeBuffers.Hits;
    internal void ReleaseRangeBuffers() => rangeBuffers.Clear();

    sealed class ProjectionBuffers(bool reuse)
    {
        const int Limit = 32 << 20;
        readonly List<Array> idle = [];
        int retained;
        long hits, misses, reusedBytes, allocatedBytes;
        internal long Hits { get { lock(idle)return hits; } }

        // Fetch overwrites every active source element, and ProjectBlock
        // initializes all vertices before IndexRows. A cancelled block is
        // never drawn. No height fields or published geometry enter this pool.
        internal T[] Rent<T>(int count) where T : unmanaged
        {
            if (!reuse) return MapScratch<T>.Pool.Rent(count);
            lock (idle)
            {
                int best = -1, maxLength = count + count / 2;
                for (int i = idle.Count - 1; i >= 0; i--)
                {
                    if (idle[i] is not T[] a || a.Length < count || a.Length > maxLength) continue;
                    best = i;
                    maxLength = a.Length;
                    if (a.Length == count) break;
                }
                if (best >= 0)
                {
                    var data = (T[])idle[best];
                    idle[best] = idle[^1];
                    idle.RemoveAt(idle.Count - 1);
                    retained -= data.Length * Unsafe.SizeOf<T>();
                    hits++;
                    reusedBytes += count * Unsafe.SizeOf<T>();
                    return data;
                }
                misses++;
                allocatedBytes += count * Unsafe.SizeOf<T>();
            }
            return GC.AllocateUninitializedArray<T>(count);
        }
        internal void Return<T>(T[] data) where T : unmanaged
        {
            if (!reuse) { MapScratch<T>.Pool.Return(data); return; }
            int bytes = data.Length * Unsafe.SizeOf<T>();
            lock (idle)
            {
                if (idle.Count >= 256 || bytes > Limit - retained) return;
                idle.Add(data);
                retained += bytes;
            }
        }
        internal void Clear()
        {
            lock (idle) { idle.Clear(); retained = 0; }
        }
        internal string Report(string name)
        {
            if (!reuse) return name+"=original";
            const double mib = 1024 * 1024;
            lock (idle) return $"{name}=bounded hits={hits} misses={misses} reusedMiB={reusedBytes/mib:F1} allocatedMiB={allocatedBytes/mib:F1} idleMiB={retained/mib:F1}";
        }
    }

    sealed record ProjectedBlock(Tile Source, Screen[] Vertices, int[] Indices, int[] Flags, ProjectionBuffers Pool) : IDisposable
    {
        public List<int>?[]? Bands;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        public void IndexRows(int w, int h, CancellationToken ct)
        {
            Bands = new List<int>?[(h + BandRows - 1) / BandRows];
            for (int i = 0; i < Source.Faces; i++)
            {
                if ((i & 8191) == 0 && ct.IsCancellationRequested)return;
                int ia = Indices[i*3], ib = Indices[i*3+1], ic = Indices[i*3+2];
                if ((uint)ia >= Source.Nodes || (uint)ib >= Source.Nodes || (uint)ic >= Source.Nodes)
                    throw new InvalidDataException("Invalid surface index");
                ref var a = ref Vertices[ia]; ref var b = ref Vertices[ib]; ref var c = ref Vertices[ic];
                if (a.X > w-1 && b.X > w-1 && c.X > w-1 || a.X < 0 && b.X < 0 && c.X < 0) continue;
                double low = Min(a.Y, Min(b.Y,c.Y)), high = Max(a.Y, Max(b.Y,c.Y));
                if (low > h-1 || high < 0) continue;
                // Include a row of overlap in the index for the antialiased
                // water edge. Each worker only writes its own half-open band.
                int first = Max(0,(int)low-1)/BandRows, last = Min(h-1,(int)high+1)/BandRows;
                for (int row = first; row <= last; row++)
                    (Bands[row] ??= new List<int>()).Add(i);
            }
        }

        public void Dispose()
        {
            Pool.Return(Flags);
            Pool.Return(Indices);
            Pool.Return(Vertices);
        }
    }

    void RasterBands(SceneRecords.Reader file, Tile[] tiles, GroundField field, View view, CancellationToken ct, ProjectionBuffers pool)
    {
        // Project independent source blocks concurrently. A row always visits
        // the original block and triangle order, even on coincident coastlines.
        // Cap the live numerical buffers independently of the map extent.
        var options = SceneWorkers.Options(ct,(field.H+BandRows-1)/BandRows,82);
        for(int start=0;start<tiles.Length;)
        {
            if(ct.IsCancellationRequested)return;
            int end=start;
            long bytes=0;
            while(end<tiles.Length)
            {
                var next=tiles[end];
                long size=next.Nodes*24L+next.Faces*24L;
                if(end>start && bytes+size>16L*1024*1024)break;
                end++;
                bytes+=size;
            }
            var blocks=new ProjectedBlock[end-start];
            try
            {
                if(!SceneWorkers.ForRows(0,blocks.Length,options,i=>blocks[i]=ProjectBlock(file,tiles[start+i],field,view,ct,true,pool)))return;
                SceneWorkers.ForRows(0,(field.H+BandRows-1)/BandRows,options,band=>
                {
                    int first=band*BandRows;
                    foreach (var block in blocks)
                        DrawRows(block,field,view,first,Min(first+BandRows,field.H),ct);
                });
            }
            catch (AggregateException ex) when (ex.InnerExceptions.Count > 0 && ex.InnerExceptions.All(e => e is IOException or InvalidDataException or UnauthorizedAccessException))
            {
                throw new IOException(ex.InnerExceptions[0].Message, ex);
            }
            finally { foreach(var block in blocks) block?.Dispose(); }
            start=end;
        }
    }
}
