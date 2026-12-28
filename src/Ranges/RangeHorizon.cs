using static System.Math;
namespace Director;

// From the unit, each bearing has a running skyline. Store the greatest
// rise/run up to each distance, not just the highest point along the ray.
// A ridge beyond a point must not hide it, especially on the lower hemisphere.
internal sealed class RangeHorizon
{
    readonly int bearings, samples;
    readonly double radius;
    internal double Radius=>radius;
    internal int Bearings=>bearings;
    internal int Samples=>samples;
    readonly float[] slopes;

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal RangeHorizon(SightSurface surface, Geo origin, double altitude, double radius, int bearings,int radialSteps=0,CancellationToken token=default)
    {
        this.radius=radius;
        this.bearings=bearings;
        // Denser samples near the unit, where small features subtend large angles.
        samples=radialSteps>0?radialSteps:bearings<=24 ? 48 : 160;
        slopes=new float[bearings*samples];
        if(radialSteps>0)
        {
            surface.Sample(origin.Lat,origin.Lon,Nav.MercY(origin.Lat),out double step);
            if(step<=0){Array.Fill(slopes,float.NaN);return;}
        }
        var sampler=new SightSampler(surface);
        double lonScale=Nav.XScale(origin.Lat);
        // Work directly in the resident height lattice. Preserve the regular
        // sampler for survey overlays, the origin neighbourhood and off-tile
        // samples. No map loads or Mercator conversion inside the grid loop.
        var local=surface.Near.Dcs.Length==0 ? surface.Near.Local : null;
        var region=surface.Near.Region;
        int end=local==null || region==null ? 0 : local.W-1;
        double scale=end>0 ? end/region!.Width : 0;
        double x0=end*.5+(region?.X(origin)??0)*scale;
        double y0=end*.5-(region?.Y(origin)??0)*scale;
        double xScale=scale*Nav.XScale(region?.Center.Lat??origin.Lat);
        if(radialSteps>=512)SceneWorkers.ForRows(0,bearings,SceneWorkers.Options(token,bearings,40),Scan);
        else for(int i=0;i<bearings && !token.IsCancellationRequested;i++)Scan(i);

        void Scan(int i)
        {
            var (sin,cos)=SinCos(2*PI*i/bearings);
            double lon=cos/lonScale,lat=sin/Nav.M;
            double dx=lon*xScale,dy=-sin*scale;
            int start=i*samples;
            double highest=double.NegativeInfinity;
            slopes[start]=float.NegativeInfinity;
            for(int j=1;j<samples;j++)
            {
                double t=(double)j/samples;
                double d=radius*t*(.1+.9*t);
                double x=x0+dx*d,y=y0+dy*d;
                double ground;
                if(x>=0 && x<end && y>=0 && y<end && d*scale>3)
                {
                    int w=end+1,k=(int)y*w+(int)x;
                    var heights=local!.Heights;
                    if(radialSteps>=256)ground=HeightFilter.Grid(heights,w,w,x,y);
                    else
                    {
                        double u=x-(int)x,v=y-(int)y;
                        double top=heights[k]+u*(heights[k+1]-heights[k]);
                        double bottom=heights[k+w]+u*(heights[k+w+1]-heights[k+w]);
                        ground=top+v*(bottom-top);
                    }
                    if(radialSteps>0 && (local.Types[(int)Round(y)*w+(int)Round(x)]&15)==0)ground=double.NaN;
                }
                else
                {
                    double yLat=origin.Lat+lat*d;
                    ground=sampler.Sample(yLat,origin.Lon+lon*d,out double gap);
                    if(radialSteps>0 && gap<=0)ground=double.NaN;
                }
                if(radialSteps==0)ground=Max(0,ground);
                highest=Max(highest,(ground-altitude)/d);
                slopes[start+j]=(float)highest;
            }
        }
    }

    // Signed metres above the intervening terrain as seen from the unit.
    // Use only samples before the target. The caller tests the endpoint itself.
    internal double Clearance(double east,double north,double rise)
    {
        double d=Sqrt(east*east+north*north);
        double t=(Sqrt(.01+3.6*d/radius)-.1)/1.8;
        int j=Min(samples-1,(int)(t*samples));
        if(j<=0)return double.IsNaN(slopes[0])?double.NaN:double.PositiveInfinity;
        double angle=Atan2(north,east)*bearings/(2*PI);
        if(angle<0)angle+=bearings;
        int i=Min(bearings-1,(int)angle);
        double a=slopes[i*samples+j],b=slopes[((i+1)%bearings)*samples+j];
        return rise-d*(a+(b-a)*(angle-i));
    }
}
