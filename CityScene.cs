using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;
using static System.Math;

namespace Director;

// Local read-only scene references. Nothing from the model library is exported
// or stored in the application cache. All coordinates stay in DCS metres until
// the final conversion to the chart projection.
internal sealed partial class CityScene
{
    internal readonly record struct Instance(string Name, double North, double East, double Alt, Vector3D X, Vector3D Z, Vector3D Min, Vector3D Max, CityModel Shape);
    sealed record Block(float N0, float E0, float N1, float E1, int Count, long P, long Tags, long Scales, long Axes, Point3D Origin);
    readonly record struct Definition(string Name, Vector3D Min, Vector3D Max, CityModel Model);
    readonly string file;
    readonly (int cm, double e, double n) projection;
    readonly Definition?[] kinds;
    readonly List<Block> blocks = [];
    internal int Models => kinds.Count(x => x != null);
    internal int Blocks => blocks.Count;
    internal bool Supports(string name) => kinds.Any(k => k.HasValue && k.Value.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    internal static int I(byte[] b, int i) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(i));
    internal static float F(byte[] b, int i) => BitConverter.ToSingle(b, i);
    internal static Vector3D V(byte[] b, int i) => new(F(b, i), F(b, i + 4), F(b, i + 8));
    internal static long Pointer(byte[] b, int p, long end, int size)
    {
        long pos = b.LongLength + (BitConverter.ToInt64(b, p) & 0xffffffffffffL);
        if (pos < b.LongLength || size < 0 || pos > end - size) throw new InvalidDataException(Ui.T("城市数据偏移越界"));
        return pos;
    }
    internal static byte[] Index(FileStream f, ReadOnlySpan<byte> tag, int version)
    {
        var head = new byte[70]; f.ReadExactly(head);
        long len = BitConverter.ToInt64(head, 8);
        if (len < 70 || len > 192 * 1024 * 1024 || len > f.Length || !head.AsSpan(36).StartsWith(tag) || I(head, 36 + tag.Length) != version) throw new InvalidDataException(Ui.T("不支持的场景格式"));
        var b = GC.AllocateUninitializedArray<byte>((int)len); f.Position = 0; f.ReadExactly(b); return b;
    }
    internal static CityScene? Open(string region)
    {
        foreach (var root in Gazetteer.Roots())
        {
            string folder = Path.Combine(root, "Mods", "terrains", region);
            var path = Path.Combine(folder, "Scenes", region + ".scn5");
            if (!File.Exists(path)) continue;
            return new CityScene(region, path, folder);
        }
        return null;
    }
    CityScene(string region, string path, string folder)
    {
        file = path; projection = Nav.Projection(region);
        using var f = File.OpenRead(path);
        var b = Index(f, "landscape5::Scene5File"u8, 9);
        int count = I(b, 62); if (count < 1 || count > 500000) throw new InvalidDataException();
        var names = new string[count];
        int pos = 66;
        for (int i = 0; i < count; i++)
        {
            int n = I(b, pos); pos += 4;
            if (n < 0 || n > 4096 || pos + n > b.Length) throw new InvalidDataException();
            names[i] = Encoding.UTF8.GetString(b, pos, n).TrimEnd('\0'); pos += n;
        }
        if (I(b, pos) != count || pos + 4L + count * 24L > b.Length) throw new InvalidDataException();
        pos += 4;
        kinds = new Definition?[count];
        var library = CityModel.Catalog(folder, names);
        for (int i = 0; i < count; i++, pos += 24)
        {
            if (!library.TryGetValue(names[i], out var model)) continue;
            var lo = V(b, pos); var hi = V(b, pos + 12);
            if (hi.Y > 1.9 && hi.Y < 1500 && hi.X - lo.X > 2 && hi.Z - lo.Z > 2 && hi.X - lo.X < 1500 && hi.Z - lo.Z < 1500)
                kinds[i] = new(names[i], lo, hi, model);
        }
        while (pos < b.Length)
        {
            int skip = b.AsSpan(pos).IndexOf("TYPE_OPTIONS"u8);
            if (skip < 0) break;
            int i = pos + skip - 211; pos += skip + 12;
            if (i < 0 || i + 327 > b.Length || !b.AsSpan(i + 293, 4).SequenceEqual("AXIS"u8)) continue;
            int n = I(b, i + 164), m = I(b, i + 323);
            if (n < 1 || n > 1000000 || I(b, i + 189) != 12 * n || I(b, i + 231) != 4 * n || I(b, i + 305) != 12 * n || m < 1 || m > count || i + 327L + 4 * m > b.Length) continue;
            bool found = false;
            for (int r = 0; r < m; r++)
            {
                int idx = I(b, i + 327 + r * 4);
                if ((uint)idx < count && kinds[idx] != null) { found = true; break; }
            }
            if (!found || BitConverter.ToDouble(b, i + 120) != 1) continue;
            var origin = new Point3D(BitConverter.ToDouble(b, i + 96), BitConverter.ToDouble(b, i + 104), BitConverter.ToDouble(b, i + 112));
            if (!double.IsFinite(origin.X + origin.Y + origin.Z) || Abs(origin.X) > 3e6 || Abs(origin.Z) > 3e6) continue;
            blocks.Add(new(F(b, i + 132), F(b, i + 140), F(b, i + 144), F(b, i + 152), n,
                Pointer(b, i + 197, f.Length, 12 * n), Pointer(b, i + 239, f.Length, 4 * n), Pointer(b, i + 279, f.Length, 4 * n), Pointer(b, i + 313, f.Length, 12 * n), origin));
        }
    }

    (double n, double e) Native(Geo g)
    {
        var (e, n) = Nav.Utm(g, (projection.cm + 183) / 6);
        return (n - (g.Lat < 0 ? 10000000 : 0) + projection.n, e - 500000 + projection.e);
    }
    // At regional scale a house is usually smaller than a pixel. Read positions
    // and categories only, without opening meshes, displacing roads or altering
    // the measurements. The displayed dots follow SCN5 origins, not random noise.
    internal readonly record struct Settlement(int Pixel, ushort Tag, byte Lit, double Opacity);
    internal List<Settlement>[]? District(View v, int n, CancellationToken token)
    {
        var (north,east)=Native(v.Center);
        var project=RoadNetwork.LocalProjection(v,n,north,east,projection);
        double range=v.Width*.76+180,step=v.Width/(n-1);
        var visible = blocks.Where(b => b.N0 <= north + range && b.N1 >= north - range &&
            b.E0 <= east + range && b.E1 >= east - range).ToArray();
        var points = new List<Settlement>[visible.Length];
        var options = SceneWorkers.Options(default,visible.Length,38);
        Parallel.For(0, visible.Length, options, () => Records.Open(file), (i, state, stream) =>
        {
            if(token.IsCancellationRequested){state.Stop();return stream;}
            var block = visible[i];
            var marks = points[i] = [];
            int count=block.Count;
            var buffer=MapScratch<byte>.Pool.Rent(16*count);
            try
            {
                stream.Position=block.Tags;stream.ReadExactly(buffer.AsSpan(0,4*count));
                stream.Position=block.P;stream.ReadExactly(buffer.AsSpan(4*count,12*count));
                for(int j=0;j<count;j++)
                {
                    if ((j & 4095) == 0 && token.IsCancellationRequested){state.Stop();break;}
                    ushort tag=BitConverter.ToUInt16(buffer,j*4);
                    if(tag>=kinds.Length || kinds[tag] is not {} def)continue;
                    var point=block.Origin+V(buffer,4*count+12*j);
                    if(!(Abs(point.X-north)<range && Abs(point.Z-east)<range))continue;
                    var p=project(new((float)(point.X-north),(float)(point.Z-east)));
                    int x=(int)Round(p.X),y=(int)Round(p.Y);
                    if(x<1||y<1||x>=n-1||y>=n-1)continue;
                    int k=y*n+x;
                    double size=Max(def.Max.X-def.Min.X,def.Max.Z-def.Min.Z);
                    double opacity=Clamp(.38+size/step,.38,1)*Clamp((200000-v.Width)/65000,0,1);
                    byte lit=(byte)(((int)point.X*37+(int)point.Z*433+tag)&7);
                    marks.Add(new(k, tag, lit, opacity));
                }
            }
            finally { MapScratch<byte>.Pool.Return(buffer); }
            return stream;
        }, stream => stream.Dispose());
        return token.IsCancellationRequested ? null : points;
    }

    // Different blocks can land on the same pixel. Composite in source order,
    // after terrain shading, so rooftop tints and moonlit windows stay identical.
    internal static void PaintDistrict(List<Settlement>[] points, int n, byte[] types,
        int[]? daylight, int[]? sun, CancellationToken token, Sky sky)
    {
        foreach (var marks in points)
        {
            if(token.IsCancellationRequested)return;
            foreach (var (k,tag,lit,opacity) in marks)
            {
                if ((types[k]&~GroundField.Line)!=GroundField.Land) continue;
                if(daylight!=null)daylight[k]=Airfield.Mix(daylight[k],0x909aab,opacity*.78);
                if(sun!=null)
                {
                    int back=k+sky.Y*n+sky.X;
                    if((types[back]&15)==GroundField.Land)
                        sun[back]=Airfield.Mix(sun[back],0x122233,.72*opacity);
                    if(sky.Mode==MapLight.Moon)
                    {
                        // Warm points indicate settlement density from the
                        // installed scene. They are not mission light states.
                        if(lit>4){sun[k]=Airfield.Mix(sun[k],0x566983,.54*opacity);continue;}
                        for(int j1=-1;j1<=1;j1++)for(int i1=-1;i1<=1;i1++)
                        {
                            int near=k+j1*n+i1;
                            if((types[near]&15)!=GroundField.Land)continue;
                            int d=i1*i1+j1*j1;
                            int window=lit==0?0xffebbe:0xf7b465;
                            sun[near]=Airfield.Mix(sun[near],window,opacity*(d==0?.99:d==1?.21:.085));
                        }
                    }
                    else
                    {
                        int roof=sky.Mode==MapLight.Day?(tag%2==0?0xffebcb:0xb78571)
                            :((tag&1)==0?0xffcb8d:0xcd8054);
                        sun[k]=Airfield.Mix(sun[k],roof,opacity);
                    }
                }
            }
        }
    }
    // Exact readback for chart validation, independent of display budgets.
    internal List<Building> Query(View view, CancellationToken token)
    {
        var result=new List<Building>();
        var (north,east)=Native(view.Center);
        double range=view.Width*.76+250;
        using var stream=Records.Open(file);
        foreach(var block in blocks)
        {
            if(block.N0>north+range || block.N1<north-range || block.E0>east+range || block.E1<east-range)continue;
            token.ThrowIfCancellationRequested();
            foreach(ref readonly var item in ReadLots(block,stream,token).AsSpan())
            {
                if(Abs(item.North-north)>range || Abs(item.East-east)>range)continue;
                var h=Exact(item);
                if(Abs(view.X(h.At))<=view.Width*.5 && Abs(view.Y(h.At))<=view.Width*.5)result.Add(h);
            }
        }
        return result;
    }
    internal (Vector3D X, Vector3D Y, Vector3D Z) Frame(Instance s, Geo at, View v)
    {
        // The two horizontal axes may tilt. Preserve the game's local origin,
        // including offset roofs and any foundation above or below the terrain.
        var east = Nav.Unproject(s.East + 50, s.North, projection);
        var north = Nav.Unproject(s.East, s.North + 50, projection);
        double dx = v.X(at), dy = v.Y(at);
        var n = new Vector3D((v.X(north) - dx) / 50, (v.Y(north) - dy) / 50, 0);
        var e = new Vector3D((v.X(east) - dx) / 50, (v.Y(east) - dy) / 50, 0);
        Vector3D Convert(Vector3D a) => a.X * n + a.Z * e + new Vector3D(0, 0, a.Y);
        return (Convert(s.X), Convert(Vector3D.CrossProduct(s.Z, s.X) / s.X.Length), Convert(s.Z));
    }
}
