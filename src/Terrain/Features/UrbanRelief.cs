using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

// Project the same instance surfaces into the ground texture for the printed
// plan view, and shade the footprints on the 3D chart. The lighting is for
// legibility and does not simulate the mission time of day.
internal sealed partial class UrbanRelief(int n, double span, bool flat, Sky? sky = null)
{
    readonly byte[] mask = new byte[n * n];
    readonly double scale = (n - 1d) / span;
    readonly List<(Point p, int colour, double radius)>? pools = !flat && sky?.Mode == MapLight.Moon ? [] : null;

    // Match the distant settlement tint at street scale. Place the glow at
    // the perimeter of an actual footprint, independent of camera, mesh LOD
    // and time. These are map accents, not game objects or facade details.
    internal void Settlement(CityScene.Instance s, Point3D origin, Vector3D x, Vector3D z)
    {
        if (pools == null) return;
        int signature = unchecked((int)s.North * 37 + (int)s.East * 433);
        double height = (s.Max.Y - s.Min.Y) * x.Length;
        if (((signature & 7) > 4 && height < 28) || height < 2.5) return;
        var centre = origin + x * ((s.Min.X + s.Max.X) * .5) + z * ((s.Min.Z + s.Max.Z) * .5);
        var side = x * ((s.Max.X - s.Min.X) * .5);
        var front = z * ((s.Max.Z - s.Min.Z) * .5);
        if ((signature & 8) != 0) (side, front) = (front, side);
        if ((signature & 16) != 0) front = -front;
        double reach = Clamp(13 + height * .127, 14, 34);
        var verge = front * (1 + Min(.5, 2 / Max(1, front.Length)));
        int colour = (signature & 3) switch { 0 => 0xffebcb, 1 => 0xffc077, _ => 0xfbaf60 };
        double bias = ((signature >> 6 & 31) - 15.5) * .047;
        pools.Add((ToPlan(centre + verge + side * bias), colour, reach));
        if (height > 70) pools.Add((ToPlan(centre - verge - side * bias), 0xffddac, reach * .85));
    }

    internal void GroundGlow(int[] pixels, byte[] kinds, CancellationToken ct)
    {
        if (pools == null) return;
        foreach (var (p, colour, reach) in pools)
        {
            if(ct.IsCancellationRequested)return;
            int ix = (int)Round(p.X), iy = (int)Round(p.Y);
            if (ix < 0 || ix >= n || iy < 0 || iy >= n || !Land(iy * n + ix)) continue;
            double radius = Clamp(reach * scale, 2.3, 36);
            double core = Min(radius * .52, Max(1.35, Min(6, radius * .24)));
            double spread = 1 / (radius * radius), sharp = 1 / (core * core);
            int r = (int)Ceiling(radius);
            for (int j = Max(0, iy - r); j <= Min(n - 1, iy + r); j++)
                for (int i = Max(0, ix - r); i <= Min(n - 1, ix + r); i++)
                {
                    double d = (j - p.Y) * (j - p.Y) + (i - p.X) * (i - p.X);
                    double halo = 1 - d * spread;
                    int k = j * n + i;
                    if (halo <= 0 || !Land(k)) continue;
                    double alpha = .72 * Max(0, 1 - d * sharp) + .27 * halo * halo * halo;
                    pixels[k] = Airfield.Mix(pixels[k], colour, alpha);
                }
        }
        bool Land(int k) => (kinds[k] & (15 | GroundField.Pavement)) == GroundField.Land;
    }
    internal void Face(Point3D a, Point3D b, Point3D c, double baseZ, bool roof)
    {
        if (flat && roof) Fill(ToPlan(a), ToPlan(b), ToPlan(c), 2);
        if (!flat && Max(a.Z, Max(b.Z, c.Z)) > baseZ + .1) Fill(ToShadow(a, baseZ), ToShadow(b, baseZ), ToShadow(c, baseZ), 1);
    }
    Point ToPlan(Point3D p) => new(n / 2 + p.X * scale, n / 2 - p.Y * scale);
    Point ToShadow(Point3D p, double surface)
    {
        var rig = sky ?? Sky.For(MapLight.Dusk);
        double offset = Max(0, p.Z - surface) * .70710678 * scale / rig.Lift;
        return new(n / 2 + p.X * scale + offset * rig.X, n / 2 - p.Y * scale + offset * rig.Y);
    }
    void Fill(Point a, Point b, Point c, byte type)
    {
        if (a.Y > b.Y) (a, b) = (b, a);
        if (b.Y > c.Y) (b, c) = (c, b);
        if (a.Y > b.Y) (a, b) = (b, a);
        if (c.Y <= a.Y) return;
        int first = Max(0, (int)Ceiling(a.Y)), end = Min(n, (int)Ceiling(c.Y));
        double slope = (c.X - a.X) / (c.Y - a.Y);
        for (int y = first; y < end; y++)
        {
            double left = a.X + (y - a.Y) * slope;
            double right = y < b.Y ? a.X + (y - a.Y) * (b.X - a.X) / (b.Y - a.Y) : b.X + (y - b.Y) * (c.X - b.X) / (c.Y - b.Y);
            if (left > right) (left, right) = (right, left);
            int x0 = Max(0, (int)Ceiling(left)), x1 = Min(n, (int)Ceiling(right));
            if (x1 > x0) mask.AsSpan(y * n + x0, x1 - x0).Fill(type);
        }
    }
    internal void Paint(int[] pixels,CancellationToken token)
    {
        int shade=sky?.Mode==MapLight.Moon ? 0x030C1C : 0x10223A;
        SceneWorkers.ForRows(1,n-1,SceneWorkers.Options(token,n,48),y=>
        {
            int end=Min(mask.Length-n-1,(y+1)*n);
            for(int k=Max(n+1,y*n);k<end;k++)
            {
                if(mask[k]==0)continue;
                int around=mask[k-1]+mask[k+1]+mask[k-n]+mask[k+n];
                if(flat)pixels[k]=Airfield.Mix(pixels[k],around<8?0x99a1a5:0xd4d4d0,.94);
                else pixels[k]=Airfield.Mix(pixels[k],shade,.12+.068*around);
            }
        });
    }
}
