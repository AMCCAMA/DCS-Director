using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

// Dyadic triangles share the split decision for their common hypotenuse.
// Propagate the deviation of every descendant before emitting the two roots.
internal static partial class ReliefMesh
{
    // Count the same split decisions in parallel lanes. Round down so float
    // comparisons are exactly equivalent to comparing each sample to a double.
    internal static int CountSplits(float[] errors, double threshold)
    {
        float limit = (float)threshold;
        if (limit > threshold) limit = MathF.BitDecrement(limit);
        int i=0, count=0;
        if (System.Numerics.Vector.IsHardwareAccelerated)
        {
            var cut = new System.Numerics.Vector<float>(limit);
            var totals = System.Numerics.Vector<int>.Zero;
            int width = System.Numerics.Vector<float>.Count;
            for (; i<=errors.Length-width; i+=width)
                totals -= System.Numerics.Vector.GreaterThan(new System.Numerics.Vector<float>(errors,i),cut);
            count=System.Numerics.Vector.Sum(totals);
        }
        for (;i<errors.Length;i++) if (errors[i]>threshold) count++;
        return count;
    }

    // Null means superseded. Never expose partial geometry to a renderer.
    internal static (MeshGeometry3D geometry, double tolerance)? Create(float[] field, int n, double width, CancellationToken ct, int texSize = 0, bool moving = false, bool fine = false)
    {
        if (texSize == 0) texSize = n;
        int last = n - 1;
        if (!System.Numerics.BitOperations.IsPow2(last) || field.Length != (long)n * n) throw new ArgumentException("Invalid terrain lattice");
        if(ct.IsCancellationRequested)return null;
        double cell = width / last;
        using var errors = new MapBuffer<float>(n);
        var error = errors.Data;
        // Every non-corner entry is assigned exactly once from smaller
        // triangles before a coarser level reads it.
        error[0] = error[last] = error[last*n] = error[^1] = 0;
        // Limit fan-out by field size as well as available processors.
        // Very small stripes spend more time synchronising than calculating.
        var jobs=SceneWorkers.Options(ct,Max(2,n*n/(384*1024)),52);
        for (int s = 1; s < last; s *= 2)
        {
            if(ct.IsCancellationRequested)return null;
            int stride = s * 2, up = s * n;
            void Edges(int row)
            {
                int y=row*s;
                bool horizontal = y % stride == 0;
                int d = horizontal ? s : up;
                for (int x = horizontal ? s : 0; x <= last; x += stride)
                {
                    int k = y * n + x;
                    float value = Abs(field[k] - .5f * (field[k - d] + field[k + d]));
                    if (s > 1)
                    {
                        int h = s / 2, v = up / 2;
                        if (y > 0 && x > 0) value = Max(value, error[k - v - h]);
                        if (y > 0 && x < last) value = Max(value, error[k - v + h]);
                        if (y < last && x > 0) value = Max(value, error[k + v - h]);
                        if (y < last && x < last) value = Max(value, error[k + v + h]);
                    }
                    error[k] = value;
                }
            }
            void Centres(int row)
            {
                int y=s+row*stride;
                for (int x = s; x < last; x += stride)
                {
                    int k = y * n + x;
                    int d = ((x & stride) == (y & stride)) ? up + s : up - s;
                    var child = Max(Max(error[k - s], error[k + s]), Max(error[k - up], error[k + up]));
                    error[k] = Max(child, Abs(field[k] - .5f * (field[k - d] + field[k + d])));
                }
            }
            // Each cell centre depends only on this scale's complete edge
            // pass; edge rows depend solely on the previous, finer scale.
            if(last>=2048 && last/s>=384 && jobs.MaxDegreeOfParallelism>1)
            {
                if(!SceneWorkers.ForRows(0,last/s+1,jobs,Edges) || !SceneWorkers.ForRows(0,last/stride,jobs,Centres))return null;
            }
            else
            {
                for(int i=0;i<=last/s;i++)Edges(i);
                for(int i=0;i<last/stride;i++)Centres(i);
            }
        }
        if(ct.IsCancellationRequested)return null;
        // Cap upload cost on rugged wide views. This is a simplification threshold,
        // not an assertion about the accuracy of DCS itself.
        double threshold = Max(.045, cell * (last >= 2048 ? .070 : .17));
        int budget = moving ? 65000 : last >= 2048 ? 445000 : 148000;
        if(fine && !moving)
        {
            threshold*=.61;
            budget=SceneWorkers.Memory>=(12L<<30) ? 630000 : 455000;
        }
        int estimate;
        do
        {
            if(ct.IsCancellationRequested)return null;
            estimate = CountSplits(error, threshold);
            if (estimate <= budget) break;
            threshold *= 1.28;
        } while (threshold < 15000);

        if(estimate>=215000 && SceneWorkers.Foreground>=4)
        {
            var parallel=BuildParallel(field,error,threshold,estimate,n,texSize,cell,ct);
            return parallel==null ? null : (parallel,threshold);
        }
        if(ct.IsCancellationRequested)return null;
        using var lookup = new MapBuffer<int>(n);
        int[] ids = lookup.Data;
        Array.Clear(ids);
        var nodes = GC.AllocateUninitializedArray<Cell>(estimate+4);
        int count=0;
        var faces = new List<int>(estimate * 6 + 6);
        int Vertex(int x, int y)
        {
            int k = y * n + x;
            if (ids[k] > 0) return ids[k] - 1;
            nodes[count]=new(x,y);
            ids[k]=++count;
            return count-1;
        }
        void Emit(int ax, int ay, int bx, int by, int cx, int cy)
        {
            if(ct.IsCancellationRequested)return;
            int mx = (ax + bx) >> 1, my = (ay + by) >> 1;
            if (((ax + bx) & 1) == 0 && ((ay + by) & 1) == 0 && error[my * n + mx] > threshold)
            {
                Emit(cx, cy, ax, ay, mx, my);
                Emit(bx, by, cx, cy, mx, my);
            }
            else
            {
                faces.Add(Vertex(ax, ay)); faces.Add(Vertex(bx, by)); faces.Add(Vertex(cx, cy));
            }
        }
        Emit(0, 0, last, last, last, 0);
        if(ct.IsCancellationRequested)return null;
        Emit(last, last, 0, 0, 0, last);
        if(ct.IsCancellationRequested)return null;
        var mesh=FreezeMesh(nodes,count,faces,field,n,texSize,cell,ct);
        return mesh==null?null:(mesh,threshold);
    }
}
