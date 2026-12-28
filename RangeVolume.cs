using static System.Math;
namespace Director;

internal static partial class RangeRenderer
{
    // Each vertical column is relative to the unit. Top and Bottom delimit
    // the remaining solid. Lift is the height of air removed by a nearer
    // obstacle, excluding both the ground and the space outside the sphere.
    internal readonly record struct Column3D(double Distance,double Top,double Bottom,double Lift,bool Cut);

    internal readonly record struct AirGap(float Bottom,float Top);
    internal sealed record RangeVolume(int Bands,Column3D[] Columns,int GapBands,AirGap[] Gaps,double Altitude)
    {
        internal static RangeVolume Build(SightSurface surface,RangeKey key,CancellationToken token,bool parallel=true)
        {
            using var timing=RenderTrace.Measure("range.volume");
            var (at,altitude,r,steps)=key;
            int bands=steps/4, probes=steps>=192?20:steps>=96?12:steps>=48?6:4;
            int count=bands*probes;
            var columns=new Column3D[steps*(bands+1)];
            int gapBands=steps>=48?bands*2:bands;
            var gaps=new AirGap[steps*(gapBands+1)];
            var distances=new double[count+1];
            for(int k=1;k<=count;k++)distances[k]=r*Sin(k*PI/(2*count));
            // More samples close to the origin, where even a low crest
            // subtends a large angle. Keep the sphere rings evenly spaced.
            for(int k=1;k<probes;k++)distances[k]*=(double)k/probes;
            double lonScale=Nav.XScale(at.Lat);
            double center=surface.Height(at)-altitude;
            var sampler=new SightSampler(surface);
            if(parallel && steps>=192)SceneWorkers.ForRows(0,steps,SceneWorkers.Options(token,steps,40),Scan);
            else for(int i=0;i<steps && !token.IsCancellationRequested;i++)Scan(i);
            return new(bands,columns,gapBands,gaps,altitude);

            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
            void Scan(int i)
            {
                int start=i*(bands+1);
                var (sin,cos)=SinCos(i*2*PI/steps);
                double lat=sin/Nav.M,lon=cos/lonScale;
                columns[start]=new(0,r,Max(-r,center),0,center> -r);
                int gapStart=i*(gapBands+1);
                float foot=(float)Max(-r,center);
                gaps[gapStart]=new(foot,foot);
                bool ended=false;
                double slope=double.NegativeInfinity;
                double prevGround=center;
                int stride=count/gapBands;
                for(int k=1;k<=count;k++)
                {
                    if((k&63)==0 && token.IsCancellationRequested)return;
                    // Once the visible envelope has closed, only gap samples
                    // are stored. Intermediate heights no longer affect slope.
                    if(ended && k%stride!=0)continue;
                    double d=distances[k];
                    double y=at.Lat+d*lat;
                    double ground=sampler.Sample(y,at.Lon+d*lon,out double spacing)-altitude;
                    // The steepest preceding line of sight sets the lower
                    // envelope even after the far side of a mountain drops.
                    double cap=Sqrt(Max(0,(r-d)*(r+d)));
                    double baseHeight=Max(ground,d*slope);
                    // Beyond the last visible point the sphere may still contain
                    // blocked air. Close its lower surface against the actual
                    // ground or lower hemisphere, whichever is higher.
                    if(k%stride==0)
                    {
                        double floor=Clamp(ground,-cap,cap);
                        double roof=spacing==0 ? floor : Clamp(baseHeight,floor,cap);
                        gaps[gapStart+k/stride]=new((float)floor,(float)roof);
                    }
                    if(ended)continue;
                    if(baseHeight>=cap)
                    {
                        // The first meeting with the upper hemisphere ends
                        // this bearing. Intersect the previous tangent and the
                        // actual uphill segment separately to avoid pulling
                        // the cut in front of the ridge.
                        double left=distances[k-1],right=d;
                        if(slope>0)right=Min(right,r/Sqrt(1+slope*slope));
                        double grade=(ground-prevGround)/(d-left);
                        double TerrainAt(double x)=>ground+(x-d)*grade;
                        if(ground>=cap && TerrainAt(right)>Sqrt(Max(0,(r-right)*(r+right))))
                        {
                            for(int b=0;b<22;b++)
                            {
                                double mid=(left+right)*.5;
                                if(TerrainAt(mid)>Sqrt(Max(0,(r-mid)*(r+mid))))right=mid;
                                else left=mid;
                            }
                        }
                        double z=Sqrt(Max(0,(r-right)*(r+right)));
                        double lift=spacing==0?0:Max(0,z-Max(-z,TerrainAt(right)));
                        var rim=new Column3D(right,z,z,lift,right<r || center> -r);
                        int j=(k+probes-1)/probes;
                        Array.Fill(columns,rim,start+j,bands+1-j);
                        ended=true;
                        slope=Max(slope,ground/d);
                        continue;
                    }
                    slope=Max(slope,ground/d);
                    prevGround=ground;
                    if(k%probes!=0)continue;
                    double bottom=Max(-cap,baseHeight);
                    double removed=spacing==0?0:Max(0,bottom-Max(-cap,ground));
                    columns[start+k/probes]=new(d,cap,bottom,removed,baseHeight> -cap);
                }
            }
        }
    }

    readonly record struct ProjectedColumn(Point High,Point Low,double HighW,double LowW,double TopFacing,double BottomFacing,Column3D World);
    const double NearW=.02;
    // The camera projection clamps the denominator for point symbols. A
    // triangle crossing the camera must instead be cut before division.
    // Interpolate relative to the optical centre in homogeneous coordinates.
    static Point OnNearPlane(Point a,double wa,Point b,double wb,double midX,double midY)
    {
        double t=(NearW-wa)/(wb-wa);
        double u=(1-t)*Max(NearW,wa)/NearW,v=t*Max(NearW,wb)/NearW;
        return new(midX+(a.X-midX)*u+(b.X-midX)*v,midY+(a.Y-midY)*u+(b.Y-midY)*v);
    }

    // Both surfaces of a column share a horizontal position. Convert the
    // local east/north offset directly into camera axes, once per column.
    readonly struct RangeProjection(RangeView view,RangeKey key)
    {
        readonly double east=view.Area.X(key.At),north=view.Area.Y(key.At);
        readonly double eastRatio=Nav.XScale(view.Area.Center.Lat)/Nav.XScale(key.At.Lat);
        readonly double inv=2*view.Camera.Aperture/view.Area.Width;
        readonly double rise=key.Altitude-view.Camera.Z;
        internal (double Right,double Forward) Axes(double dx,double dy)
        {
            double x=east+dx*eastRatio,y=north+dy;
            var cam=view.Camera;
            return (x*cam.CosR-y*cam.SinR,x*cam.SinR+y*cam.CosR);
        }
        internal Point PointAt((double Right,double Forward) axes,double z,out double depth,out double w)
        {
            var cam=view.Camera;
            double h=(rise+z)*view.Vertical;
            depth=axes.Forward*cam.CosP-h*cam.SinP;
            w=1+depth*inv;
            double k=cam.Scale/Max(NearW,w);
            return new(view.Width*.5+k*axes.Right,view.Height*.5-k*(axes.Forward*cam.SinP+h*cam.CosP));
        }
    }

    // Close the upper dome against the terrain/skyline surface, not against
    // a horizontal disc. Project both surfaces from the same world vertices.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal static Shell ProjectVolume(RangeView view,RangeKey key,RangeVolume volume,bool showShadow,CancellationToken token)
    {
        using var timing=RenderTrace.Measure("range.project");
        var (at,altitude,r,steps)=key;
        int bands=volume.Bands;
        var cam=view.Camera;
        double scale=Nav.XScale(at.Lat)/Nav.XScale(view.Area.Center.Lat);
        double inv=2*cam.Aperture/view.Area.Width;
        double nx=(-cam.SinR*cam.CosP-inv*view.Area.X(at))*scale;
        double ny=-cam.CosR*cam.CosP-inv*view.Area.Y(at);
        double nz=cam.SinP/view.Vertical-inv*(altitude-cam.Z);
        double plane=inv*r*r;
        bool wires=view.Depth && !view.Dense && r*cam.Scale>14;
        bool inside=r>=view.Area.Width*.8;
        bool solid=view.Depth && showShadow;
        var depth=solid?ShadowDepth.Project(view,key,volume,token):null;
        var center=view.Project(at,altitude);
        double epsilon=Max(.25,Min(8,r*.0006));
        int cuts=0;
        using var body=new RangePath(view,true);
        using var boundary=new RangePath(view);
        using var grid=new RangePath(view);
        using var shade=new RangePath(view,true);
        using var dashes=new RangePath(view);
        // At most 49 columns per row. Avoid two temporary heap arrays per
        // site on every camera update in a dense mission.
        Span<ProjectedColumn> previous=stackalloc ProjectedColumn[bands+1];
        Span<ProjectedColumn> current=stackalloc ProjectedColumn[bands+1];
        var projection=new RangeProjection(view,key);
        for(int i=0;i<=steps && !token.IsCancellationRequested;i++)
        {
            int ray=i%steps;
            var (sin,cos)=SinCos(ray*2*PI/steps);
            double radial=nx*cos+ny*sin;
            // In plan every height in a column maps to one point. Project
            // the bearing once and keep its true horizontal distance.
            var direction=view.Depth?default:new Vector(cos*cam.Scale/scale,-sin*cam.Scale);
            bool spoke=wires && i<steps && ray%(steps/4)==0;
            bool rimOnly=!view.Depth && !showShadow;
            for(int j=rimOnly?bands:0;j<=bands;j++)
            {
                var c=volume.Columns[ray*(bands+1)+j];
                if(!rimOnly && j>0 && c.Distance==current[j-1].World.Distance)current[j]=current[j-1];
                else
                {
                    var p=view.Depth?projection.Axes(cos*c.Distance,sin*c.Distance):default;
                    double highW=1;
                    var high=view.Depth?projection.PointAt(p,c.Top,out _,out highW):center+direction*c.Distance;
                    double lowW=highW;
                    var low=!view.Depth || c.Bottom==c.Top?high:projection.PointAt(p,c.Bottom,out _,out lowW);
                    double facing=c.Distance*radial-plane;
                    current[j]=new(high,low,highW,lowW,facing+nz*c.Top,facing+nz*c.Bottom,c);
                    if(c.Cut)cuts++;
                    if(spoke && j>0)
                    {
                        if(!inside)Line(grid,current[j-1].High,current[j-1].HighW,high,highW);
                        Line(grid,current[j-1].Low,current[j-1].LowW,low,lowW);
                    }
                }
                if(i==0 || j==0 || rimOnly)continue;
                var a=previous[j-1];var b=previous[j];var f=current[j-1];var g=current[j];
                if(a.World.Distance==b.World.Distance && f.World.Distance==g.World.Distance)continue;
                Face(a,b,f);
                Face(f,b,g);
            }
            if(i>0)
            {
                var a=previous[bands];var b=current[bands];
                if(!view.Depth)body.Face(center,a.High,b.High);
                if(view.Dense || !view.Depth || a.World.Cut || b.World.Cut)Line(boundary,a.High,a.HighW,b.High,b.HighW);
                else if(wires)Line(grid,a.High,a.HighW,b.High,b.HighW);
            }
            var swap=previous;previous=current;current=swap;
        }
        return new(body,boundary,grid,shade,dashes,cuts,depth);

        Point Clip(Point a,double wa,Point b,double wb)=>OnNearPlane(a,wa,b,wb,view.Width*.5,view.Height*.5);
        void Line(RangePath path,Point a,double wa,Point b,double wb)
        {
            if(wa<NearW && wb<NearW)return;
            if(wa<NearW)a=Clip(a,wa,b,wb);
            if(wb<NearW)b=Clip(a,wa,b,wb);
            path.Segment(a,b);
        }
        void Surface(Point a,double wa,Point b,double wb,Point c,double wc)
        {
            if(wa>=NearW && wb>=NearW && wc>=NearW){body.Face(a,b,c);return;}
            if(wa<NearW && wb<NearW && wc<NearW)return;
            // Rotate the odd vertex into a. The other two are on the same side.
            if((wa<NearW)==(wb<NearW))(a,wa,c,wc)=(c,wc,a,wa);
            else if((wa<NearW)==(wc<NearW))(a,wa,b,wb)=(b,wb,a,wa);
            var u=Clip(a,wa,b,wb);var v=Clip(a,wa,c,wc);
            if(wa>=NearW)body.Face(a,u,v);
            else {body.Face(b,c,u);body.Face(c,v,u);}
        }
        void Face(ProjectedColumn a,ProjectedColumn b,ProjectedColumn c)
        {
            if(view.Depth)
            {
                Surface(a.High,a.HighW,b.High,b.HighW,c.High,c.HighW);
                Surface(a.Low,a.LowW,b.Low,b.LowW,c.Low,c.LowW);
            }
            if(view.Depth && (!view.Dense || !a.World.Cut && !b.World.Cut && !c.World.Cut))
            {
                if(Min(a.HighW,Min(b.HighW,c.HighW))>=NearW)
                    Contour(a.High,b.High,c.High,a.TopFacing/a.HighW,b.TopFacing/b.HighW,c.TopFacing/c.HighW);
                if(!a.World.Cut && !b.World.Cut && !c.World.Cut && Min(a.LowW,Min(b.LowW,c.LowW))>=NearW)
                    Contour(a.Low,b.Low,c.Low,a.BottomFacing/a.LowW,b.BottomFacing/b.LowW,c.BottomFacing/c.LowW);
            }
            // The cut face projects to the same ground coordinates in plan.
            // Its translucent fill and dashed edge are independent of the body.
            if(solid || !showShadow || Max(a.World.Lift,Max(b.World.Lift,c.World.Lift))<=epsilon)return;
            if(Min(a.World.Lift,Min(b.World.Lift,c.World.Lift))>epsilon)
            {
                shade.Face(a.Low,b.Low,c.Low);
                return;
            }
            if((a.World.Lift>epsilon)==(b.World.Lift>epsilon))(a,c)=(c,a);
            else if((a.World.Lift>epsilon)==(c.World.Lift>epsilon))(a,b)=(b,a);
            var u=Cross(a.Low,b.Low,a.World.Lift-epsilon,b.World.Lift-epsilon);
            var v=Cross(a.Low,c.Low,a.World.Lift-epsilon,c.World.Lift-epsilon);
            if(a.World.Lift>epsilon)shade.Face(a.Low,u,v);
            else {shade.Face(b.Low,c.Low,u);shade.Face(c.Low,v,u);}
            if(!view.MergedShadows)dashes.Segment(u,v);
        }
        static Point Cross(Point a,Point b,double x,double y)=>a+(b-a)*(x/(x-y));
        void Contour(Point a,Point b,Point c,double x,double y,double z)
        {
            if((x<0)==(y<0))
            {
                if((x<0)==(z<0))return;
                boundary.Segment(Cross(c,a,z,x),Cross(c,b,z,y));
            }
            else if((x<0)==(z<0))boundary.Segment(Cross(b,a,y,x),Cross(b,c,y,z));
            else boundary.Segment(Cross(a,b,x,y),Cross(a,c,x,z));
        }
    }
}
