using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using Microsoft.Win32.SafeHandles;
using static System.Math;

namespace Director;

// Read numerical terrain samples directly from the installed map. Do not export
// source geometry, materials or textures. Cache only a coarse grid of scalar
// measurements under the current user's profile.
internal sealed class GroundField(int width, int height)
{
    internal readonly int W = width, H = height;
    internal readonly float[] Heights = new float[checked(width * height)];
    internal readonly byte[] Types = new byte[checked(width * height)];
    internal const byte Land = 8, Sea = 1, Lake = 2, River = 4, Line = 16, Pavement = 32, Road = 64;
    internal bool Regional;
    internal WaterMask? Shore;
    // Extra surface flags are only a hint for the palette. Keep them separate
    // from the elevation, water/road classification and saved measurement cache.
    internal byte[]? Zones;
    internal double Spacing;
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal void RepairInterior(Action<int>? recoverSeam=null)
    {
        // Adjacent blocks are projected independently. Only close isolated
        // interior holes that are fully surrounded by classified samples.
        // Almost every sample is classified. Skip intact spans in one
        // comparison. Process any gaps in the original dependency order.
        int limit = Types.Length - W - 1;
        int lanes = System.Numerics.Vector<byte>.Count;
        var mask = new System.Numerics.Vector<byte>(15);
        int checkedTo = 0;
        for (int j = W + 1; j < limit; j++)
        {
            if (System.Numerics.Vector.IsHardwareAccelerated && j >= checkedTo && j <= limit-lanes)
            {
                var tags = new System.Numerics.Vector<byte>(Types,j) & mask;
                checkedTo = j+lanes;
                if (!System.Numerics.Vector.EqualsAny(tags,System.Numerics.Vector<byte>.Zero))
                {
                    j = checkedTo-1;
                    continue;
                }
            }
            if ((Types[j] & 15) != 0 || j % W == 0 || j % W == W - 1) continue;
            int a = Types[j - 1] & 15, b = Types[j + 1] & 15, c = Types[j - W] & 15, d = Types[j + W] & 15;
            if (a == 0 || b == 0 || c == 0 || d == 0) continue;
            if (a == b) { Types[j] = (byte)(a | (Types[j] & Line)); Heights[j] = (Heights[j - 1] + Heights[j + 1]) * .5f; }
            else if (c == d) { Types[j] = (byte)(c | (Types[j] & Line)); Heights[j] = (Heights[j - W] + Heights[j + W]) * .5f; }
            else recoverSeam?.Invoke(j);
        }
        if (Regional) return;
        // On a clipped view boundary only three neighbours exist. Require
        // agreement on both sides and the inner side before interpolating.
        void Edge(int k, int stride, int inward)
        {
            if ((Types[k] & 15) != 0) return;
            int kind = Types[k + inward] & 15;
            if (kind == 0 || (Types[k - stride] & 15) != kind || (Types[k + stride] & 15) != kind) return;
            Types[k] = (byte)(kind | (Types[k] & Line));
            Heights[k] = (Heights[k - stride] + Heights[k + stride]) * .5f;
        }
        for (int x = 1; x < W - 1; x++) { Edge(x, 1, W); Edge((H - 1) * W + x, 1, -W); }
        for (int y = 1; y < H - 1; y++) { Edge(y * W, W, 1); Edge((y + 1) * W - 1, W, -1); }
    }
    internal bool Try(int k, out double z, out byte kind)
    {
        kind = Types[k]; z = Heights[k]; return (kind & 15) != 0;
    }
}

internal sealed partial class LocalGround
{
    sealed record Tile(double North, double East, double N0, double E0, double N1, double E1, int Nodes, int Faces, long Vertices, long Depth, long Flags, long Indices);
    readonly record struct Screen(double X, double Y, double Height);
    readonly record struct Planar(double E, double N);
    readonly List<Tile> tiles = [];
    readonly string path, file;
    readonly (int cm, double e, double n) projection;
    readonly double west, north, pitch;
    readonly int cols, rows;
    readonly object mutex = new();
    // The persistent overview already stores quarter-metres. Do not expand
    // it to floats for the lifetime of the theatre. A newly surveyed grid
    // keeps its original values until the next launch.
    internal sealed record OverviewGrid(int W,int H,double Spacing,byte[] Types,short[]? Packed,float[]? Original)
    {
        internal float this[int index]=>Packed!=null?Packed[index]*.25f:Original![index];
    }
    volatile OverviewGrid? overview;
    Task<OverviewGrid?>? builder;
    internal int Count => tiles.Count;
    internal View Extent()
    {
        var center = Nav.Unproject(west + cols * pitch * .5, north - rows * pitch * .5, projection);
        var v = new View(center, 1);
        double edge = 0;
        for (int i = 0; i <= 8; i++) for (int j = 0; j <= 8; j++)
            {
                if (i != 0 && i != 8 && j != 0 && j != 8) continue;
                var g = Nav.Unproject(west + cols * pitch * i / 8, north - rows * pitch * j / 8, projection);
                edge = Max(edge, Max(Abs(v.X(g)), Abs(v.Y(g))));
            }
        return new(center, Ceiling(edge * 2.12));
    }
    internal int Progress;
    internal string Issue = "";
    internal bool Ready => overview != null;
    static readonly byte[] matrix = System.Runtime.InteropServices.MemoryMarshal.AsBytes(new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0 }.AsSpan()).ToArray();
    static readonly Dictionary<string, WeakReference<LocalGround>> maps = new();
    public static LocalGround? Open(string theatre)
    {
        foreach (string path in Gazetteer.TerrainFiles(theatre, "Surface", ".surface5"))
        {
            var f = new FileInfo(path);
            var stamp = $"{theatre}-{f.Length}-{f.LastWriteTimeUtc.Ticks}-v3";
            lock (maps)
            {
                if (maps.TryGetValue(path + stamp, out var weak) && weak.TryGetTarget(out var hit)) return hit;
                try
                {
                    var g = new LocalGround(path, theatre, stamp);
                    maps[path + stamp] = new(g);
                    return g;
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
                {
                    System.Diagnostics.Trace.WriteLine(e);
                    if (Environment.GetCommandLineArgs().Contains("--warm-ground")) throw;
                }
            }
        }
        return null;
    }
    static int I(byte[] b, int i) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(i));
    static float F(byte[] b, int i) => BitConverter.Int32BitsToSingle(I(b, i));
    static long Q(byte[] b, int i) => BinaryPrimitives.ReadInt64LittleEndian(b.AsSpan(i));
    static long Offset(byte[] b, int pos, long size, long start, long total)
    {
        if (Q(b, pos) != size) throw new InvalidDataException("Bad field length");
        long x = start + (Q(b, pos + 8) & 0x0000ffffffffffffL);
        if (x < start || x > total - size) throw new InvalidDataException("Bad file range");
        return x;
    }
    LocalGround(string path, string region, string stamp)
    {
        this.path = path; projection = Nav.Projection(region);
        file = Path.Combine(DirectorInfo.Local, "Relief", stamp + ".samples");
        using var stream = File.OpenRead(path);
        var header = new byte[80]; stream.ReadExactly(header);
        long start = Q(header, 8);
        if (start < 1024 || start > 536870912 || start > stream.Length || !header.AsSpan(36).StartsWith("landscape5::Surface5File"u8) || I(header, 60) != 5) throw new InvalidDataException();
        int count = I(header, 76);
        if (count < 1 || count > 100000) throw new InvalidDataException();
        // Only the collision records precede the first reduced-detail level.
        // These records contain one classification word per terrain triangle.
        // Records vary in size. Keep one sequential window and carry an
        // incomplete record across reads, including split marker bytes.
        var index = GC.AllocateUninitializedArray<byte>((int)Min(start, 256 * 1024));
        stream.Position = 0;
        stream.ReadExactly(index);
        int pos = 84, available = index.Length;
        void Refill()
        {
            if (pos > 0)
            {
                index.AsSpan(pos,available-pos).CopyTo(index);
                available -= pos; pos = 0;
            }
            if (available == index.Length)
                Array.Resize(ref index, (int)Min(start, index.Length * 2L));
            int amount = (int)Min(start-stream.Position,index.Length-available);
            if (amount <= 0) throw new InvalidDataException("Truncated surface index");
            stream.ReadExactly(index.AsSpan(available,amount));
            available += amount;
        }
        for (int t = 0; t < count; t++)
        {
            if (available-pos < 256 && stream.Position < start) Refill();
            if (available-pos < 180) throw new InvalidDataException("Missing terrain record");
            if (!index.AsSpan(pos).StartsWith(matrix) || !index.AsSpan(pos + 116).StartsWith("TRITYPE"u8) || !index.AsSpan(pos + 153).StartsWith("TRI"u8)) throw new InvalidDataException("Unrecognised DCS classification");
            int nv = I(index, pos + 100), nf = checked((int)(Q(index, pos + 131) / 4));
            if (nv < 1 || nv > 3000000 || nf < 1 || nf > 5000000) throw new InvalidDataException();
            int end;
            while (true)
            {
                int next = index.AsSpan(pos+180,available-pos-180).IndexOf(matrix);
                if (next >= 0) { end = pos + 180 + next; break; }
                if (stream.Position >= start) { end = available; break; }
                Refill();
            }
            int a = index.AsSpan(pos, end - pos).IndexOf("Pbase\x02\0\x0c\0"u8);
            int d = index.AsSpan(pos, end - pos).IndexOf("depth\0\0\x04\0"u8);
            if (a < 0 || d < 0) throw new InvalidDataException("Missing elevation data");
            double x = F(index, pos + 48), z = F(index, pos + 56);
            tiles.Add(new(x, z, x + F(index, pos + 64), z + F(index, pos + 72), x + F(index, pos + 76), z + F(index, pos + 84),
                nv, nf, Offset(index, pos + a + 13, 12L * nv, start, stream.Length), Offset(index, pos + d + 13, 4L * nv, start, stream.Length),
                Offset(index, pos + 131, 4L * nf, start, stream.Length), Offset(index, pos + 164, 12L * nf, start, stream.Length)));
            pos = end;
        }
        west = Floor(tiles.Min(t => t.E0)); north = Ceiling(tiles.Max(t => t.N1));
        double w = tiles.Max(t => t.E1) - west, h = north - tiles.Min(t => t.N0);
        pitch = Max(150, Ceiling(Max(w, h) / 5300));
        cols = checked((int)Ceiling(w / pitch) + 1); rows = checked((int)Ceiling(h / pitch) + 1);
        if (cols < 1 || rows < 1 || cols > 5400 || rows > 5400) throw new InvalidDataException();
    }
    Planar Native(Geo p)
    {
        var (east, n) = Nav.Utm(p, (projection.cm + 183) / 6);
        return new(east - 500000 + projection.e, n - (p.Lat < 0 ? 10000000 : 0) + projection.n);
    }
    public Task<OverviewGrid?> Warm()
    {
        lock (mutex) return builder ??= Task.Run(() =>
        {
            try
            {
                var grid = LoadCache() ?? Bake();
                overview = grid; Progress = 100;
                return grid;
            }
            catch (Exception e) { Issue = e.Message; return null; }
        });
    }
    OverviewGrid? LoadCache()
    {
        if (!File.Exists(file)) return null;
        try
        {
            using var f = File.OpenRead(file); using var z = new ZLibStream(f, CompressionMode.Decompress);
            int length=checked(cols*rows);
            var types=new byte[length];
            var samples=new short[length];
            z.ReadExactly(types);
            z.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
            if(!BitConverter.IsLittleEndian)BinaryPrimitives.ReverseEndianness(samples,samples);
            if (z.ReadByte() != -1) return null;
            return new(cols,rows,pitch,types,samples,null);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return null; }
    }
    OverviewGrid Bake()
    {
        var g = new GroundField(cols, rows) { Regional = true, Spacing = pitch };
        using var handle = OpenSource();
        int done = 0;
        // A deterministic pass avoids races along shared polygon edges.
        foreach (var tile in tiles)
        {
            Raster(handle, tile, g, null, default);
            Progress = ++done * 99 / tiles.Count;
        }
        g.RepairInterior();
        overview = new(cols,rows,pitch,g.Types,null,g.Heights);
        string tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var f = File.Create(tmp)) using (var z = new ZLibStream(f, CompressionLevel.Fastest))
            {
                z.Write(g.Types);
                byte[] row = new byte[cols * 2];
                for (int y = 0; y < rows; y++)
                {
                    for (int x = 0; x < cols; x++) BinaryPrimitives.WriteInt16LittleEndian(row.AsSpan(2 * x), (short)Clamp(Round(g.Heights[y * cols + x] * 4), short.MinValue, short.MaxValue));
                    z.Write(row);
                }
            }
            File.Move(tmp, file, true);
        }
        catch (IOException) { if (File.Exists(tmp)) File.Delete(tmp); }
        return overview;
    }
    // Sample the persistent low-resolution grid through a geographic transform.
    // Evaluate projection on a lattice, not in the hot inner loop.
    internal GroundField? Overview(View view, int n, CancellationToken ct)
    {
        var src = overview;
        if (src == null) return null;
        var dst = new GroundField(n, n) { Regional = true, Spacing = pitch };
        int cells = Clamp((int)Ceiling(view.Width / 18000), 4, 128);
        var grid = new Planar[(cells + 1) * (cells + 1)];
        for (int y = 0; y <= cells; y++) for (int x = 0; x <= cells; x++)
            {
                var p = Native(view.Offset((x / (double)cells - .5) * view.Width, (.5 - y / (double)cells) * view.Width));
                grid[y * (cells + 1) + x] = new((p.E - west) / pitch, (north - p.N) / pitch);
            }
        double factor = cells / (double)(n - 1);
        void Row(int row)
        {
            double fy = row * factor; int iy = Min(cells - 1, (int)fy); fy -= iy;
            int off = iy * (cells + 1);
            for (int i = 0; i < n; i++)
            {
                double fx = i * factor; int ix = Min(cells - 1, (int)fx); fx -= ix;
                int k = off + ix;
                var a = grid[k]; var b = grid[k + 1]; var c = grid[k + cells + 1]; var d = grid[k + cells + 2];
                double u = (a.E + fx * (b.E - a.E)) * (1 - fy) + (c.E + fx * (d.E - c.E)) * fy;
                double v = (a.N + fx * (b.N - a.N)) * (1 - fy) + (c.N + fx * (d.N - c.N)) * fy;
                if (u < 0 || u >= cols - 1 || v < 0 || v >= rows - 1) continue;
                int j = (int)v * cols + (int)u, r = (int)(v + .5) * cols + (int)(u + .5), l = row * n + i;
                dst.Types[l] = src.Types[r];
                u -= (int)u; v -= (int)v;
                var h = src;
                dst.Heights[l] = (dst.Types[l] & GroundField.Sea) != 0 ? 0 : (float)((h[j] * (1 - u) + h[j + 1] * u) * (1 - v) + (h[j + cols] * (1 - u) + h[j + cols + 1] * u) * v);
            }
        }
        if (n <= 257) { for (int i = 0; i < n; i++) Row(i); }
        else if(!SceneWorkers.ForRows(0, n, SceneWorkers.Options(ct,n,80), Row))return null;
        return dst;
    }
    internal async Task<GroundField?> Read(View view,int n,CancellationToken ct,bool refined=false,bool heightsOnly=false)
    {
        var background = Warm();
        var bounds = Enumerable.Range(0, 9).Select(i => Native(view.Offset((i % 3 - 1) * view.Width * .5, (1 - i / 3) * view.Width * .5))).ToArray();
        double n0 = bounds.Min(p => p.N) - 100, n1 = bounds.Max(p => p.N) + 100, e0 = bounds.Min(p => p.E) - 100, e1 = bounds.Max(p => p.E) + 100;
        var hit = tiles.Where(t => t.N1 >= n0 && t.N0 <= n1 && t.E1 >= e0 && t.E0 <= e1).ToArray();
        if (hit.Length == 0) return new GroundField(n, n) { Spacing = view.Width / (n - 1) };
        if (hit.Length > (refined?720:360) || hit.Sum(t => (long)t.Faces) > (refined?11500000:5500000))
        {
            if(!await SceneWorkers.Completed(background.WaitAsync(ct)))return null;
            return Overview(view, n, ct);
        }
        bool paint=!heightsOnly && n>=257;
        var result = new GroundField(n, n) { Spacing = view.Width / (n - 1), Shore = paint ? new WaterMask(n) : null,
            Zones = paint ? new byte[n * n] : null };
        using var handle = OpenSource();
        if (n < 513 || Environment.ProcessorCount < 4)
        {
            foreach (var tile in hit) { if(ct.IsCancellationRequested)return null; Raster(handle, tile, result, view, ct); }
        }
        else RasterBands(handle, hit, result, view, ct, heightsOnly ? rangeBuffers : ordinary);
        if(ct.IsCancellationRequested)return null;
        result.RepairInterior(index=>
        {
            var p=view.Offset((index%n-(n-1)*.5)*result.Spacing,((n-1)*.5-index/n)*result.Spacing);
            SampleSeam(handle,hit,Native(p),result,index,ct);
        });
        return ct.IsCancellationRequested ? null : result;
    }
    // Very occasionally a raster centre lies between independently projected
    // shoreline polygons. Opposite neighbours then disagree about land/water.
    // Query the original numerical surface in native coordinates instead of
    // mixing land and water heights or treating the gap as sea level.
    void SampleSeam(SceneRecords.Reader handle,Tile[] tiles,Planar p,GroundField dst,int index,CancellationToken ct)
    {
        const double margin=.2; // tolerate only sub-metre tile rounding
        double nearest=margin;
        foreach(var t in tiles)
        {
            if(p.E<t.E0-margin || p.E>t.E1+margin || p.N<t.N0-margin || p.N>t.N1+margin)continue;
            if(ct.IsCancellationRequested)return;
            var xyz=MapScratch<float>.Pool.Rent(t.Nodes*3);
            var ix=MapScratch<int>.Pool.Rent(t.Faces*3);
            try
            {
                Fetch(handle.File,xyz,t.Nodes*3,t.Vertices); Fetch(handle.File,ix,t.Faces*3,t.Indices);
                var x=p.E-t.East;var y=p.N-t.North;
                for(int j=0;j<t.Faces;j++)
                {
                    int a=ix[j*3], b=ix[j*3+1], c=ix[j*3+2];
                    double ax=xyz[a*3+2],bx=xyz[b*3+2],cx=xyz[c*3+2];
                    if(x<Min(ax,Min(bx,cx))-margin || x>Max(ax,Max(bx,cx))+margin)continue;
                    double ay=xyz[a*3],by=xyz[b*3],cy=xyz[c*3];
                    if(y<Min(ay,Min(by,cy))-margin || y>Max(ay,Max(by,cy))+margin)continue;
                    bx-=ax;by-=ay;cx-=ax;cy-=ay;
                    double det=bx*cy-cx*by;
                    if(Abs(det)<1e-10)continue;
                    double u=Max(0,((x-ax)*cy-(y-ay)*cx)/det);
                    double v=Max(0,((y-ay)*bx-(x-ax)*by)/det);
                    double total=Max(1,u+v);u/=total;v/=total;
                    double dx=x-ax-u*bx-v*cx,dy=y-ay-u*by-v*cy;
                    double dist=Sqrt(dx*dx+dy*dy);
                    if(dist>=nearest)continue;
                    int flags=Word(t.Flags,j);
                    byte type=Kind(flags);
                    double z=type==GroundField.Sea?0:Height(a)*(1-u-v)+Height(b)*u+Height(c)*v;
                    if(!double.IsFinite(z)||Abs(z)>12000)continue;
                    if(type!=GroundField.Land && projection.cm==33 && z<0)z=0;
                    dst.Heights[index]=(float)z;
                    dst.Types[index]=(byte)(type|(dst.Types[index]&GroundField.Line));
                    if(dst.Zones!=null)dst.Zones[index]=Zone(flags);
                    nearest=dist;
                    if(nearest<1e-6)return;
                }
                int Word(long offset,int entry)
                {
                    Span<byte> data=stackalloc byte[4];
                    if(RandomAccess.Read(handle.File,data,offset+4L*entry)!=4)throw new EndOfStreamException();
                    return BinaryPrimitives.ReadInt32LittleEndian(data);
                }
                double Height(int v)=>xyz[v*3+1]+Max(0,BitConverter.Int32BitsToSingle(Word(t.Depth,v)));
            }
            finally {MapScratch<float>.Pool.Return(xyz);MapScratch<int>.Pool.Return(ix);}
        }
    }
    static byte Kind(int flags)=>(flags&1)!=0?GroundField.Sea:(flags&2)!=0?GroundField.Lake:(flags&4)!=0?GroundField.River:GroundField.Land;
    static byte Zone(int flags)=>(byte)(((flags>>6)&3)|((flags>>7)&12));
    static void Fetch<T>(SafeFileHandle handle, T[] buffer, int count, long offset) where T : unmanaged
    {
        var bytes = System.Runtime.InteropServices.MemoryMarshal.AsBytes(buffer.AsSpan(0, count));
        while (bytes.Length > 0)
        {
            int n = RandomAccess.Read(handle, bytes, offset); if (n <= 0) throw new EndOfStreamException();
            offset += n; bytes = bytes[n..];
        }
    }
    void Raster(SceneRecords.Reader handle, Tile t, GroundField dst, View? view, CancellationToken ct)
    {
        using var tile = ProjectBlock(handle, t, dst, view, ct, false, ordinary);
        if(!ct.IsCancellationRequested)DrawRows(tile, dst, view, 0, dst.H, ct);
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    ProjectedBlock ProjectBlock(SceneRecords.Reader handle, Tile t, GroundField dst, View? view, CancellationToken ct, bool bands, ProjectionBuffers pool)
    {
        float[] xyz = pool.Rent<float>(t.Nodes * 3), depth = pool.Rent<float>(t.Nodes);
        int[] flags = pool.Rent<int>(t.Faces), idx = pool.Rent<int>(t.Faces * 3);
        var vertices = pool.Rent<Screen>(t.Nodes);
        try
        {
            Fetch(handle.File, flags, t.Faces, t.Flags); Fetch(handle.File, idx, t.Faces * 3, t.Indices);
            Fetch(handle.File, xyz, t.Nodes * 3, t.Vertices); Fetch(handle.File, depth, t.Nodes, t.Depth);
            // Convert tile-local north/up/east to the same geographic frame used
            // for routes. Lattice spacing below 3 km keeps the interpolation local.
            int w = dst.W, h = dst.H;
            double scale = view != null ? (w - 1) / view.Width : 1 / pitch;
            int nx = 0, ny = 0; double fx = 0, fy = 0;
            Planar[] grid = [];
            if (view != null)
            {
                nx = Clamp((int)Ceiling((t.E1 - t.E0) / 2400), 1, 150);
                ny = Clamp((int)Ceiling((t.N1 - t.N0) / 2400), 1, 150);
                fx = nx / Max(t.E1 - t.E0, .001); fy = ny / Max(t.N1 - t.N0, .001);
                grid = new Planar[(nx + 1) * (ny + 1)];
                for (int y = 0; y <= ny; y++) for (int x = 0; x <= nx; x++)
                    {
                        var p = Nav.Unproject(t.E0 + x / fx, t.N0 + y / fy, projection);
                        grid[y * (nx + 1) + x] = new(view.X(p) * scale + (w - 1) * .5, (h - 1) * .5 - view.Y(p) * scale);
                    }
            }
            for (int i = 0; i < t.Nodes; i++)
            {
                if ((i & 16383) == 0 && ct.IsCancellationRequested)break;
                double east = t.East + xyz[i * 3 + 2], n = t.North + xyz[i * 3], z = xyz[i * 3 + 1] + Max(0, depth[i]);
                if (view == null) { vertices[i] = new((east - west) * scale, (north - n) * scale, z); continue; }
                double ux = (east - t.E0) * fx, uy = (n - t.N0) * fy;
                int ix = Clamp((int)ux, 0, nx - 1), iy = Clamp((int)uy, 0, ny - 1);
                ux -= ix; uy -= iy;
                int k = iy * (nx + 1) + ix;
                var a = grid[k]; var b = grid[k + 1]; var c = grid[k + nx + 1]; var d = grid[k + nx + 2];
                vertices[i] = new((a.E + (b.E - a.E) * ux) * (1 - uy) + (c.E + (d.E - c.E) * ux) * uy,
                    (a.N + (b.N - a.N) * ux) * (1 - uy) + (c.N + (d.N - c.N) * ux) * uy, z);
            }
            var block = new ProjectedBlock(t, vertices, idx, flags, pool);
            if (bands && !ct.IsCancellationRequested) block.IndexRows(w, h, ct);
            return block;
        }
        catch
        {
            pool.Return(flags); pool.Return(idx);
            pool.Return(vertices);
            throw;
        }
        finally
        {
            pool.Return(xyz); pool.Return(depth);
        }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    void DrawRows(ProjectedBlock tile, GroundField dst, View? view, int rowMin, int rowEnd, CancellationToken ct)
    {
            int w = dst.W, h = dst.H;
            var t = tile.Source;
            var idx = tile.Indices;
            var flags = tile.Flags;
            var vertices = tile.Vertices;
            var selection = tile.Bands?[rowMin / BandRows];
            if (tile.Bands != null && selection == null) return;
            int count = selection?.Count ?? t.Faces;
            for (int j0 = 0; j0 < count; j0++)
            {
                if ((j0 & 4095) == 0 && ct.IsCancellationRequested)return;
                int i = selection == null ? j0 : selection[j0];
                int ia = idx[i * 3], ib = idx[i * 3 + 1], ic = idx[i * 3 + 2];
                if ((uint)ia >= t.Nodes || (uint)ib >= t.Nodes || (uint)ic >= t.Nodes) throw new InvalidDataException("Invalid surface index");
                var a = vertices[ia]; var b = vertices[ib]; var c = vertices[ic];
                double x0 = Min(a.X, Min(b.X, c.X)), x1 = Max(a.X, Max(b.X, c.X)), y0 = Min(a.Y, Min(b.Y, c.Y)), y1 = Max(a.Y, Max(b.Y, c.Y));
                if (x0 > w - 1 || x1 < 0 || y0 > h - 1 || y1 < 0) continue;
                byte type=Kind(flags[i]);
                byte zone=Zone(flags[i]);
                double bx = b.X - a.X, by = b.Y - a.Y, cx = c.X - a.X, cy = c.Y - a.Y, det = bx * cy - cx * by;
                if (Abs(det) < 1e-14) continue;
                int left = Max(0, (int)Ceiling(x0)), right = Min(w - 1, (int)Floor(x1));
                int top = Max(rowMin, (int)Ceiling(y0)), bottom = Min(rowEnd - 1, (int)Floor(y1));
                // Keep subpixel watercourses visible without widening the water
                // classification used for elevation and cursor queries.
                if (type != GroundField.Land && dst.Shore is { } mask)
                    mask.Cover(a.X, a.Y, b.X, b.Y, c.X, c.Y, type, rowMin, rowEnd);
                else if (type == GroundField.River && Abs(det) < Max(x1 - x0, y1 - y0) * 1.8)
                {
                    void Trace(Screen p, Screen q)
                    {
                        int n = Clamp((int)Ceiling(Max(Abs(q.X - p.X), Abs(q.Y - p.Y))), 1, 2 * w);
                        for (int j = 0; j <= n; j++)
                        {
                            double t = j / (double)n;
                            int x = (int)Round(p.X + t * (q.X - p.X)), y = (int)Round(p.Y + t * (q.Y - p.Y));
                            if ((uint)x < w && y >= rowMin && y < rowEnd) dst.Types[y * w + x] |= GroundField.Line;
                        }
                    }
                    Trace(a, b); Trace(b, c); Trace(c, a);
                }
                if (left > right || top > bottom) continue;
                double du = cy / det, dv = -by / det;
                for (int y = top; y <= bottom; y++)
                {
                    double u = ((left - a.X) * cy - (y - a.Y) * cx) / det;
                    double v = ((y - a.Y) * bx - (left - a.X) * by) / det;
                    for (int x = left; x <= right; x++, u += du, v += dv)
                    {
                        if (u < -1e-7 || v < -1e-7 || u + v > 1.0000001) continue;
                        int j = y * w + x;
                        double z = type == GroundField.Sea ? 0 : a.Height + u * (b.Height - a.Height) + v * (c.Height - a.Height);
                        // DCS reports sea level over submerged Caucasus coastal faces.
                        if (type != GroundField.Land && projection.cm == 33 && z < 0) z = 0;
                        if (!double.IsFinite(z) || Abs(z) > 12000) continue;
                        dst.Heights[j] = (float)z; int paving = view != null && type == GroundField.Land ? ((flags[i] & 32) != 0 ? GroundField.Pavement : (flags[i] & 8) != 0 ? GroundField.Road : 0) : 0;
                        dst.Types[j] = (byte)((dst.Types[j] & GroundField.Line) | type | paving);
                        if (dst.Zones != null) dst.Zones[j] = zone;
                    }
                }
            }
    }
}
