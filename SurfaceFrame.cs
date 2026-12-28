using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

// A still view is resolved from the finer numerical lattice, including its
// geometry. Only visible blocks are projected. Disjoint bands share neither a
// depth buffer row nor a pixel, so they may run independently on CPU workers.
// A camera change discards the frame without uploading this grid to WPF.
internal static partial class SurfaceFrame
{
    readonly record struct Vertex(float X, float Y, float Q, float D);
    internal readonly record struct Block(int X0, int Y0, int X1, int Y1);
    internal const int Side = 32;
    const int Band = 88;
    internal static bool CanResolve(Terrain tile) =>
        tile.Data.Local!=null && tile.Model is Model3DGroup group &&
        (group.Children.Count==3 || group.Children.Count==4 &&
         tile.BuildingsModel!=null && ReferenceEquals(group.Children[3],tile.BuildingsModel));
    internal static Terrain Reproject(Terrain.Still still, CancellationToken token)
    {
        var basis = still.Source;
        if (token.IsCancellationRequested || !CanResolve(basis) || basis.Data.Local is not { } field || basis.Texture.PixelWidth != field.W) return basis;
        using var buffer = new MapBuffer<int>(field.W);
        if(token.IsCancellationRequested)return basis;
        basis.Texture.CopyPixels(buffer.Data, field.W * 4, 0);
        var screen = Resolve(still, basis.Bounds, basis.VisualHeights??field.Heights, buffer.Data, field.W, token);
        return token.IsCancellationRequested || screen == null ? basis : basis with { Screen = screen };
    }
    internal static View Footprint(Terrain.Still still)
    {
        var v = still.View; var original = still.Source.Bounds;
        // Instance coordinates and shadows use the source's local origin.
        if (!still.Depth || !CanResolve(still.Source) || still.Source.BuildingsModel!=null) return original;
        // The navigation sheet can contain a large collar (pan + orbit). Spend
        // the fine samples on the actual frustum instead, including relief that
        // projects in from the foreground. Do not crop measured height queries.
        var map = still.Source.Data.Local!;
        double low = 0, high = 0;
        for (int j = 0; j < map.H; j += 6)
            for (int i = j * map.W, end = i + map.W; i < end; i += 6)
            { low = Min(low, map.Heights[i]); high = Max(high, map.Heights[i]); }
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = minX, maxY = maxX;
        var cam = still.Camera;
        foreach (var h in new[] { low - 100, high + 210 })
            foreach (int x in new[] { -1, 1 })
                foreach (int y in new[] { -1, 1 })
                {
                    double half = cam.Scale * v.Width * .5;
                    var p = cam.OnPlane(x * half, y * half * still.Height / still.Width, h);
                    double u = v.X(p), w = v.Y(p);
                    minX = Min(minX, u); maxX = Max(maxX, u); minY = Min(minY, w); maxY = Max(maxY, w);
                }
        double width = Ceiling(Max(maxX - minX, maxY - minY) * 1.067);
        if (original.Width > CityScene.Extent) width = Max(width, CityScene.Extent+2);
        if (width >= original.Width * .92) return original;
        return new(v.Offset((maxX + minX) * .5, (maxY + minY) * .5), width);
    }
    // The high resolution colour grid is filtered at projection and again at
    // display scale. Restore middle frequencies in the base relief only. Limit
    // gain on dark faces and cut it at hard edges (e.g. coastlines or roads).
    // The completed depth buffer is reused for read-only luminance.
    static void ReliefContrast(int[] frame, float[] luma, int width, int height, CancellationToken token)
    {
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = SceneWorkers.Count(height,75) };
        SceneWorkers.ForRows(0, height, options, y =>
        {
            for (int k = y * width, end = k + width; k < end; k++)
            {
                int c = frame[k];
                luma[k] = ((c >> 16 & 255) * 54 + (c >> 8 & 255) * 183 + (c & 255) * 19) / 256f;
            }
        });
        SceneWorkers.ForRows(3, height - 3, options, y =>
        {
            int step = 3 * width;
            for (int k = y * width + 3, end = (y + 1) * width - 3; k < end; k++)
            {
                float centre = luma[k];
                float a = luma[k - 3], b = luma[k + 3], c = luma[k - step], d = luma[k + step];
                float range = Max(Max(a, b), Max(c, d)) - Min(Min(a, b), Min(c, d));
                if (range > 80) continue;
                float near = (luma[k - 1] + luma[k + 1] + luma[k - width] + luma[k + width]) * .25f;
                float far = (a + b + c + d) * .25f;
                float amplitude = Min(1, centre / 49) * Min(1, (80 - range) / 37);
                int boost = (int)Round(Clamp((centre - near) * .54f + (centre - far) * .34f, -10, 11) * amplitude);
                if (boost == 0) continue;
                int p = frame[k];
                frame[k] = (Clamp((p >> 16 & 255) + boost, 0, 255) << 16)
                    | (Clamp((p >> 8 & 255) + boost, 0, 255) << 8) | Clamp((p & 255) + boost, 0, 255);
            }
        });
    }
    // The same conservative 3D block test drives shading and rasterisation.
    // Interpolate colours only within covered vertices. A small collar lets
    // nearby poses reuse this lattice, not a transformed screen snapshot.
    internal readonly record struct HeightRange(float Low, float High);
    internal sealed class Coverage(int side, HeightRange[] ranges)
    {
        internal readonly HeightRange[] Ranges = ranges;
        internal readonly int[] Left = Enumerable.Repeat(side,side).ToArray();
        internal readonly int[] Right = new int[side];
        internal void Include(int x0,int y0,int x1,int y1)
        {
            for(int y=y0;y<=y1;y++)
            {
                Left[y]=Min(Left[y],x0);
                Right[y]=Max(Right[y],x1+1);
            }
        }
        internal bool Includes(Coverage needed)
        {
            if (needed.Left.Length != Left.Length) return false;
            for(int y=0;y<Left.Length;y++)
                if(Left[y]>needed.Left[y] || Right[y]<needed.Right[y])return false;
            return true;
        }
    }
    internal sealed record Layout(List<Block>[] Rows,Coverage Clip);

    readonly struct Projector
    {
        readonly double dx,dy,cell,stepX,zoom,inv,sinR,cosR,sinP,cosP,baseZ,vertical,midX,midY;
        readonly int half;
        internal Projector(Terrain.Still still,View bounds,int n)
        {
            var view=still.View;var camera=still.Camera;
            dx=view.X(bounds.Center);dy=view.Y(bounds.Center);
            cell=bounds.Width/(n-1);stepX=cell*Nav.XScale(view.Center.Lat)/Nav.XScale(bounds.Center.Lat);
            zoom=still.Width/view.Width;inv=2*camera.Aperture/view.Width;
            sinR=camera.SinR;cosR=camera.CosR;sinP=camera.SinP;cosP=camera.CosP;
            baseZ=camera.Z;vertical=still.Vertical;half=n/2;
            midX=(still.Width-1)*.5;midY=(still.Height-1)*.5;
        }
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        public Vertex Project(int i,int j,float alt)
        {
            return Position(dx+(i-half)*stepX,dy+(half-j)*cell,alt);
        }
        public Vertex Building(System.Numerics.Vector3 point)=>Position(dx+point.X*(stepX/cell),dy+point.Y,point.Z);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        Vertex Position(double x,double y,float alt)
        {
            double h=(alt-baseZ)*vertical;
            double f=x*sinR+y*cosR,d=f*cosP-h*sinP;
            double q=1/Max(.02,1+d*inv);
            return new((float)(midX+zoom*q*(x*cosR-y*sinR)),(float)(midY-zoom*q*(f*sinP+h*cosP)),(float)q,(float)(d*q));
        }
    }

    // Each shaded grid has immutable elevation. Build conservative extrema once
    // and reuse them across orbit, pan and zoom without rescanning the lattice.
    static HeightRange[] HeightsByBlock(float[] field, int n, int columns, CancellationToken token)
    {
        var ranges = new HeightRange[columns*columns];
        SceneWorkers.ForRows(0,columns,new ParallelOptions { CancellationToken=token, MaxDegreeOfParallelism=SceneWorkers.Count(columns,70) }, row =>
        {
            int j=row*Side, bottom=Min(n-1,j+Side);
            for(int column=0;column<columns;column++)
            {
                int i=column*Side, right=Min(n-1,i+Side);
                float hi = float.NegativeInfinity, lo = float.PositiveInfinity;
                for (int y = j; y <= bottom; y++)
                    for (int k = y * n + i, end = y * n + right; k <= end; k++)
                    { float e = field[k]; if (e > hi) hi = e; if (e < lo) lo = e; }
                ranges[row*columns+column]=new(lo,hi);
            }
        });
        return ranges;
    }
    internal static Layout? Index(Terrain.Still still,View bounds,float[] field,int n,CancellationToken token,bool pad,Coverage? previous=null)
    {
        var camera=new Projector(still,bounds,n);
        int width=still.Width, height=still.Height;
        int bands = (height + Band - 1) / Band;
        var rows = new List<Block>[bands];
        for (int j=0;j<bands;j++) rows[j] = new();
        int columns = (n - 2) / Side + 1;
        var ranges = previous?.Ranges ?? HeightsByBlock(field,n,columns,token);
        var clip = new Coverage(n,ranges);
        int px = pad ? width / 8 : 0, py = pad ? height / 7 : 0;
        for (int j = 0; j < n - 1; j += Side)
        {
            if(token.IsCancellationRequested)return null;
            for (int i = 0; i < n - 1; i += Side)
            {
                int right = Min(n - 1, i + Side), bottom = Min(n - 1, j + Side);
                var (lo,hi) = ranges[(j/Side)*columns+i/Side];
                float x0 = float.PositiveInfinity, y0 = x0, x1 = float.NegativeInfinity, y1 = x1;
                for (int c = 0; c < 8; c++)
                {
                    var a = camera.Project((c & 1) == 0 ? i : right, (c & 2) == 0 ? j : bottom, (c & 4) == 0 ? lo : hi);
                    x0 = Min(x0, a.X); x1 = Max(x1, a.X); y0 = Min(y0, a.Y); y1 = Max(y1, a.Y);
                }
                if (x1 < -px || x0 >= width + px || y1 < -py || y0 >= height + py) continue;
                clip.Include(i,j,right,bottom);
                if (x1 < 0 || x0 >= width || y1 < 0 || y0 >= height) continue;
                for (int band = Max(0, (int)y0 / Band); band <= Min(bands - 1, (int)y1 / Band); band++) rows[band].Add(new(i, j, right, bottom));
            }
        }
        return new(rows,clip);
    }

    // BitmapSource.Create copies the result. Retain at most one working
    // frame, with its z-buffer, and never share it with an active projection.
    sealed class ProjectionBuffer(int count) : IDisposable
    {
        static ProjectionBuffer? last;
        internal readonly float[] Depth = GC.AllocateUninitializedArray<float>(count);
        internal readonly int[] Colours = new int[count];
        internal static ProjectionBuffer Get(int size)
        {
            var saved = Interlocked.Exchange(ref last,null);
            return saved?.Depth.Length == size ? saved : new(size);
        }
        public void Dispose()
        {
            if (Depth.Length <= 7500000) Interlocked.CompareExchange(ref last,this,null);
        }
    }

    internal static BitmapSource? Resolve(Terrain.Still still, View bounds, float[] field, int[] material, int n, CancellationToken token,
        bool relief = false, Layout? layout = null, Coverage? available = null)
    {
        if (token.IsCancellationRequested || !CanResolve(still.Source)) return null;
        int width = still.Width, height = still.Height;
        int count = width * height;
        if (count < 1000 || count > 15500000) return null;
        if (available != null && available.Left.Length != n) return null;
        layout ??= Index(still,bounds,field,n,token,false,available);
        if(layout==null || token.IsCancellationRequested)return null;
        if(available!=null && !available.Includes(layout.Clip)) return null;
        var rows = layout.Rows;
        int bands = rows.Length;
        using var scratch = ProjectionBuffer.Get(count);
        var frame = scratch.Colours; var z = scratch.Depth;
        var camera = new Projector(still,bounds,n);
        var city=still.Source.BuildingsModel is { } model ? UrbanMesh.Read(model) : null;
        if(token.IsCancellationRequested)return null;
        if(GpuTerrain.TryProject(still,bounds,field,material,n,layout,city,frame,token))
            return Copy();
        // A cancelled readback must not restart the same frame on CPU.
        if(token.IsCancellationRequested)return null;
        SceneWorkers.ForRows(0, bands, new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = SceneWorkers.Count(bands) }, band =>
        {
            int top = band * Band, last = Min(height, top + Band) - 1;
            // Border holes in consecutive rows must never inherit colours
            // from the preceding camera when the scratch frame is reused.
            Array.Clear(frame,top*width,(last-top+1)*width);
            Array.Fill(z,float.PositiveInfinity,top*width,(last-top+1)*width);
            var row1 = new Vertex[Side + 1]; var row2 = new Vertex[Side + 1];
            foreach (var block in rows[band])
            {
                if(token.IsCancellationRequested)return;
                int x0 = block.X0, len = block.X1 - x0;
                for (int i = 0; i <= len; i++) row1[i] = camera.Project(i + x0, block.Y0, field[block.Y0 * n + x0 + i]);
                for (int j = block.Y0 + 1; j <= block.Y1; j++)
                {
                    int start = j * n + x0;
                    for (int i = 0; i <= len; i++) row2[i] = camera.Project(i + x0, j, field[start + i]);
                    for (int i = 0; i < len; i++)
                    {
                        var a = row1[i]; var b = row1[i + 1]; var c = row2[i]; var d = row2[i + 1];
                        if (a.Y < top && b.Y < top && c.Y < top && d.Y < top || a.Y > last && b.Y > last && c.Y > last && d.Y > last) continue;
                        int k = start + i;
                        // Use the diagonal with the smaller elevation jump.
                        if (Abs(field[k - n] - field[k + 1]) < Abs(field[k] - field[k + 1 - n]))
                        {
                            Raster(b, a, d, k - n, true, false); Raster(c, d, a, k - n, false, true);
                        }
                        else
                        {
                            Raster(a, b, c, k - n, false, false); Raster(d, c, b, k - n, true, true);
                        }
                    }
                    (row2, row1) = (row1, row2);
                }
            }
            // b and c are the two cardinal neighbours of a. Rasterisation
            // interpolates UV and depth in reciprocal perspective, not in the
            // projected screen plane. Depth testing keeps the nearest ridge.
            void Raster(Vertex a, Vertex b, Vertex c, int at, bool right, bool bottom)
            {
                int minY = Max(top, (int)MathF.Ceiling(Min(a.Y, Min(b.Y, c.Y))));
                int maxY = Min(last, (int)MathF.Floor(Max(a.Y, Max(b.Y, c.Y))));
                if (maxY < minY) return;
                int minX = Max(0, (int)MathF.Ceiling(Min(a.X, Min(b.X, c.X))));
                int maxX = Min(width - 1, (int)MathF.Floor(Max(a.X, Max(b.X, c.X))));
                if (maxX < minX) return;
                float bx = b.X - a.X, by = b.Y - a.Y, cx = c.X - a.X, cy = c.Y - a.Y, det = bx * cy - by * cx;
                if (Abs(det) < 1e-8f) return;
                float invDet = 1 / det;
                for (int y = minY; y <= maxY; y++)
                {
                    float oy = y - a.Y;
                    for (int x = minX; x <= maxX; x++)
                    {
                        float ox = x - a.X, t = (ox * cy - oy * cx) * invDet, s = (oy * bx - ox * by) * invDet, r = 1 - t - s;
                        if (t < -.00004f || s < -.00004f || r < -.00004f) continue;
                        int k = y * width + x;
                        float inverse = 1 / (a.Q * r + b.Q * t + c.Q * s);
                        float depth = (a.D * r + b.D * t + c.D * s) * inverse;
                        if (depth >= z[k]) continue;
                        z[k] = depth;
                        float u = t * b.Q * inverse, v = s * c.Q * inverse;
                        if (right) u = 1 - u;
                        if (bottom) v = 1 - v;
                        int horizontal = (int)(Clamp(u, 0, 1) * 256);
                        int upper = Airfield.Blend(material[at], material[at + 1], horizontal);
                        int lower = Airfield.Blend(material[at + n], material[at + n + 1], horizontal);
                        frame[k] = Airfield.Blend(upper, lower, (int)(Clamp(v, 0, 1) * 256));
                    }
                }
            }
        });
        if(token.IsCancellationRequested)return null;
        int missing = 0;
        for (int start = 0; start < count;)
        {
            int hole = z.AsSpan(start).IndexOf(float.PositiveInfinity);
            if (hole < 0) break;
            int k = start + hole;
            start = k + 1;
            if (++missing > count / 2000) return null;
            frame[k] = k >= width ? frame[k - width] : k + width < count ? frame[k + width] : 0;
        }
        if(city!=null)ProjectCity(still,city,camera,frame,z,token);
        return Copy();
        BitmapSource? Copy()
        {
            if(token.IsCancellationRequested)return null;
            if(relief && width>8 && height>8)ReliefContrast(frame,z,width,height,token);
            if(token.IsCancellationRequested)return null;
            var bmp=BitmapSource.Create(width,height,96,96,PixelFormats.Bgr32,null,frame,width*4);
            bmp.Freeze();
            return bmp;
        }
    }
}
