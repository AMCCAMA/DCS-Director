using static System.Math;
namespace Director;

// Statistics belong to the sampled tile. No row scratch arrays need to
// survive into texturing, mesh work or the subsequent async continuations.
internal readonly record struct TerrainSampling(int Used,int Missing,double Finest,double Coarsest,bool HasWater)
{
    internal static TerrainSampling Read(Elevation data,GroundField? local,View v,int n,
        bool satellite,float[] heights,byte[] kinds,ParallelOptions options)
    {
        double step=v.Width/(n-1),dy=step/Nav.M,dx=step/Nav.XScale(v.Center.Lat);
        var waterRows=new bool[n];
        var used = new int[n]; var absent = new int[n]; var finest = new double[n]; var coarsest = new double[n];
        SceneWorkers.ForRows(0, n, options, j =>
        {
            if (local != null && !satellite && local.Spacing > 0)
            {
                // Native height and type buffers already have the right layout.
                // Accumulate coverage only; don't rewrite all elevations.
                int valid = 0, bits = 0;
                for (int k=j*n, end=k+n; k<end; k++)
                {
                    bits |= kinds[k];
                    if ((kinds[k]&15) != 0) valid++;
                }
                waterRows[j] = (bits & (GroundField.Sea|GroundField.Lake))!=0;
                used[j] = valid; absent[j] = n-valid;
                finest[j] = valid>0 ? local.Spacing : double.MaxValue;
                coarsest[j] = valid>0 ? local.Spacing : 0;
                return;
            }
            double lat = v.Center.Lat + (n / 2 - j) * dy, y = Nav.MercY(lat);
            int game = 0, missing = 0; bool wet = false; double low = double.MaxValue, high = 0;
            for (int i = 0; i < n; i++)
            {
                double lon = v.Center.Lon + (i - n / 2) * dx;
                int k = j * n + i;
                double h = 0, spacing = 0;
                if (local != null && local.Try(k, out h, out _)) spacing = local.Spacing;
                else if (local == null)
                {
                    h = data.Sample(lat, lon, y, out spacing);
                    kinds[k] = (byte)(spacing == 0 ? 0 : h <= 0 ? GroundField.Sea : GroundField.Land);
                }
                wet |= (kinds[k] & (GroundField.Lake | GroundField.Sea)) != 0;
                if (spacing > 0) { game++; low = Min(low, spacing); high = Max(high, spacing); } else if (spacing == 0) missing++;
                heights[k] = (float)h;
            }
            waterRows[j] = wet;
            used[j] = game; absent[j] = missing; finest[j] = low; coarsest[j] = high;
        });
        if(options.CancellationToken.IsCancellationRequested)return default;
        if (local != null) { data.Local = local; data.Region = v; }
        int total=used.Sum();
        return new(total,absent.Sum(),total>0?finest.Min():0,coarsest.Max(),waterRows.Contains(true));
    }
}
