using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

public partial record Terrain
{
    // The initial view and discontinuous jumps have no local chart to move.
    // Use the same geographic samples and lighting. Only a transition
    // from an existing city plan waits for its frozen buildings. Never
    // cache this preview or treat it as a completed foreground.
    internal bool FirstPass { get; init; }
    static void StartFirstPass(Atlas atlas, View bounds, bool depth, string style, MapLight light,
        GroundField original, Action<Terrain> show, CancellationToken ct,Task<CityLayer?>? buildings=null)
    {
        const int side = 513;
        int stride = (original.W - 1) / (side - 1);
        var small = new GroundField(side, side)
        {
            Spacing = Math.Max(bounds.Width / (side - 1), original.Spacing),
            Regional = original.Regional,
            Zones = original.Zones == null ? null : new byte[side * side]
        };
        for (int y = 0; y < side; y++)
        {
            if(ct.IsCancellationRequested)return;
            for (int x = 0, i = y * side, k = y * stride * original.W; x < side; x++, i++, k += stride)
            {
                small.Types[i] = original.Types[k];
                small.Heights[i] = original.Heights[k];
                if (small.Zones != null) small.Zones[i] = original.Zones![k];
            }
        }
        _ = Task.Run(async () =>
        {
            try
            {
                if(ct.IsCancellationRequested)return;
                var quick = await Bake(new(atlas,bounds,depth,style=="sat"?"relief":style,
                    false,side,default,light)
                {
                    Motion=true,OfflineOverview=true,FirstPass=small
                },ct).ConfigureAwait(false);
                if(quick==null || ct.IsCancellationRequested)return;
                if(buildings!=null)
                {
                    // A flat plan already shows roofs. Reuse the exact
                    // frozen buildings from the foreground bake on the
                    // preview terrain at the same geographic extent.
                    var city=await buildings.ConfigureAwait(false);
                    if(ct.IsCancellationRequested)return;
                    if(city?.Mesh is not {Children.Count:>0} mesh || city.Visible==0 ||
                        quick.Model is not Model3DGroup ground)return;
                    var model=new Model3DGroup();
                    foreach(var part in ground.Children)model.Children.Add(part);
                    model.Children.Add(mesh);
                    model.Freeze();
                    quick=quick with { Model=model,City=city.Layout,Houses=city.Layout.Models,
                        CityCount=city.Visible,CityFaces=city.Faces,BuildingsModel=mesh };
                }
                if (!ct.IsCancellationRequested) show(quick with { FirstPass = true });
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }, ct);
    }
}

public sealed partial class MapPane
{
    // When a large static mesh has not been uploaded, project its *full*
    // elevation grid on a worker. This uses the same perspective, z-buffer
    // and world coordinates as the fine pass. Never flatten buildings or
    // bridges. On incomplete coverage fall back to the original WPF mesh.
    sealed record Projection(Terrain Source, Terrain Frame, View Area, double Yaw, double Pitch, double Vertical, Size Viewport)
    {
        public bool Matches(MapPane pane) => pane.Depth && pane.Area == Area && pane.Yaw == Yaw &&
            pane.Pitch == Pitch && pane.Vertical == Vertical && pane.RenderSize == Viewport;
    }
    Projection? baseProjection;
    Task<Projection?>? ProjectBase(Terrain? tile, CancellationToken token, int delay = 0)
    {
        if(UseMeshMaterial)return null;
        // Small CPU-only systems respond sooner by submitting the existing
        // 3D model directly. The sharp frame remains an asynchronous pass.
        if(SceneWorkers.Logical<=6 && !Graphics.Gpu)return null;
        if (!Depth || !Refine || tile?.MovingModel == null || tile.Prepared ||
            !SurfaceFrame.CanResolve(tile) || ground.Uploaded(tile) || NavigationDetail(tile)!=null || ActualWidth < 2 || ActualHeight < 2) return null;
        if (baseProjection is { } old && ReferenceEquals(old.Source,tile) && old.Matches(this))
            return Task.FromResult<Projection?>(old);
        var viewport = RenderSize;
        double angle = Yaw, tilt = Pitch, vertical = Vertical;
        var area = Area;
        var camera = new CameraView(area,ActualWidth,ActualHeight,angle*Nav.Rad,tilt*Nav.Rad,vertical,tile.Data,tile.Bounds);
        double scale = Math.Max(1,VisualTreeHelper.GetDpi(this).DpiScaleX);
        var request = new Terrain.Still(tile,camera,area,vertical,(int)Math.Ceiling(ActualWidth*scale),
            (int)Math.Ceiling(ActualHeight*scale),true);
        return Draw();
        async Task<Projection?> Draw()
        {
            try
            {
                if (delay > 0 && !await SceneWorkers.Completed(Task.Delay(delay,token)).ConfigureAwait(false))return null;
                using var timing=RenderTrace.Measure("projection.base");
                var result = await Task.Run(()=>SurfaceFrame.Reproject(request,token)).ConfigureAwait(false);
                if (!token.IsCancellationRequested && result.Screen != null) return new(tile,result,area,angle,tilt,vertical,viewport);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
            return null;
        }
    }

    bool CoversPlan(Terrain plan)
    {
        var b=plan.Bounds;
        return plan.Model==null && !plan.FirstPass && plan.CityCount>0 && Buildings &&
            plan.Revision==Atlas?.Revision && Abs(b.X(Area.Center))+.5*Area.Width<=b.Width*.5 &&
            Abs(b.Y(Area.Center))+.5*Area.Width*Ratio<=b.Width*.5 && b.Width<Area.Width*3;
    }
    bool NeedsFirstPass(bool depth)
    {
        if (!IsLoaded || Atlas?.Ground == null) return false;
        if(depth && Scene!=null && CoversPlan(Scene))return false;
        if (Scene == null || !ContainsFrame(Scene, Area, Pitch)) return true;
        if (depth && Scene.Model == null) return true;
        // A coarser district with real roofs still provides better
        // continuity than a terrain-only preview when switching to 3D.
        if(depth && Buildings && Scene.CityCount>0 && PixelRatio(Scene)<=12)return false;
        return PixelRatio(Scene) > 4.5;
    }
}

public partial class Raster
{
    // The bundled raster uses Web Mercator. Convert the columns only once
    // and use the closest source sample for this short-lived backdrop.
    internal int Column(double lon) => (int)Round((.5 + lon / 360) * world - x0);
    internal ReadOnlySpan<short> Row(double latitude)
    {
        int row=(int)Round(Nav.MercY(latitude)*world-y0);
        return (uint)row < h ? arr.AsSpan(row*w,w) : default;
    }
}

public partial record Terrain
{
    internal static View OuterExtent(View bounds) =>
        bounds with { Width = Max(5600000, bounds.Width * 2) };

    internal static Terrain? OfflineBackground(Atlas atlas, Raster raster, MapLight light, CancellationToken token,bool outer=false)
    {
        int n=outer?513:1025;
        int meshSide=outer?129:257;
        int stride=(n-1)/(meshSide-1);
        var bounds=atlas.Ground?.Extent() ?? raster.Extent();
        // A tilted, off-centre theatre view can look beyond the square DCS
        // grid. Sample the real geographic footprint without stretching the
        // edge pixels. Unknown cells keep the normal no-data colour.
        if(outer)bounds=OuterExtent(bounds);
        var sky=Sky.For(light);
        double step=bounds.Width/(n-1);
        var palette = new MapPalette(bounds,atlas.Region,step,sky);
        var tints = TerrainColors.Tints(atlas.Region);
        var samples = new float[meshSide*meshSide];
        using var flat = new MapBuffer<int>(n);
        using var relief = new MapBuffer<int>(n);
        var day = flat.Data; var sun = relief.Data;
        var columns = new int[n];
        for(int i=0;i<n;i++)
            columns[i] = raster.Column(bounds.Center.Lon+(i-n/2)*step/Nav.XScale(bounds.Center.Lat));
        SceneWorkers.ForRows(0,n,SceneWorkers.Options(token,n,25),j =>
        {
            var row=raster.Row(bounds.Center.Lat+(n/2-j)*step/Nav.M);
            for(int i=0;i<n;i++)
            {
                int k=j*n+i, x=columns[i];
                if((uint)x>=row.Length) { sun[k]=day[k]=TerrainColors.Blank(i,j); continue; }
                int h=row[x];
                if(j%stride==0 && i%stride==0) samples[j/stride*meshSide+i/stride]=h;
                if(h==0) { sun[k]=sky.Sea; day[k]=MapPalette.DayWater[1]; continue; }
                double slope=(row[Min(row.Length-1,x+1)]-row[Max(0,x-1)])/(step*2);
                day[k]=palette.DayTint(h);
                sun[k]=sky.Illuminate(tints[Min(13000,h+1000)],slope,0,0);
            }
        });
        BitmapSource Bitmap(int[] pixels)
        {
            var b=BitmapSource.Create(n,n,96,96,PixelFormats.Bgr32,null,pixels,n*4);
            b.Freeze();
            return b;
        }
        if(ReliefMesh.Create(samples,meshSide,bounds.Width,token,n,true) is not {} result)return null;
        var mesh=result.geometry;
        var texture=Bitmap(sun);
        var model=new Model3DGroup();
        model.Children.Add(new GeometryModel3D(mesh,OpaqueRelief(texture,n)));
        model.Children.Add(new AmbientLight(sky.Ambient));
        model.Children.Add(new DirectionalLight(sky.Key,sky.Direction));
        model.Freeze();
        return new(bounds,atlas.OfflineSlice(bounds),texture,model,[],Ui.T("离线概览"),mesh.Positions.Count)
        {
            FirstPass=true, Prepared=true, Plan=Bitmap(day), Light=light, Revision=atlas.Revision
        };
    }
}
