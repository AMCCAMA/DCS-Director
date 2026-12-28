using System.Numerics;
using static System.Math;

namespace Director;

// Subpixel coverage in the map's own projection. Height and terrain queries
// continue to use the original centre sample, even along a hairline stream.
internal sealed class WaterMask(int width)
{
    readonly CoverageMask<uint> pixels = new(width);
    public void Cover(double x0, double y0, double x1, double y1, double x2, double y2, byte kind, int rowMin, int rowEnd)
    {
        if (y0 > y1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }
        if (y1 > y2) { (x1, x2) = (x2, x1); (y1, y2) = (y2, y1); }
        if (y0 > y1) { (x0, x1) = (x1, x0); (y0, y1) = (y1, y0); }
        if (y0 == y2) return;
        uint tag = (uint)kind << 16;
        int top = Max(4 * rowMin, (int)Ceiling(4 * y0 + 1.5)), end = Min(4 * rowEnd, (int)Ceiling(4 * y2 + 1.5));
        double dx = (x2 - x0) / (y2 - y0);
        double du = y0 == y1 ? 0 : (x1 - x0) / (y1 - y0), dv = y2 == y1 ? 0 : (x2 - x1) / (y2 - y1);
        for (int row = top; row < end; row++)
        {
            double y = (row - 1.5) * .25;
            double a = x0 + dx * (y - y0), b = y < y1 ? x0 + du * (y - y0) : x1 + dv * (y - y1);
            if (a > b) (a, b) = (b, a);
            int left = Max(0, (int)Ceiling(4 * a + 1.5)), right = Min(4 * width, (int)Ceiling(4 * b + 1.5));
            if (left >= right) continue;
            int first = left >> 2, last = (right - 1) >> 2, line = row >> 2, shift = (row & 3) * 4;
            uint l = 15u << (left & 3) & 15u, r = 15u >> (3 - ((right - 1) & 3));
            if (first == last) { pixels.At(first,line) |= tag | ((l & r) << shift); continue; }
            pixels.At(first,line) |= tag | (l << shift);
            pixels.At(last,line) |= tag | (r << shift);
            uint full = tag | (15u << shift);
            for (int p = first + 1; p < last; p++) pixels.At(p,line) |= full;
        }
        // Extremely thin rivers may contain fewer than one subsample.
        // Their centre traces get a fractional rather than an opaque stroke.
        if (kind == GroundField.River)
        {
            double span = Max(y2 - y0, Max(x0, Max(x1, x2)) - Min(x0, Min(x1, x2)));
            if (span > .3 && Abs((x2 - x0) * (y1 - y0) - (x1 - x0) * (y2 - y0)) < span * .86)
            {
                Line(x0, y0, x2, y2, rowMin, rowEnd);
                Line(x0, y0, x1, y1, rowMin, rowEnd);
                Line(x1, y1, x2, y2, rowMin, rowEnd);
            }
        }
    }
    void Line(double x, double y, double u, double v, int rowMin, int rowEnd)
    {
        double dx = u - x, dy = v - y;
        int steps = Clamp((int)Ceiling(Max(Abs(dx), Abs(dy))), 1, width * 3);
        for (int s = 0; s <= steps; s++)
        {
            double t = s / (double)steps, px = x + t * dx, py = y + t * dy;
            int i = (int)Floor(px), j = (int)Floor(py);
            double fx = px - i, fy = py - j;
            if (Abs(dx) > Abs(dy))
            {
                int k = (int)Round(px);
                if (j >= rowMin && j < rowEnd) Mark(k, j, 1 - fy);
                if (j + 1 >= rowMin && j + 1 < rowEnd) Mark(k, j + 1, fy);
            }
            else
            {
                int k = (int)Round(py);
                if (k >= rowMin && k < rowEnd) { Mark(i, k, 1 - fx); Mark(i + 1, k, fx); }
            }
        }
    }
    void Mark(int x, int y, double a)
    {
        if ((uint)x >= width || (uint)y >= width) return;
        ref uint p = ref pixels.At(x,y);
        uint intensity = (uint)Round(118 * a);
        if (intensity > (p >> 24)) p = (p & 0xffffff) | (intensity << 24) | (4u << 16);
    }
    internal bool Clear(int k) => pixels.Read(k) == 0;
    internal bool Solid(int k) => (pixels.Read(k) & 65535) == 65535;
    internal int Blend(int index, byte centre, int land, int water, int[]? tint = null)
    {
        uint bits = pixels.Read(index);
        if (bits == 0) return (centre & 7) != 0 ? water : land;
        int count = BitOperations.PopCount(bits & 65535);
        byte kind = (centre & 7) != 0 ? centre : (byte)(bits >> 16);
        int color = (centre & 7) != 0 ? water : tint == null ? TerrainColors.Water(kind) : tint[kind & 7];
        if (count == 16) return color;
        int alpha = Max(count * 16, (int)(bits >> 24));
        if ((kind & GroundField.River) != 0) alpha = Min(256, alpha + (16 - count) * count);
        int t = 256 - alpha;
        return ((((color & 0xff00ff) * alpha + (land & 0xff00ff) * t) >> 8) & 0xff00ff) |
               ((((color & 0xff00) * alpha + (land & 0xff00) * t) >> 8) & 0xff00);
    }
}
