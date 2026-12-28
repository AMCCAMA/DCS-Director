using static System.Math;
namespace Director;

internal static class TerrainColors
{
    // Hypsometric tints are chart colours. Keep the same mappings at every
    // zoom level and across neighbouring sheets, even below mean sea level.
    static readonly int[] alpine = Ramp((-500,0x456e69),(0,0x568270),(350,0x6a8f75),
        (950,0x58836e),(1450,0x64906f),(1830,0x88a277),(2190,0xacac85),
        (2500,0xafa58b),(2920,0x9d978d),(3330,0x99a0a8),(3770,0xc4cfd6),(4350,0xdee7ee));
    static readonly int[] arid = Ramp((-500,0x807f68),(0,0xb8ac8e),(240,0xc6b693),
        (650,0xb8a386),(1100,0xb1997e),(1700,0xa58c76),(2300,0xaa9786),
        (3100,0xb9b0a8),(4200,0xd7d9dc));
    static readonly int[] maritime = Ramp((-500,0x476e6b),(0,0x578776),(85,0x67967c),
        (180,0x84a47d),(325,0xa4b588),(510,0xc3bc97),(950,0xb4a68c));
    internal static int[] Ramp(params (int h, int color)[] stops)
    {
        var colors = new int[13001];
        int i = 1;
        for (int h=-1000; h<=12000; h++)
        {
            while (i<stops.Length-1 && h>stops[i].h) i++;
            var a=stops[i-1]; var b=stops[i];
            double t=Clamp((h-a.h)/(double)(b.h-a.h),0,1);
            colors[h+1000]=Airfield.Mix(a.color,b.color,t*t*(3-2*t));
        }
        return colors;
    }
    internal static int[] Tints(string theatre) => theatre switch
    {
        "Syria" or "PersianGulf" => arid,
        "MarianaIslands" or "MarianasWWII" => maritime,
        _ => alpine
    };

    internal static int Blank(int x, int y) => ((x + y) / 11 & 1) == 0 ? 0x38424d : 0x343f4a;
    internal static int Water(byte kind)
    {
        if ((kind & GroundField.Sea) != 0) return 0x215477;
        if ((kind & GroundField.Lake) != 0) return 0x247d9c;
        if ((kind & (GroundField.River | GroundField.Line)) != 0) return 0x43add1;
        return -1;
    }

    internal static int BankColor(byte kind, byte distance, double step)
    {
        int color=Water(kind);
        if (distance==255 || (kind & (GroundField.Sea|GroundField.Lake))==0) return color;
        double t=Max(0,1-(distance-1.5)*step/(3*Clamp(200,step*3,step*42)));
        return Airfield.Mix(color,(kind & GroundField.Sea)!=0 ? 0x4498a8 : 0x60b2bf,t*t*.63);
    }
}
