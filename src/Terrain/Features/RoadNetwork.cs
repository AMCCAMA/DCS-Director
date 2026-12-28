using System.Buffers;
using System.Buffers.Binary;
using System.IO.MemoryMappedFiles;
using Vector2 = System.Numerics.Vector2;
using static System.Math;

namespace Director;

// RN4 road curves and RN5 airport taxi routes, indexed by 4 km DCS cells.
// The index stores offsets only. Control points are read for visible cells.
internal sealed class RoadNetwork
{
    internal readonly record struct Line(int File, long Offset, int Count, byte Class);
    readonly Dictionary<(int, int), List<Line>> cells = [];
    readonly List<string> files = [];
    internal readonly SceneRecords Records=new();
    internal IEnumerable<SceneRecords.Record> Sources()=>cells.Values.SelectMany(c=>c)
        .Select(l=>new SceneRecords.Record(files[l.File],l.Offset,checked(l.Count*24)));
    readonly (int cm, double e, double n) projection;
    internal const byte Rail = 5, Span = 8;
    internal int Roads, Taxiways, Airports, Bridges, RailBridges;
    // Diagnostic enumeration follows exactly the same offsets as the visible
    // cells, including the cached-index path and spans crossing cell boundaries.
    internal IEnumerable<BridgeDeck> InspectDecks()
    {
        using var source=File.OpenRead(files[0]);
        byte[] buffer=[];
        foreach (var line in cells.Values.SelectMany(c=>c).Where(l=>l.Class>=Span).Distinct().OrderBy(l=>l.Offset))
        {
            if(buffer.Length<line.Count*24) buffer=new byte[line.Count*24];
            source.Position=line.Offset;
            source.ReadExactly(buffer.AsSpan(0,line.Count*24));
            for(int i=1;i<line.Count;i++) yield return BridgeDeck.Read(buffer,i,(byte)(line.Class & ~Span),projection);
        }
    }
    internal string Issue = "";
    readonly string region;
    internal RoadNetwork(string region) { this.region = region; projection = Nav.Projection(region); }
    internal static RoadNetwork? Load(string region)
    {
        foreach (string path in Gazetteer.TerrainFiles(region, "roads", ".rn4"))
        {
            var root = Path.GetDirectoryName(Path.GetDirectoryName(path))!;
            var db = new RoadNetwork(region);
            try { db.LoadRoads(path); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException) { db.Issue = ex.ToString(); }
            var folder = Path.Combine(root, "AirfieldsTaxiways");
            if (Directory.Exists(folder)) foreach (var a in Directory.EnumerateFiles(folder, "*.rn5"))
                {
                    try { db.Index(a, true); }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException) { System.Diagnostics.Trace.WriteLine(ex); }
                }
            return db;
        }
        return null;
    }
    // Versioned local cache contains RN4 file offsets and cell keys only.
    // Rebuild if the installed road network has changed or validation fails.
    internal bool Reused;
    void LoadRoads(string path)
    {
        var src = new FileInfo(path);
        string folder = Path.Combine(DirectorInfo.Local, "Relief");
        string key = Path.Combine(folder, $"{region}-{src.Length}-{src.LastWriteTimeUtc.Ticks}-v2.rdi");
        if (File.Exists(key))
        {
            try
            {
                using var input = new BinaryReader(new FileStream(key, FileMode.Open, FileAccess.Read,
                    FileShare.Read, 65536, FileOptions.SequentialScan));
                Roads = input.ReadInt32(); Bridges = input.ReadInt32(); RailBridges = input.ReadInt32();
                int count = input.ReadInt32();
                if (Bridges<0 || RailBridges<0 || Bridges>3000000 || RailBridges>3000000) throw new InvalidDataException();
                if (Roads < 1 || Roads > 3000000 || count < 1 || count > 2000000) throw new InvalidDataException();
                const int record = 13, batch = 512;
                Span<byte> block = stackalloc byte[batch * record];
                if (input.BaseStream.Length < 16L + (12+record) * (long)count) throw new InvalidDataException();
                cells.EnsureCapacity(count);
                for (int i = 0; i < count; i++)
                {
                    var cell = (input.ReadInt32(), input.ReadInt32());
                    int length = input.ReadInt32();
                    if (length < 1 || length > Roads + Bridges + RailBridges) throw new InvalidDataException();
                    // Read whole groups of packed offsets. Large theatres can
                    // have almost a million index entries. Preserve per-entry
                    // validation and the existing on-disk v2 layout.
                    if ((long)length*record > input.BaseStream.Length-input.BaseStream.Position) throw new InvalidDataException();
                    var entries = new List<Line>(length);
                    for (int j = 0; j < length; j++)
                    {
                        int start = (j % batch)*record;
                        if (start == 0) input.BaseStream.ReadExactly(block[..(Min(length-j,batch)*record)]);
                        var item = new Line(0, BinaryPrimitives.ReadInt64LittleEndian(block[start..]),
                            BinaryPrimitives.ReadInt32LittleEndian(block[(start+8)..]), block[start+12]);
                        int style = item.Class & ~Span;
                        if (item.Offset < 0 || item.Count < (item.Class>=Span ? 2 : 4) || item.Count>80000 ||
                            item.Offset > src.Length - 24L * item.Count || style is not (1 or 2 or 3 or Rail)) throw new InvalidDataException();
                        entries.Add(item);
                    }
                    cells.Add(cell, entries);
                }
                if (input.BaseStream.Position != input.BaseStream.Length) throw new InvalidDataException();
                files.Add(path); Reused = true; return;
            }
            catch (Exception e) when (e is IOException or ArgumentException or InvalidDataException or UnauthorizedAccessException) { Roads = Bridges = RailBridges = 0; cells.Clear(); }
        }
        Index(path, false);
        string temp = key + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(folder);
            using (var outp = new BinaryWriter(File.Create(temp)))
            {
                outp.Write(Roads); outp.Write(Bridges); outp.Write(RailBridges); outp.Write(cells.Count);
                foreach (var (keyCell, entries) in cells)
                {
                    outp.Write(keyCell.Item1); outp.Write(keyCell.Item2); outp.Write(entries.Count);
                    foreach (var item in entries) { outp.Write(item.Offset); outp.Write(item.Count); outp.Write(item.Class); }
                }
            }
            File.Move(temp, key, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e); }
    }
    void Index(string path, bool taxi)
    {
        using var fs = File.OpenRead(path);
        using var mm = MemoryMappedFile.CreateFromFile(fs, null, 0, MemoryMappedFileAccess.Read, HandleInheritability.None, true);
        using var file = mm.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        long size = fs.Length;
        int id = files.Count;
        files.Add(path);
        var b = MapScratch<byte>.Pool.Rent((int)Min(2097152, size));
        try
        {
            long start = -1; int span = 0;
            int At(long p, int count)
            {
                if (p < 0 || p + count > size || count > b.Length) throw new InvalidDataException(Ui.T("无效道路数据段"));
                if (p < start || p + count > start + span)
                {
                    start = p;
                    span = file.ReadArray(start, b, 0, (int)Min(size - start, b.Length));
                    if (span < count) throw new EndOfStreamException();
                }
                return (int)(p - start);
            }
            int Read(long p) => BitConverter.ToInt32(b, At(p, 4));
            int Limit(long p, int max) { int v = Read(p); if (v < 0 || v > max) throw new InvalidDataException(Ui.T("路网长度越界")); return v; }
            long pos = taxi ? 51 : 64;
            At(0, (int)pos);
            if (taxi ? !b.AsSpan(36).StartsWith("t5::rn5file"u8) || Read(47) != 0 : !b.AsSpan(36).StartsWith("landscape4::lRoadNetwork"u8) || Read(60) != 5) return;
            string String()
            {
                int length = Limit(pos, 8192); pos += 4;
                string s = System.Text.Encoding.UTF8.GetString(b, At(pos, length), length); pos += length; return s;
            }
            int c = Limit(pos, 2048); pos += 4;
            var names = new string[c];
            for (int j = 0; j < c; j++) names[j] = String();
            int links = Limit(pos, 5000000); pos += 4;
            for (int j = 0; j < links; j++)
            {
                if (taxi) String();
                else pos += 16L + 8L * Limit(pos + 12, 512);
            }
            int segments = Limit(pos, 3000000); pos += 4;
            var styles = taxi ? [] : new byte[segments];
            for (int j = 0; j < segments; j++)
            {
                long orig = pos; int type; byte style;
                if (!taxi)
                {
                    if (Read(pos) != 6) throw new InvalidDataException(Ui.T("道路版本 ") + j);
                    int k = At(pos, 18); type = b[k + 5];
                    int pairs = Limit(pos + 14, 1024); pos += 18;
                    for (int t = 0; t < pairs * 2; t++) { int length = Limit(pos, 8192); pos += 4L + length; }
                    style = b[At(orig + 4, 1)] switch { 2 => 1, 1 => Rail, _ => 0 };
                }
                else
                {
                    type = Read(pos + 8); style = 4; pos += 32;
                }
                if (type < 0 || type >= names.Length) throw new InvalidDataException(Ui.F($"路网类型越界 {type} {j} {pos}"));
                string tag = names[type];
                if (taxi) { if (tag.StartsWith("vpp") || tag.StartsWith("runway")) style = 0; }
                else if (style != 0)
                {
                    if (tag.Contains("tunnel")) style = 0;
                    else if (style != Rail && (tag.Contains("motorway") || tag.Contains("6l") || tag.Contains("12l") || tag.Contains("4double"))) style = 3;
                    else if (tag.Contains("primary") || tag == "road" || tag.StartsWith("asphalt")) style = 2;
                }
                int n = Limit(pos, 80000);
                if (n < 4) throw new InvalidDataException(Ui.T("道路点数无效"));
                long first = pos + 4;
                pos = (taxi ? orig + 108L * n - 172 : first + 145L * n - 192);
                if (!taxi) styles[j]=style;
                if (style == 0) continue;
                Insert(first,n,style);
                if (taxi) Taxiways++; else Roads++;
            }
            if (taxi) { Airports++; return; }

            // RN4 stores the centreline *between* approach splines in a
            // separate junction table. Only accept marked span paths with
            // actual span sections and two known approaches. Never pair the
            // nearest road ends across water.
            int junctions = Limit(pos,3000000); pos+=4;
            for (int j=0; j<junctions; j++)
            {
                if (Read(pos)!=5) throw new InvalidDataException(Ui.F($"路网连接版本不支持 · {j}"));
                pos+=8L+4L*Limit(pos+4,4096);
                pos+=4L+Limit(pos,4096);
                int paths=Limit(pos,65536); pos+=4;
                for (int i=0; i<paths; i++)
                {
                    if (Read(pos)!=3) throw new InvalidDataException(Ui.F($"路网连接路径版本不支持 · {j}"));
                    int from=Read(pos+4), to=Read(pos+8);
                    int points=Limit(pos+12,80000);
                    long first=pos+16;
                    pos=first+24L*points+8;
                    bool bridge=b[At(pos,1)]==1;
                    int sections=Limit(pos+1,8192);
                    pos+=5L+32L*sections;
                    if (!bridge || sections==0 || points<2 || (uint)from>=styles.Length || (uint)to>=styles.Length) continue;
                    byte a=styles[from], z=styles[to];
                    if (a==0 || z==0 || (a==Rail)!=(z==Rail)) continue;
                    Insert(first,points,(byte)(Span|Max(a,z)));
                    if (a==Rail) RailBridges++; else Bridges++;
                }
                pos+=139; // junction metadata and transform
            }
            At(pos,0);
            void Insert(long first,int n,byte style)
            {
                int q = At(first, n * 24);
                double x0 = double.MaxValue, y0 = x0, x1 = double.MinValue, y1 = x1;
                for (int r = 0; r < n; r++, q += 24)
                {
                    double x = BitConverter.ToDouble(b, q), y = BitConverter.ToDouble(b, q + 16);
                    x0 = Min(x0, x); x1 = Max(x1, x); y0 = Min(y0, y); y1 = Max(y1, y);
                }
                if (!(x0 > -3e6 && y0 > -3e6 && x1 < 3e6 && y1 < 3e6) || x1 - x0 > 400000 || y1 - y0 > 400000) throw new InvalidDataException(Ui.T("路网位置越界"));
                var line = new Line(id, first, n, style);
                for (int x = Cell(x0); x <= Cell(x1); x++) for (int y = Cell(y0); y <= Cell(y1); y++)
                    {
                        if (!cells.TryGetValue((x, y), out var list)) cells[(x, y)] = list = [];
                        list.Add(line);
                    }
            }
        }
        finally { MapScratch<byte>.Pool.Return(b); }
    }
    static int Cell(double x) => (int)Floor(x / 4096);
    internal (double N, double E) Native(Geo g)
    {
        var (x, y) = Nav.Utm(g, (projection.cm + 183) / 6);
        return (y - (g.Lat < 0 ? 10000000 : 0) + projection.n, x - 500000 + projection.e);
    }
    internal int Visit(View v, CancellationToken ct, Action<Vector2, Vector2, byte> emit,
        Action<BridgeDeck>? deck = null)
    {
        var (n, e) = Native(v.Center);
        double r = v.Width * .76 + 70;
        var selection = new HashSet<Line>();
        for (int x = Cell(n - r); x <= Cell(n + r); x++) for (int y = Cell(e - r); y <= Cell(e + r); y++)
            {
                if (cells.TryGetValue((x, y), out var group)) foreach (var line in group)
                    {
                        int style = line.Class & ~Span;
                        if (style == 4 && v.Width > 42000 || (style is 1 or Rail) && v.Width > 74000) continue;
                        selection.Add(line);
                    }
            }
        int read = 0;
        foreach (var group in selection.GroupBy(a => a.File))
        {
            if(ct.IsCancellationRequested)return 0;
            // The selected splines are sorted by file offset. Read adjacent
            // ones together and skip sparse gaps, retaining the original order.
            using var fs = Records.Open(files[group.Key]);
            var lines = group.OrderBy(a => a.Offset).ToArray();
            for (int index=0; index<lines.Length;)
            {
                if(ct.IsCancellationRequested)return 0;
                int stop=index+1;
                long first=lines[index].Offset, end=first+24L*lines[index].Count;
                while(stop<lines.Length)
                {
                    var next=lines[stop];
                    long limit=next.Offset+24L*next.Count;
                    if(next.Offset-end>4096 || limit-first>131072) break;
                    end=Max(end,limit);
                    stop++;
                }
                int length=checked((int)(end-first));
                var b=MapScratch<byte>.Pool.Rent(length);
                try
                {
                    fs.Position = first;
                    fs.ReadExactly(b.AsSpan(0,length));
                    for(;index<stop;index++)
                    {
                        if ((read++ & 63) == 0 && ct.IsCancellationRequested)return 0;
                        var line=lines[index];
                        int offset=(int)(line.Offset-first);
                        Vector2 Point(int i) => new((float)(BitConverter.ToDouble(b,offset+i*24)-n),
                            (float)(BitConverter.ToDouble(b,offset+i*24+16)-e));
                        if ((line.Class & Span)!=0)
                        {
                            // Unlike a segment spline, a bridge path includes both
                            // end points. They must not be stripped as control points.
                            byte road = (byte)(line.Class & ~Span);
                            for (int j=1; j<line.Count; j++)
                            {
                                var left=Point(j-1); var right=Point(j);
                                if (Min(left.X,right.X)>r || Max(left.X,right.X)<-r ||
                                    Min(left.Y,right.Y)>r || Max(left.Y,right.Y)<-r) continue;
                                if (deck == null) emit(left,right,road);
                                else
                                {
                                    var span = BridgeDeck.Read(b,j,road,projection,offset);
                                    if (span.Intersects(v)) deck(span);
                                }
                            }
                            continue;
                        }
                        Vector2 a = Point(0), p = Point(1), q = Point(2);
                        for (int i = 3; i < line.Count; i++)
                        {
                            var d = Point(i);
                            if (Min(p.X, q.X) < r && Min(p.Y, q.Y) < r && Max(p.X, q.X) > -r && Max(p.Y, q.Y) > -r)
                            {
                                int steps = Clamp((int)Ceiling(Vector2.Distance(p, q) / Max(4.5, v.Width / 680)), 1, 24);
                                var prev = p;
                                for (int step = 1; step <= steps; step++)
                                {
                                    float t = step / (float)steps;
                                    var next = step == steps ? q : .5f * (2 * p + t * ((q - a) + t * ((2 * a - 5 * p + 4 * q - d) + t * (-a + 3 * p - 3 * q + d))));
                                    emit(prev, next, line.Class);
                                    prev = next;
                                }
                            }
                            a = p; p = q; q = d;
                        }
                    }
                }
                finally { MapScratch<byte>.Pool.Return(b); }
            }
        }
        return read;
    }
    internal static Func<Vector2,Vector2> LocalProjection(View v,int n,double north,double east,(int cm,double e,double n) projection)
    {
        double step = v.Width / (n - 1);
        // Project on a sparse lattice to retain the theatre convergence angle.
        int m = Max(2, (int)Ceiling(v.Width / 2400));
        double side = v.Width * 1.65, scale = m / side;
        var grid = new Vector2[(m + 1) * (m + 1)];
        for (int y = 0; y <= m; y++) for (int x = 0; x <= m; x++)
            {
                var g = Nav.Unproject(east + (x - m * .5) / scale, north + (y - m * .5) / scale, projection);
                grid[y * (m + 1) + x] = new((float)(n / 2 + v.X(g) / step), (float)(n / 2 - v.Y(g) / step));
            }
        Vector2 Screen(Vector2 p)
        {
            double px = p.Y * scale + m * .5, py = p.X * scale + m * .5;
            int ix = Clamp((int)px, 0, m - 1), iy = Clamp((int)py, 0, m - 1);
            int k = iy * (m + 1) + ix;
            float u = (float)(px - ix), w = (float)(py - iy);
            return Vector2.Lerp(Vector2.Lerp(grid[k], grid[k + 1], u), Vector2.Lerp(grid[k + m + 1], grid[k + m + 2], u), w);
        }
        return Screen;
    }
    internal RoadStroke Prepare(View v, int n, CancellationToken ct, List<BridgeDeck> decks,double symbol)
    {
        var (north,east)=Native(v.Center);
        double step=v.Width/(n-1);
        var screen=LocalProjection(v,n,north,east,projection);
        var stroke=new RoadStroke(n,step,null,symbol);
        try
        {
            Visit(v,ct,(p,q,t)=>stroke.Include(screen(p),screen(q),t),decks.Add);
            return stroke;
        }
        catch { stroke.Dispose(); throw; }
    }
}

// RN4 traversal and pavement coverage only depend on the geographic frame.
// Run them alongside the height field. A cancelled frame must not return a
// rented coverage buffer while a worker is still writing into it.
internal sealed class RoadPass : IDisposable
{
    internal readonly List<BridgeDeck> Decks = [];
    internal readonly Task<RoadStroke?> Ready;
    internal RoadNetwork? Roads { get; private set; }
    public RoadPass(Atlas atlas, View v, int side, double symbol, CancellationToken ct)
    {
        Ready = Task.Run(async () =>
        {
            if(ct.IsCancellationRequested || !await SceneWorkers.Completed(atlas.Roads.WaitAsync(ct)).ConfigureAwait(false))return null;
            Roads = await atlas.Roads.ConfigureAwait(false);
            if(ct.IsCancellationRequested)return null;
            return Roads?.Prepare(v, side, ct, Decks, symbol);
        });
    }
    public void Dispose()
    {
        static void Release(Task<RoadStroke?> job)
        {
            if (job.IsCompletedSuccessfully) job.Result?.Dispose();
            else if (job.IsFaulted) System.Diagnostics.Trace.WriteLine(job.Exception);
        }
        if (Ready.IsCompleted) Release(Ready);
        else _ = Ready.ContinueWith(Release, CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}

// Build the union of the road surfaces before any shading. A cap at the
// end of a spline interval is interior pavement, never a new kerb.
internal sealed class RoadStroke : IDisposable
{
    readonly int n;
    CoverageMask<int> coverage;
    bool retained;
    byte[]? types;
    readonly float[] radius,opacity;
    readonly int[] left,right;
    int verge;
    internal int Segments {get;private set;}
    public RoadStroke(int width,double step,GroundField? field,double symbol=1)
    {
        n=width;types=field?.Types;
        coverage = new(n);
        left=new int[n];right=new int[n];Array.Fill(left,n);
        radius=[0,(float)Max(.45*symbol,1.9/step),(float)Max(.75*symbol,3.25/step),(float)Max(symbol,6.25/step),(float)Max(.56,.32/step),(float)Max(.50,2.0/step)];
        verge = step < 1.3 && types != null ? Max(1,(int)Round(.86 / step)) : 0;
        float fade=(float)Clamp(12/step,.48,1);
        opacity=[0,.78f*fade,.91f*fade,.98f*fade,.98f*fade,.86f*fade];
    }
    internal void Attach(View v, GroundField? field, List<BridgeDeck> decks)
    {
        types = field?.Types;
        if (types == null) return;
        double step = v.Width / (n - 1);
        verge = step < 1.3 ? Max(1, (int)Round(.86 / step)) : 0;
        if (step < 1.8) foreach (var deck in decks) TrimApproach(v, deck);
    }
    // The latest static sheet may keep one completed mask for relighting.
    // Remove the buffer from the pool before sharing it. All later readers
    // have their own destination pixels and only read the coverage arrays.
    internal RoadStroke Retain()
    {
        retained=true;
        return this;
    }
    public void Dispose(){if(!retained){coverage=null!;types=null;}}
    internal void Include(Vector2 a,Vector2 b,byte style)
    {
        var d=b-a;float len=d.LengthSquared();
        if(len<.0001f)return;
        float r=radius[style]+.65f,rr=r*r,inv=1/len;
        int x0=Max(0,(int)Floor(Min(a.X,b.X)-r)),x1=Min(n-1,(int)Ceiling(Max(a.X,b.X)+r));
        int y0=Max(0,(int)Floor(Min(a.Y,b.Y)-r)),y1=Min(n-1,(int)Ceiling(Max(a.Y,b.Y)+r));
        if(x0>x1||y0>y1)return;
        Segments++;
        for(int y=y0;y<=y1;y++){
            left[y]=Min(left[y],x0);right[y]=Max(right[y],x1);
            for(int x=x0;x<=x1;x++){
                var delta=new Vector2(x,y)-a;
                float sq=(delta-d*Clamp(Vector2.Dot(delta,d)*inv,0,1)).LengthSquared();
                if(sq>=rr)continue;
                // Depth into pavement, then a deterministic class tie break.
                int mask=((int)((r-MathF.Sqrt(sq))*1024)<<3)|style;
                ref int hit=ref coverage.At(x,y);
                hit=Max(hit,mask);
            }
        }
    }
    // Surface5 also marks the near-vertical embankment faces as road.
    // Keep every RN4 segment, and suppress only the excess surface tint
    // on the shoulders at the two ends of a confirmed span.
    internal bool ShowSurface(int k) => coverage.Read(k)>=0;
    internal void TrimApproach(View v,BridgeDeck deck)
    {
        if (deck.Style==RoadNetwork.Rail) return;
        double scale=(n-1)/v.Width;
        double dx=v.X(deck.B)-v.X(deck.A), dy=v.Y(deck.A)-v.Y(deck.B);
        double len=Sqrt(dx*dx+dy*dy);
        dx/=len; dy/=len;
        double half=deck.Half*scale, extent=half*3.5;
        Trim(deck.A,1); Trim(deck.B,-1);
        void Trim(Geo at,int sign)
        {
            double x=n/2+v.X(at)*scale, y=n/2-v.Y(at)*scale;
            int x0=Max(0,(int)Floor(x-extent)), x1=Min(n-1,(int)Ceiling(x+extent));
            int y0=Max(0,(int)Floor(y-extent)), y1=Min(n-1,(int)Ceiling(y+extent));
            for(int j=y0;j<=y1;j++) for(int i=x0;i<=x1;i++)
            {
                int k=j*n+i;
                if (coverage.Read(k)!=0 || (types![k]&GroundField.Road)==0) continue;
                double along=sign*((i-x)*dx+(j-y)*dy);
                if (along < -half*2.5 || along>half*2.5) continue;
                double side=Abs((i-x)*dy-(j-y)*dx);
                double apron=half+scale*.42+Max(0,-along)*.24;
                if (side>apron && side<half*3.3) coverage.At(i,j)=-1;
            }
        }
    }
    internal void Composite(CancellationToken ct, int[] output, bool daylight = false, bool moon = false)
    {
        bool xInside(int k,int y) => y>=verge && y<n-verge && k-y*n>=verge && k-y*n<n-verge;
        // Every row has a disjoint destination. Keep the scalar path for
        // small overlays and preserve the per-pixel class / verge rules.
        if(n<1024 || Segments<128 || SceneWorkers.Foreground<3)
        {
            for(int y=0;y<n;y++)Row(y);
            return;
        }
        int chunks=(n+47)/48;
        SceneWorkers.ForRows(0,chunks,SceneWorkers.Options(ct,chunks,50),part=>
        {
            for(int y=part*48,end=Min(n,y+48);y<end;y++)Row(y);
        });
        void Row(int y)
        {
            if(ct.IsCancellationRequested)return;
            for(int i=y*n+left[y],end=y*n+right[y];i<=end;i++){
                int mask=coverage.Read(i);if(mask<=0)continue;
                int t=mask&7;
                byte kind=types?[i]??8;
                if((kind&15)==0||t!=4&&(kind&GroundField.Pavement)!=0)continue;
                double margin=(mask>>3)/1024d;
                double half=radius[t],dist=Max(0,half+.65-margin);
                int overview=t switch{RoadNetwork.Rail=>0x97877b,4=>0xecc066,3=>0xf0cc92,2=>0xdfcda4,_=>0xcabfa8};
                if (daylight) overview=t switch { RoadNetwork.Rail=>0x85868f,4=>0xe9c376,3=>0xfffbeb,_=>0xffffff };
                int color=overview;
                double strength=daylight ? t==1 ? .89 : 1 : opacity[t];
                if (t==RoadNetwork.Rail && half>1.15)
                {
                    double track=Clamp(.55+.035*half-Abs(dist-half*.37),0,1);
                    color=Airfield.Mix(0x83786b,0x363b3d,track);
                }
                else if(t!=4&&half>1.15){
                    double near=Clamp((half-1.15)/1.75,0,1);
                    double edge=margin-.65;
                    var asphalt=t==3?0x535c61:t==2?0x626a6c:0x757974;
                    // White verge inside a muted shoulder. Mark arterial
                    // centre lines only when there are enough screen samples.
                    var paved=Airfield.Mix(0xa19d8b,asphalt,Clamp(edge-half*.11+.5,0,1));
                    if(half>3.6){
                        double stripe=Clamp(.5+half*.02-Abs(edge-half*.18),0,1);
                        paved=Airfield.Mix(paved,0xe4e2cf,stripe*(t==1?.35:.84));
                        if(t==2)paved=Airfield.Mix(paved,0xf2d491,.9*Clamp(.5+.025*half-dist,0,1));
                        if(t==3)paved=Airfield.Mix(paved,0xffda86,.9*Clamp(.5+.015*half-Abs(dist-half*.052),0,1));
                    }
                    // Don't draw an end cap through a DCS junction. A stripe
                    // in the middle of a wide expanse of asphalt is not a kerb.
                    if (verge>0 && edge<half*.28 && xInside(i,y) &&
                        ((kind & types![i-verge] & types[i+verge] & types[i-n*verge] & types[i+n*verge]) & GroundField.Road)!=0)
                        paved=asphalt;
                    color=Airfield.Mix(overview,paved,near);
                    strength+=near*(1-strength);
                }
                if(moon)color=Airfield.Mix(0x24364C,color,.25);
                output[i]=Airfield.Mix(output[i],color,strength*Clamp(margin/(daylight && half<=1.15 ? .96 : 1.30),0,1));
            }
        }
    }
}
