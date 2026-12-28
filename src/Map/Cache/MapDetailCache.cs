using System.Windows.Media.Imaging;
using static System.Math;
namespace Director;

public partial record Terrain
{
    // A close, pitched view without buildings can have a fine grid cropped
    // to the frustum. Keep its original sampling pitch for the sharp pass.
    // For movement, map it back into the navigation sheet in world metres,
    // leaving the regular texture beyond the crop. No camera image is used.
    static BitmapSource? NavigationTexture(Terrain source,View bounds,int n,int[] fine,CancellationToken token)
    {
        static BitmapSource Freeze(int[] pixels,int width)
        {
            var bitmap=BitmapSource.Create(width,width,96,96,PixelFormats.Bgr32,null,pixels,width*4);
            bitmap.Freeze();
            return bitmap;
        }
        var full=source.Bounds;
        if(full==bounds)return Freeze(fine,n);
        int w=source.Texture.PixelWidth;
        using var original=new MapBuffer<int>(w);
        using var output=new MapBuffer<int>(n);
        source.Texture.CopyPixels(original.Data,w*4,0);
        var regular=original.Data;
        var pixels=output.Data;
        double step=full.Width/bounds.Width;
        double dx=step*Nav.XScale(bounds.Center.Lat)/Nav.XScale(full.Center.Lat);
        double x0=(bounds.X(full.Center)/bounds.Width+.5)*(n-1)-n/2*dx;
        double y0=(.5-bounds.Y(full.Center)/bounds.Width)*(n-1)-n/2*step;
        double scale=(w-1d)/(n-1);
        static int Sample(int[] rgb,int side,double x,double y)
        {
            int i=Min(side-2,(int)x),j=Min(side-2,(int)y),k=j*side+i;
            int u=(int)((x-i)*256),v=(int)((y-j)*256);
            return Airfield.Blend(Airfield.Blend(rgb[k],rgb[k+1],u),
                Airfield.Blend(rgb[k+side],rgb[k+side+1],u),v);
        }
        if(!SceneWorkers.ForRows(0,n,SceneWorkers.Options(token,n,60),j=>
        {
            double y=y0+j*step,edgeY=Min(y,n-1-y);
            for(int i=0;i<n;i++)
            {
                double x=x0+i*dx;
                double edge=Min(edgeY,Min(x,n-1-x));
                int color=edge>=24?0:Sample(regular,w,i*scale,j*scale);
                if(edge>0)
                {
                    int detail=Sample(fine,n,x,y);
                    color=edge>=24?detail:Airfield.Blend(color,detail,(int)(edge*(256d/24)));
                }
                pixels[j*n+i]=color;
            }
        }))return null;
        return Freeze(pixels,n);
    }
}

public sealed partial class MapPane
{
    readonly record struct FramePose(View View, int Width, int Height, double Yaw, double Pitch, double Exaggeration, double OriginZ)
    {
        // A reversible wheel step can return one IEEE-754 rounding unit
        // away from its origin. Only tolerate differences far below one
        // micron in world space, including the camera elevation.
        internal bool Same(FramePose other) =>
            Width == other.Width && Height == other.Height && Yaw == other.Yaw && Pitch == other.Pitch &&
            Exaggeration == other.Exaggeration && Abs(OriginZ-other.OriginZ) < 1e-7 &&
            Abs(View.Width-other.View.Width) < 1e-7 &&
            Abs(View.X(other.View.Center)) < 1e-7 && Abs(View.Y(other.View.Center)) < 1e-7;
    }
    sealed record Detail(ProfileKey Key, FramePose Pose, int Side, bool Depth, View Bounds, Terrain? Source,
        BitmapSource? Picture, Terrain.MaterialGrid? Grid, Elevation Data, Terrain? Model);
    readonly List<Detail> recentDetail = [];

    // Only exact poses may use a projected bitmap. A plan or a model material
    // instead covers the entire source square, even when the viewport moves.
    Terrain? LookupDetail(ProfileKey key, Terrain source, FramePose pose, int n, bool depth)
    {
        for (int i = 0; i < recentDetail.Count; i++)
        {
            var item = recentDetail[i];
            if (item.Key != key || item.Side != n || item.Depth != depth || item.Bounds != source.Bounds) continue;
            Terrain? result;
            if (!depth) result = source with { Plan = item.Picture, Data = item.Data };
            else if (item.Model != null)
            {
                if (!ReferenceEquals(source.Model, item.Source?.Model)) continue;
                result = item.Model;
            }
            else
            {
                if (!item.Pose.Same(pose) || !SurfaceFrame.CanResolve(source)) continue;
                result = source with { Screen = item.Picture, Grid = item.Grid, Data = item.Data };
            }
            if (i > 0) { recentDetail.RemoveAt(i); recentDetail.Insert(0,item); }
            return result;
        }
        return null;
    }

    Terrain.MaterialGrid? FindGrid(ProfileKey key, Terrain.Still request, int n)
    {
        if (recentDetail.Count == 0) return null;
        var bounds = SurfaceFrame.Footprint(request);
        Terrain.MaterialGrid? best = null;
        double closest = double.PositiveInfinity;
        foreach (var d in recentDetail)
        {
            if (d.Key != key || d.Grid is not { } grid || grid.Side != n) continue;
            var b = grid.Bounds;
            // City coordinates and shadows are local to the original grid.
            if (grid.Navigation!=null && !ReferenceEquals(d.Source,request.Source))continue;
            if (request.Source.BuildingsModel != null && b != request.Source.Bounds) continue;
            // Preserve the fine sampling pitch. Footprint includes a collar;
            // an oblique screen must also pass Resolve's actual coverage test.
            if (b.Width > bounds.Width * 1.01 || b.Width < bounds.Width * .77) continue;
            double distance = Max(Abs(b.X(bounds.Center)), Abs(b.Y(bounds.Center)));
            if (distance > b.Width * .15) continue;
            double error = Abs(b.Width - bounds.Width) + 2 * distance;
            if (error < closest) { best = grid; closest = error; }
        }
        return best;
    }

    void RememberDetail(ProfileKey key, FramePose pose, Terrain source, Terrain enriched, int n, bool depth, long memory)
    {
        var picture = depth ? enriched.Screen : enriched.Plan;
        // Keep the source only for entries sharing its WPF geometry.
        var model = depth && picture == null ? enriched : null;
        var entry = new Detail(key, pose, n, depth, source.Bounds, model == null && enriched.Grid?.Navigation==null ? null : source,
            picture, enriched.Grid, enriched.Data, model);
        recentDetail.RemoveAll(d => d.Key.Source != key.Source || d.Key.Revision != key.Revision ||
            d.Key==key && d.Depth==depth && d.Side==n && d.Bounds==source.Bounds &&
            (picture==null || !depth || pose.Same(d.Pose)));
        recentDetail.Insert(0,entry);
        long total = 0, limit = Min(156L << 20, memory / 44);
        var counted = new HashSet<object>(ReferenceEqualityComparer.Instance);
        int keep = 0;
        foreach (var d in recentDetail)
        {
            if (d.Picture is { } image) total += 4L * image.PixelWidth * image.PixelHeight;
            else total += 4L * d.Side * d.Side;
            if (d.Grid != null && counted.Add(d.Grid))
                total += (4L+(d.Grid.VisualHeights==null?0:4)+(d.Grid.Navigation==null?0:4))*d.Side*d.Side;
            if (d.Data.Local != null && counted.Add(d.Data.Local)) total += 5L * d.Data.Local.Heights.Length;
            if (d.Source != null && counted.Add(d.Source) && !resident.Any(r=>ReferenceEquals(r.sheet,d.Source))) total += d.Source.CacheBytes;
            if (keep>0 && (total > limit || keep>=2)) break;
            keep++;
        }
        if (recentDetail.Count > keep) recentDetail.RemoveRange(keep, recentDetail.Count - keep);
    }

    Terrain? NavigationDetail(Terrain current)
    {
        if(!Depth || !Refine || Mode!="relief" || Atlas==null)return null;
        var key=Key;
        foreach(var d in recentDetail)
            if(d.Depth && d.Key==key && ReferenceEquals(current,d.Source))
                return d.Grid?.Navigation??(UseMeshMaterial ? d.Model:null);
        return null;
    }

    BitmapSource? MovingPlan(Terrain current)
    {
        if (!interactive || Depth || !Ultra || Atlas == null) return null;
        foreach (var d in recentDetail)
            if (!d.Depth && d.Bounds == current.Bounds && d.Key == Key) return d.Picture;
        return null;
    }
}
