using static System.Math;
using FloatLanes = System.Numerics.Vector<float>;
using DoubleLanes = System.Numerics.Vector<double>;
namespace Director;

internal static class TerrainNormals
{
    // Broaden the lighting normal on the planar faces of the DCS collision
    // surface. The geometric surface, contours and readings are untouched.
    internal static void Blur(float[] src, float[] dst, float[] tmp, int n, int r, ParallelOptions options)
    {
        double inv = 1d / (2 * r + 1);
        if(!SceneWorkers.ForRows(0, n, options, j =>
        {
            int start = j * n, stop = start + n - 1;
            double sum = src[start] * (r + 1);
            for (int i = 1; i <= r; i++) sum += src[start + i];
            for (int k = start; k <= stop; k++)
            {
                tmp[k] = (float)(sum * inv);
                sum += src[Min(stop, k + r + 1)] - src[Max(start, k - r)];
            }
        }))return;
        SceneWorkers.ForRows(0, (n + 63) / 64, options, b =>
        {
            int start = b * 64, len = Min(64, n - start);
            Span<double> sums = stackalloc double[64];
            for (int i = 0; i < len; i++)
            {
                double z = tmp[start + i] * (r + 1);
                for (int j = 1; j <= r; j++) z += tmp[j * n + start + i];
                sums[i] = z;
            }
            for (int j = 0; j < n; j++)
            {
                int cur = start + j * n, prev = start + Max(0, j - r) * n, next = start + Min(n - 1, j + r + 1) * n;
                int i = 0;
                // Independent columns use identical double-precision sums.
                // Subtract the float samples before widening, as below.
                if (System.Numerics.Vector.IsHardwareAccelerated)
                {
                    for (; i <= len - FloatLanes.Count; i += FloatLanes.Count)
                    {
                        var lo = new DoubleLanes(sums[i..]);
                        var hi = new DoubleLanes(sums[(i+DoubleLanes.Count)..]);
                        System.Numerics.Vector.Narrow(lo * inv, hi * inv).CopyTo(dst,cur+i);
                        var delta = new FloatLanes(tmp,next+i) - new FloatLanes(tmp,prev+i);
                        System.Numerics.Vector.Widen(delta, out var d0, out var d1);
                        (lo+d0).CopyTo(sums[i..]);
                        (hi+d1).CopyTo(sums[(i+DoubleLanes.Count)..]);
                    }
                }
                for (; i < len; i++) { dst[cur + i] = (float)(sums[i] * inv); sums[i] += tmp[next + i] - tmp[prev + i]; }
            }
        });
    }
}
