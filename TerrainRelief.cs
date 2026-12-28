using static System.Math;
namespace Director;

// The shared CLR pool caches a large bucket on each worker. Bound terrain
// scratch per element type across all threads, including cancelled jobs.
internal static class MapScratch<T> where T:unmanaged
{
    internal static readonly System.Buffers.ArrayPool<T> Pool=System.Buffers.ArrayPool<T>.Create(
        (1<<20)/System.Runtime.CompilerServices.Unsafe.SizeOf<T>(),2);
}

// Exact-size temporary arrays: the standard pool rounds 2049² up to 8M
// elements. Only the hot lattice sizes are retained. Never pool a published
// elevation field, WPF resource, or anything referenced by a resident sheet.
internal sealed class MapBuffer<T> : IDisposable where T : unmanaged
{
    // Shared across threads. ArrayPool.Shared may retain a different 64 MiB
    // road mask on each worker that happens to finish an asynchronous bake.
    static readonly List<T[]> idle = [];
    const int MaxElements = 2049*2049;
    // Navigation and shading use 1025² and 2049² grids in the same pass.
    // Allow one concurrent set of both sizes so returning the smaller grids
    // does not force fresh 16 MiB allocations in the next simplification.
    // Idle trim releases both. Never retain 4K or published grids.
    static readonly int Limit=SceneWorkers.Memory>=16L<<30
        ? MaxElements*(typeof(T)!=typeof(byte)?3:1)+3*1025*1025 : MaxElements;
    static int retained;
    internal static void Trim()
    {
        lock(idle){idle.Clear();retained=0;}
    }
    T[]? contents;
    internal T[] Data => contents ?? throw new ObjectDisposedException(nameof(MapBuffer<T>));
    // A cached surface takes sole ownership. It must never become scratch
    // storage again while a projection or an elevation query can read it.
    internal T[] Take() => Interlocked.Exchange(ref contents, null) ?? throw new ObjectDisposedException(nameof(MapBuffer<T>));
    internal MapBuffer(int n)
    {
        int length = checked(n*n);
        lock (idle)
        {
            for (int i=idle.Count-1;i>=0;i--)
            {
                if (idle[i].Length != length) continue;
                contents = idle[i]; idle.RemoveAt(i); retained -= length;
                return;
            }
        }
        contents = GC.AllocateUninitializedArray<T>(length);
    }
    public void Dispose()
    {
        var data = Interlocked.Exchange(ref contents,null);
        if (data == null || data.Length < 512*512 || data.Length > MaxElements) return;
        lock (idle)
        {
            while (idle.Count >= 10 || retained + data.Length > Limit)
            {
                retained -= idle[0].Length;
                idle.RemoveAt(0);
            }
            idle.Add(data); retained += data.Length;
        }
    }
}

public partial record Terrain
{
    // Measure the distance to a land pixel only on the water side. This is a
    // visual shoreline accent, not bathymetry. Do not expand the water mask.
    static void BankDistances(byte[] kinds, byte[] result, float[] work, int n, CancellationToken ct)
    {
        // Every step costs at least 3 and the output saturates at 255.
        // A halo of 85 rows therefore gives each strip the very same result
        // as running the two ordered chamfer passes over the whole image.
        const int halo = 85;
        int bands = SceneWorkers.Count(n / 300,55);
        if (bands == 1) { Fill(0,n,result); return; }
        SceneWorkers.ForRows(0,bands,new ParallelOptions { CancellationToken=ct, MaxDegreeOfParallelism=bands }, part =>
        {
            int begin = part*n/bands, end = (part+1)*n/bands;
            int first = Max(0,begin-halo), last=Min(n,end+halo);
            // Give every band its own halo in the not-yet-used normals
            // workspace. At most n/300 bands need n+170*(bands-1) rows
            // of bytes, within the 4*n rows of the float array. All
            // writers join before Blur overwrites the workspace.
            int row=first+2*halo*part;
            var scratch=System.Runtime.InteropServices.MemoryMarshal.AsBytes(work.AsSpan()).Slice(row*n,(last-first)*n);
            Fill(first,last,scratch);
            scratch.Slice((begin-first)*n,(end-begin)*n).CopyTo(result.AsSpan(begin*n));
        });
        void Fill(int first, int last, Span<byte> d)
        {
            for(int j=first; j<last; j++)
            {
                if ((j&31)==0 && ct.IsCancellationRequested)return;
                for(int i=0,k=(j-first)*n, pos=j*n; i<n; i++,k++,pos++)
                {
                    int kind=kinds[pos];
                    if ((kind & GroundField.Land)!=0) { d[k]=0; continue; }
                    if ((kind & (GroundField.Sea|GroundField.Lake))==0) { d[k]=255; continue; }
                    int a=255;
                    if (i>0) a=Min(a,d[k-1]+3);
                    if (j>first)
                    {
                        a=Min(a,d[k-n]+3);
                        if (i>0) a=Min(a,d[k-n-1]+4);
                        if (i+1<n) a=Min(a,d[k-n+1]+4);
                    }
                    d[k]=(byte)a;
                }
            }
            for(int j=last-1; j>=first; j--)
            {
                if ((j&31)==0 && ct.IsCancellationRequested)return;
                for(int i=n-1,k=(j-first)*n+i,pos=j*n+i; i>=0; i--,k--,pos--)
                {
                    if ((kinds[pos] & (GroundField.Sea|GroundField.Lake))==0) continue;
                    int a=d[k];
                    if (i+1<n) a=Min(a,d[k+1]+3);
                    if (j+1<last)
                    {
                        a=Min(a,d[k+n]+3);
                        if (i>0) a=Min(a,d[k+n-1]+4);
                        if (i+1<n) a=Min(a,d[k+n+1]+4);
                    }
                    d[k]=(byte)a;
                }
            }
        }
    }
}
