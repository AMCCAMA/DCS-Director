using System.Windows.Media.Media3D;
using static System.Math;
using FloatLanes = System.Numerics.Vector<float>;
namespace Director;

// Artistic lighting for the chart only. Azimuth is clockwise from true north.
// It does not write the mission clock or claim to reproduce DCS ephemerides.
public enum MapLight { Dusk, Day, Dawn, Moon }

internal sealed class Sky
{
    internal readonly MapLight Mode;
    internal readonly int X, Y;
    internal readonly float Lift, Gain, Softness;
    internal readonly Color Ambient, Key, Haze;
    internal readonly int Sea, Lake, River, Bank;
    internal readonly int[] Water;
    internal readonly string Name;
    internal readonly int Degrees;
    internal int Bearing => X == 1 ? Y == 1 ? 315 : 225 : Y == 1 ? 45 : 135;
    static Color Rgb(int value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    Sky(MapLight mode, string name, int x, int y, int elevation, int ambient, int direct, int fog,
        int sea, int lake, int river, int bank, float softness)
    {
        Mode = mode; Name = name; X = x; Y = y; Degrees = elevation;
        Lift = (float)Tan(elevation * Nav.Rad); Gain = 1 / MathF.Sqrt(1 + Lift * Lift);
        Ambient = Rgb(ambient); Key = Rgb(direct); Haze = Rgb(fog); Softness = softness;
        Sea = sea; Lake = lake; River = river; Bank = bank;
        Fog = FogBrush(fog); Water = [0, Sea, Lake, Sea, River, Sea, Lake, Sea];
    }
    internal Vector3D Direction => new(X * .7071, -Y * .7071, -Lift);
    static readonly Sky[] Rigs = [
        new(MapLight.Dusk,"黄昏",1,1,17,0x837e8b,0xffcc7c,0x5b6680,0x14435c,0x275e79,0x417f9a,0x388598,23),
        new(MapLight.Day,"白天",1,-1,50,0x9da3b1,0xfff6dd,0x95bad1,0x155e83,0x288ba5,0x50a8c0,0x5dcbce,14),
        new(MapLight.Dawn,"晨曦",-1,-1,13,0x7d7792,0xffb692,0xb28e9a,0x334969,0x556591,0x828db6,0x7ba9b5,33),
        new(MapLight.Moon,"月夜",-1,1,31,0x213352,0x85a6dc,0x142950,0x081d34,0x153352,0x315275,0x2a5370,15)
    ];
    internal static Sky For(MapLight mode) => Rigs[(int)mode];
    internal readonly Brush Fog;
    static Brush FogBrush(int fog)
    {
        var gradient = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(0, 1) };
        var c = Rgb(fog);
        foreach (var (stop, alpha) in new[] { (0d, 101), (.25, 32), (.71, 0) })
        {
            c.A = (byte)alpha; gradient.GradientStops.Add(new(c, stop));
        }
        gradient.Freeze(); return gradient;
    }
    internal int Illuminate(int color, double sx, double sy, double shade)
    {
        double d = Clamp((Lift + .707 * (X * sx + Y * sy)) * Gain / Sqrt(1 + sx * sx + sy * sy), 0, 1) * (1 - shade * .87);
        // Contour charts and imagery already carry relief shading. Reserve
        // highlight headroom on pale rock and desert so contour intervals
        // survive the daylight pass. Scale RGB together to retain hue.
        double exposure = Mode == MapLight.Day ? 1d / 258 : 1d / 220;
        double r = (color >> 16 & 255) * (Ambient.R + Key.R * d * .92) * exposure;
        double g = (color >> 8 & 255) * (Ambient.G + Key.G * d * .92) * exposure;
        double b = (color & 255) * (Ambient.B + Key.B * d * .92) * exposure;
        double peak = Max(r, Max(g, b));
        if (peak > 202)
        {
            double shoulder = (202 + 53 * (peak - 202) / (peak - 149)) / peak;
            r *= shoulder; g *= shoulder; b *= shoulder;
        }
        return (int)r << 16 | (int)g << 8 | (int)b;
    }
    internal void Horizon(float[] smooth, float[] horizon, int n, double step, CancellationToken ct)
    {
        // Trace light along the two horizontal map axes. The previous row
        // stores the greatest intervening height reduced by the ray's fall.
        float drop = (float)(step * 1.41421356237 * Lift);
        int start = Y > 0 ? 0 : n - 1;
        Array.Fill(horizon, float.NegativeInfinity, start * n, n);
        int edge=X>0?0:n-1;
        for(int j=1;j<n;j++)horizon[(start+j*Y)*n+edge]=float.NegativeInfinity;

        // Rays on adjacent diagonals never depend on each other. Shift the
        // interval by X for every row, keeping contiguous SIMD reads. Each
        // sample uses the same predecessor and rounding as the serial scan.
        int bands=n>=1537 && SceneWorkers.Foreground>=4 ? SceneWorkers.Count(n/160,45) : 1;
        int first=X>0?1-n:0, total=2*n-1;
        void Sweep(int band)
        {
            int a=first+band*total/bands,b=first+(band+1)*total/bands;
            int d=Y*n+X;
            for(int j=1;j<n;j++)
            {
                if((j&63)==0 && ct.IsCancellationRequested)return;
                int row=(start+j*Y)*n;
                int k=row+Max(X>0?1:0,a+j*X);
                int end=row+Min(n-(X<0?1:0),b+j*X);
                if(System.Numerics.Vector.IsHardwareAccelerated)
                    for(;k<=end-FloatLanes.Count;k+=FloatLanes.Count)
                    {
                        var above=System.Numerics.Vector.Max(new FloatLanes(horizon,k-d),new FloatLanes(smooth,k-d));
                        (above-new FloatLanes(drop)).CopyTo(horizon,k);
                    }
                for(;k<end;k++)horizon[k]=Max(horizon[k-d],smooth[k-d])-drop;
            }
        }
        if(bands>1)SceneWorkers.ForRows(0,bands,SceneWorkers.Options(ct,bands),Sweep);
        else Sweep(0);
    }
}
