using System.Runtime.CompilerServices;
using static System.Math;
namespace Director;

public partial record Terrain
{
    // Start table initialisation and JIT compilation once, while the first
    // atlas is opening its local files. Loading this is optional: the same
    // methods also initialise normally on runtimes without a JIT.
    static readonly Lazy<Task> initialise = new(() => Task.Run(() =>
    {
        try
        {
            RuntimeHelpers.RunClassConstructor(typeof(MapPalette).TypeHandle);
            if (RuntimeFeature.IsDynamicCodeCompiled &&
                typeof(MapPalette).GetMethod(nameof(MapPalette.Surface)) is { } surface)
                RuntimeHelpers.PrepareMethod(surface.MethodHandle);
        }
        catch (NotSupportedException) { }
    }));
    internal static void PreparePalette() => _ = initialise.Value;
}

// World-locked variations of surface colour, never offsets to height or
// to the geographic masks. Frequencies below the current texel are faded.
// Light and shadow are cartographic, independent of the mission clock.
internal sealed class MapPalette
{
    public static readonly int[] DayWater = [0, 0x70c5f7, 0x65baf7, 0x70c5f7, 0x57b2fb, 0x70c5f7, 0x65baf7, 0x70c5f7];
    readonly Sky sky;
    static readonly int[] green = TerrainColors.Ramp((-500, 0xb1cf90), (0, 0xc0df94), (300, 0xafda87), (840, 0x95c47a),
        (1520, 0x8cb77a), (2030, 0xbfc483), (2410, 0xe2c88f), (2920, 0xe7c69a), (3400, 0xded3bd), (4220, 0xf9f7ef));
    static readonly int[] steppe = TerrainColors.Ramp((-500, 0xd8cfaa), (0, 0xf3e1ba), (370, 0xf0d8a4), (780, 0xe6c38e),
        (1230, 0xd9b589), (2100, 0xc19c7e), (2730, 0xc7b4a3), (3500, 0xe8ddcf), (4320, 0xfcf9f4));
    static readonly int[] islands = TerrainColors.Ramp((-100, 0xcbe9a3), (0, 0xc1e499), (105, 0x99d688), (240, 0x70b681),
        (360, 0x96bf78), (500, 0xcac688), (820, 0xd9bd93));
    static readonly int[] mountain = TerrainColors.Ramp((-500, 0x435330), (0, 0x68723b), (260, 0x647337), (750, 0x526b31),
        (1420, 0x446631), (1850, 0x5b742f), (2160, 0x7d823b), (2440, 0x908348), (2830, 0x89745e),
        (3240, 0x807472), (3610, 0x90888b), (4020, 0xb1b4bd), (4570, 0xdce0e5));
    static readonly int[] desert = TerrainColors.Ramp((-500, 0x86764e), (0, 0xc4a16d), (380, 0xb68e5c), (950, 0xab8157),
        (1600, 0x986646), (2400, 0x835f4c), (2900, 0x948374), (3710, 0xaea9ae), (4410, 0xe6ecf2));
    static readonly int[] tropics = TerrainColors.Ramp((-100, 0x718044), (0, 0x698040), (130, 0x46612e), (280, 0x47682b),
        (420, 0x807a43), (600, 0xa68b68));
    readonly int[] day, sun;
    readonly bool dry, natural;
    readonly double x0, y0, dx, dy;
    readonly float smallFold, zoneAmount, broadAmount, grainAmount, fineAmount, fieldAmount;
    public MapPalette(View v, string theatre, double step, Sky sky,bool natural=false)
    {
        this.sky = sky;
        this.natural=natural;
        dry = theatre is "Syria" or "PersianGulf";
        bool island = theatre is "MarianaIslands" or "MarianasWWII";
        day = dry ? steppe : island ? islands : green;
        sun = dry ? desert : island ? tropics : mountain;
        // Use a constant reference meridian scale per theatre. Panning
        // north/south must not translate the grain along the east axis.
        double scale = Nav.XScale(island ? 14 : dry ? 32 : 43);
        x0 = v.Center.Lon * scale; y0 = v.Center.Lat * Nav.M;
        dx = step * scale / Nav.XScale(v.Center.Lat); dy = -step;
        smallFold = (float)Clamp((26 - step) / 14, 0, 1);
        zoneAmount = (float)Clamp((95 - step) / 45, 0, 1);
        broadAmount = (float)Clamp((180 - step) / 120, 0, 1);
        grainAmount = (float)Clamp((37 - step) / 26, 0, 1);
        fineAmount = (float)Clamp((8 - step) / 5, 0, 1);
        fieldAmount = (float)Clamp((100 - step) / 70, 0, 1);
    }
    static readonly System.Collections.Concurrent.ConcurrentDictionary<(int[] Day,int[] Sun),int[]> tables = new();
    internal int[] Lookup(int[]? chart = null) => tables.GetOrAdd((chart ?? day,sun), pair =>
    {
        // Same scalar lookup tables as the CPU path. Offsets are part of
        // the contract with Shaders/Landscape.hlsl.
        int[] lut = new int[65536+2048+2*13001];
        Buffer.BlockCopy(values,0,lut,0,values.Length*4);
        Buffer.BlockCopy(wave,0,lut,values.Length*4,wave.Length*4);
        pair.Day.CopyTo(lut,67584);pair.Sun.CopyTo(lut,80585);
        return lut;
    });
    internal float[] Parameters(int n,string style,bool depth,bool plan,double step,int a,int b,int interval,bool zones)
    {
        return [n,style switch {"relief"=>0,"contour"=>1,"grid"=>2,_=>3},depth?1:0,plan?1:0,
            (float)step,a,b,interval, (float)x0,(float)y0,(float)dx,(float)dy,
            sky.X,sky.Y,sky.Lift,sky.Gain,sky.Softness,(float)sky.Mode,dry?1:0,zones?1:0,
            sky.Ambient.R,sky.Ambient.G,sky.Ambient.B,natural?1:0,sky.Key.R,sky.Key.G,sky.Key.B,0,0,0,0,0];
    }
    internal int DayTint(int height) => day[Clamp(height + 1000, 0, 13000)];
    static readonly float[] values = Values();
    static float[] Values()
    {
        var a = new float[65536];
        var random = new Random(17287);
        for (int i = 0; i < a.Length; i++) a[i] = random.NextSingle() * 2 - 1;
        return a;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Shade(int i, int j) => values[(i * 1811 + j * 36353) & 65535];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Noise(double x, double y)
    {
        int i = (int)Floor(x), j = (int)Floor(y);
        float u = (float)(x - i), v = (float)(y - j);
        u = u * u * (3 - 2 * u); v = v * v * (3 - 2 * v);
        float a = Shade(i, j), b = Shade(i, j + 1);
        a += (Shade(i + 1, j) - a) * u;
        b += (Shade(i + 1, j + 1) - b) * u;
        return a + (b - a) * v;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Rgb(float r, float g, float b) => Clamp((int)r, 0, 255) << 16 | Clamp((int)g, 0, 255) << 8 | Clamp((int)b, 0, 255);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Unit(float t) => Clamp(t, 0f, 1f);
    static readonly float[] wave = Enumerable.Range(0, 2048).Select(i => MathF.Sin(i * MathF.PI / 1024)).ToArray();
    // Directional wavelets aligned with the local fall line. Their value
    // and derivative shape the rock/forest shading only. The field remains
    // world anchored, independent of texture size and light direction.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static (float crest, float side) Fold(double x, double y, float nx, float ny, float warp)
    {
        int i = (int)Floor(x), j = (int)Floor(y);
        float a = (float)(x - i), b = (float)(y - j);
        float basePhase = (a * nx + b * ny) * 2900 + warp * 2048;
        int sa = (int)(basePhase + Shade(i, j) * 1024), sb = (int)(basePhase - nx * 2900 + Shade(i + 1, j) * 1024);
        int sc = (int)(basePhase - ny * 2900 + Shade(i, j + 1) * 1024), sd = (int)(basePhase - (nx + ny) * 2900 + Shade(i + 1, j + 1) * 1024);
        a = a * a * (3 - 2 * a); b = b * b * (3 - 2 * b);
        float wa = (1 - a) * (1 - b), wb = a * (1 - b), wc = (1 - a) * b, wd = a * b;
        return (wave[(sa + 512) & 2047] * wa + wave[(sb + 512) & 2047] * wb + wave[(sc + 512) & 2047] * wc + wave[(sd + 512) & 2047] * wd,
            wave[sa & 2047] * wa + wave[sb & 2047] * wb + wave[sc & 2047] * wc + wave[sd & 2047] * wd);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    (float crest, float incline, float plan) Erosion(double east, double north, float sx, float sy, float phase)
    {
        float inv = 1 / MathF.Sqrt(.0004f + sx * sx + sy * sy);
        float nx = sy * inv, ny = sx * inv;
        var (a, t) = Fold(east / 465, north / 465, nx, ny, phase * .11f);
        float twist = t * .41f;
        var (b, u) = Fold(east / 183, north / 183, nx + ny * twist, ny - nx * twist, t * .1f + phase * .07f);
        var (c, v) = Fold(east / 71, north / 71, nx, ny, u * .13f + t * .085f);
        float sun = (nx * sky.X - ny * sky.Y) * .70710678f;
        float crease = a * .57f + b * .34f + c * .23f * smallFold;
        float incline = -(t * .73f + u * .48f + v * .29f * smallFold);
        return (crease, incline * sun, incline * (nx - ny) * .70710678f);
    }
    public int WaterTint(byte kind, byte bank, double step, bool light)
    {
        int idx = kind & 7;
        if (idx == 0) idx = 4;
        int color = (light ? DayWater : sky.Water)[idx];
        if (bank == 255 || (kind & 3) == 0) return color;
        double t = Max(0, 1 - (bank - 1.5) * step / (3 * Clamp(370, step * 3, step * 60)));
        return Airfield.Mix(color, light ? 0xb7ebf7 : sky.Bank, t * t * (light ? .69 : .84));
    }
    public int Reflection(int water, int x, int y, float cover, byte kind, byte bank)
    {
        double east = x0 + x * dx, north = y0 + y * dy;
        float wind = Noise(east / 2027, north / 2041);
        float current = Noise(east / 464 + north * .0012, north / 360);
        float wavelet = grainAmount * Noise((east - north * .26) / 97, (north + east * .26) / 26);
        float light = Unit(.21f + .28f * wind + .18f * current + .12f * wavelet) * .255f * broadAmount;
        int reflection = sky.Mode switch
        {
            MapLight.Moon => 0x7f9cbc,
            MapLight.Dawn => 0xf8b899,
            MapLight.Day => 0x97d8e6,
            _ => 0xf9be82
        };
        if(natural && (kind & (GroundField.Sea|GroundField.Lake))!=0)
        {
            // Short wave trains in world metres. Do not put wave
            // highlights on narrow channels or over the shoreline.
            bool ocean=(kind&GroundField.Sea)!=0;
            double along=.82*east-.57*north,across=.57*east+.82*north;
            float swell=Noise(along/364+wind*.18,across/65+current*.44);
            float streak=Noise(along/127+current*.26,across/32+swell*.37)*grainAmount;
            float ripple=fineAmount>0 ? fineAmount*Noise(along/31+streak*.22,across/8.5+swell*.28) : 0;
            float normals=.45f*swell+.46f*streak+.58f*ripple+.22f*wavelet;
            float incidence=sky.X*(sky.X==sky.Y?1.08f:.95f);
            float lit=Unit(incidence*normals+.22f+.23f*current);
            float glitter=lit*lit;
            bool moon=sky.Mode==MapLight.Moon;
            light*=.79f;
            float gust=Unit(.59f+.52f*wind+.34f*current);
            light+=broadAmount*(.014f+.029f*normals+.015f*streak+gust*glitter*glitter*(moon?.32f:.22f));
            light=Unit(light)*(ocean?1:.81f);
            if(bank<255 && ocean)
            {
                // Let the existing coastal distance field fade into deep
                // water. Keep all shallows on the surveyed water side.
                double span=Min(650,-dy*71);
                double distance=Max(0,(bank-1.5)*(-dy/3));
                float shallows=Unit((float)(1-distance/span)+.12f*current+.075f*swell);
                int turquoise=moon ? 0x154661 : sky.Mode==MapLight.Day?0x1fb5b4:0x1d898c;
                float amount=shallows*shallows*Unit(.46f+.32f*wind-.16f*streak);
                water=Airfield.Mix(water,turquoise,amount);
                float foam=Unit(1-(float)distance/36f)*Unit(.26f+.56f*swell+.48f*streak+.52f*ripple);
                water=Airfield.Mix(water,moon?0x688cab:0xc0edeb,foam*.60f*grainAmount);
            }
        }
        int surface = Airfield.Mix(water, reflection, light * (1 - cover));
        cover *= broadAmount;
        return cover > .001f ? Airfield.Mix(surface, sky.Mode == MapLight.Moon ? 0x071526 : 0x102c44, cover * .54f) : surface;
    }
    // Even a first navigation frame shades millions of points. Avoid
    // running the cold, minimally optimised tier for most of that frame.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public (int day, int sun) Surface(int x, int y, float h, byte zone, float slope, float sx, float sy, float ridge,
        float shadeMask, float crease, float contour, bool depth, bool needPlan)
    {
        double east = x0 + x * dx, north = y0 + y * dy;
        float broad = Noise(east / 1417, north / 1417);
        float lightPool = broadAmount == 0 ? 0 : broadAmount * Noise((east + north * .37) / 217, (north - east * .37) / 217);
        float grain = grainAmount == 0 ? 0 : grainAmount * Noise(east / 28, north / 28);
        float fine = fineAmount == 0 ? 0 : fineAmount * Noise((east - north) / 8, (north + east) / 8);
        float fleck = lightPool * .41f + grain * .74f + fine * .54f;
        float scrub = Unit(.43f + broad * .58f + lightPool * .49f + grain * .16f);
        float plain = Unit(1 - slope * 8);
        float wooded = zoneAmount * ((zone & 8) != 0 ? 1 : 0);
        float built = zoneAmount * ((zone & 1) != 0 ? 1 : 0) * (.43f + Unit(.15f + scrub * .83f) * .55f);
        float field = fieldAmount * plain * (1 - wooded) * (1 - built * .35f) * (dry ? .10f : 1f);
        // Understated tonal patches on the plains. These are material
        // variations only, never used for boundaries or for map picking.
        float patch = 0;
        if (field > .01f)
        {
            double u = east * .922 + north * .386, v = north * .922 - east * .386;
            float first = Shade((int)Floor(u / 358), (int)Floor(v / 195));
            float small = Shade((int)Floor((u + v * .295) / 120), (int)Floor((v - u * .295) / 81));
            patch = field * (first * .76f + small * .38f) * ((zone & 2) != 0 ? 1 : .66f);
        }
        int level = Clamp((int)(h + 87 * broad + 89 * fleck) + 1000, 0, 13000);
        float talus = Unit((slope - .46f) * 1.72f + fleck * .24f + Unit((h - 2160) / 1400) * .5f);
        float trees = wooded * (.78f + scrub * .22f) * (1 - talus * .84f);
        float norm = sx * sx + sy * sy;
        float fold = Clamp(ridge * 1.8f + crease, -.7f, .7f);
        float rough = Unit(slope * 2.21f);
        float cliff = rough * broadAmount;
        float bank = 0, facet = 0, daySlope = 0;
        if (cliff > .095f)
        {
            var relief = Erosion(east, north, sx, sy, lightPool + grain * .23f + fine * .12f);
            bank = relief.crest * cliff; facet = relief.incline * cliff; daySlope = relief.plan * cliff;
        }
        int chart = 0;
        if (!depth || needPlan)
        {
            float key = (.735f * sx + .678f * sy) / MathF.Sqrt(.135f + norm);
            int p = day[level];
            if (trees > 0) p = Airfield.Mix(p, dry ? 0x9db67e : 0x69ad74, trees * .53);
            if (built > 0) p = Airfield.Mix(p, 0xd0d2c2, built * .49);
            if (talus > 0) p = Airfield.Mix(p, 0xd4bf9d, talus * .34 * Unit((3700 - h) / 710));
            float wash = key * .76f + fold * .9f - Unit(-key - .18f) * .12f + bank * .115f + daySlope * .31f;
            float hill = wash / (1 + .79f * MathF.Abs(wash));
            float speck = broad * 5 + patch * 21 + fleck * (4 + 2 * trees + 5 * talus);
            float dr = (p >> 16) + hill * 149 + speck * 1.24f;
            float dg = (p >> 8 & 255) + hill * 112 + speck * .74f;
            float db = (p & 255) + hill * 62 + speck * .42f;
            chart = Rgb(dr * contour, dg * contour, db * contour);
        }
        if (!depth) return (chart, chart);

        // In high quality the smoothly sampled vegetation layer provides
        // the cover. Avoid double shading its coarse polygon boundaries.
        if(natural){trees*=.08f;built*=.34f;patch*=.10f;}
        float vertical = Unit((h - 1640) / 1180);
        // Let the skyline and the local fall line drive material breaks:
        // green spurs, narrow rocky gullies and colder exposed stone.
        // There is no extra displacement in either the DEM or the mesh.
        float snow = Unit((h - 3290 - 220 * rough + lightPool * 140 + grain * 82) / 570);
        float ridgeSun = (sky.X * sx + sky.Y * sy) * .70710678f;
        float sunN = 1 / MathF.Sqrt(1 + norm);
        float normal = (sky.Lift + ridgeSun) * sunN * sky.Gain;
        float crust = Unit((slope - .52f) * 2.7f + vertical * .8f + fleck * .21f + fold * .4f - bank * .32f);
        float meadow = Unit(1.24f - crust * 1.8f - snow * 2);
        float forest = Unit(trees * .8f + (1 - trees * .85f) * Unit(.58f + lightPool * .66f + broad * .34f - bank * .44f) * Unit(rough * 1.42f)) * meadow;
        if (dry) forest = trees * .68f;
        int c = sun[level];
        if (!dry && h < 2860)
        {
            float greenery = meadow * Unit(.38f + rough * .77f);
            c = Airfield.Mix(c, 0x4b621c, .72 * greenery);
        }
        if (forest > 0) c = Airfield.Mix(c, dry ? 0x565d39 : 0x183e1f, forest * .73f);
        if (built > 0) c = Airfield.Mix(c, 0x99715a, built * .22);
        if (crust > 0) c = Airfield.Mix(c, dry ? 0x9c7351 : 0x7e7974, crust * .94f);
        if (snow > 0) c = Airfield.Mix(c, 0xe3e4e3, snow);

        float fineEdge = grain * .14f + fine * .17f;
        float crag = 0, mineral = 0;
        if (rough > .08f && broadAmount > 0)
        {
            double x1 = east * .004, n1 = north * .004;
            float displace = Noise(x1 + n1 * .41, n1 - x1 * .41);
            double x2 = (east + north * .32) * .0115 + displace * .63;
            double y2 = (north - east * .32) * .0092 + lightPool * .64;
            float face = Noise(x2, y2);
            float seam = Noise(x2 * 2.37 + face * .48, y2 * 1.76 - face * .44);
            crag = (.43f - MathF.Abs(face + .29f * seam)) * .83f;
            float bed = Noise(x2 * 3.08 - y2 * .8, y2 * 1.2 + displace * .74);
            mineral = (crag * .65f + bed * .26f + seam * .27f + fineEdge) * rough * broadAmount;
        }
        // Multiple gently warped scales keep the land pattern anchored
        // to the theatre. Avoid independent pixel-sized random highlights.
        float detail = lightPool * .15f + grain * .09f + fine * .07f;
        // Keep the direction of fine highlights tied to the same light
        // as the distant ridges. Sample only wavelengths resolved here.
        float grit = 0, roughLight = 0;
        if (grainAmount > .02f && rough > .09f)
        {
            double u = (east * .82 + north * .57) / 25 + grain * .27;
            double v = (north * .82 - east * .57) / 25 + lightPool * .33;
            float t = Noise(u, v);
            float s = Noise(u + .41, v - .36);
            float canopy = Unit(forest * .9f + trees * .73f);
            float structure = Unit(.11f + canopy + crust * .61f);
            float tone = (t - .35f * grain + .21f * fine) * structure * rough * grainAmount;
            grit = tone * (13 + canopy * 11 + crust * 7);
            roughLight = (s * sky.Y - t * sky.X) * structure * rough * grainAmount * .093f;
        }
        float side = Unit(1 - shadeMask * .965f);
        float local = fold * .84f + mineral * .25f + facet * .36f + bank * .135f + roughLight;
        float rock = Unit(normal + local * .76f);
        float direct = rock * side;
        float scatter = Unit(.59f + fold * .68f - .205f * shadeMask + mineral * .13f + bank * .18f + facet * .27f);
        float spec = Unit((normal + local - .31f) * 1.7f) * side;
        float texture = patch * 51 + detail * 27 + mineral * 15 + fineEdge * forest * 30 + bank * 17 + facet * 9 + grit;
        float red = (c >> 16) + texture * 1.06f, green = (c >> 8 & 255) + texture * .95f, blue = (c & 255) + texture * .63f;
        float r, g, b;
        if (sky.Mode == MapLight.Moon)
        {
            // The moon illuminates a different face. Keep enough skylight
            // to read the shaded side and a wet silver response on rock.
            float lum = .27f * red + .56f * green + .17f * blue;
            float night = (.086f + scatter * .115f) + direct * .67f;
            float rim = spec * (.55f + .45f * crust);
            r = 4 + lum * night * .62f + rim * 14;
            g = 11 + lum * night * .9f + rim * 21;
            b = 21 + lum * night * 1.25f + rim * 30 + scatter * 6;
        }
        else if (sky.Mode == MapLight.Day)
        {
            float diff = .315f + .37f * scatter;
            float keyLight = direct * (dry ? .69f : .89f);
            r = red * (diff + keyLight) + 8 + spec * 13;
            g = green * (diff + keyLight * .98f) + 14 + spec * 12;
            b = blue * (diff + .94f * keyLight) + 22 + spec * 10;
        }
        else
        {
            bool sunset = sky.Mode == MapLight.Dusk;
            float falloff = Unit((1 - direct) * 1.06f);
            float ambient = .22f + scatter * .394f;
            float sunlit = direct * (dry ? 1.37f : 1.75f + .19f * rough);
            float edge = spec * (.76f + .24f * crust) * (dry ? .68f : 1);
            r = red * (ambient + sunlit * 1.26f) + falloff * (sunset ? 4 : 17) + edge * 82;
            g = green * (ambient + sunlit * (sunset ? .76f : .66f)) + falloff * 20 + edge * (sunset ? 15 : 13);
            b = blue * (ambient + sunlit * (sunset ? .265f : .48f)) + falloff * ((sunset ? 29 : 45) + Unit(h / 3400) * 25) + edge * (sunset ? 1 : 14);
        }
        if (r > 217) r = 217 + 38 * (r - 217) / (r - 179);
        if (g > 222) g = 222 + 33 * (g - 222) / (g - 189);
        if (b > 224) b = 224 + 31 * (b - 224) / (b - 193);
        return (chart, Rgb(r, g, b));
    }
}
