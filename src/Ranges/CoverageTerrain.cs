using System.Runtime.CompilerServices;
using static System.Math;
namespace Director;

internal static partial class RangeRenderer
{
    // One terrain lookup per camera, shared by all sources. Each pixel refers
    // to the foremost piece of ground, even on a folded mountainside.
    internal readonly record struct GroundPoint(float East,float North);
    internal sealed record GroundMap(int Width,int Height,GroundPoint[] Points);
    internal readonly record struct MeshPoint(float X,float Y,float H,float Q);
    static GroundMap CoverageGround(RangeView view,int width,int height,CancellationToken ct)
    {
        var cam=view.Camera;
        var area=view.Area;
        var data=view.Surface;
        double sx=width/view.Width,sy=height/view.Height;
        float[] z=new float[width*height];
        Array.Fill(z,float.NegativeInfinity);
        var field=data.Local;
        var region=data.Region;
        var points=new GroundPoint[z.Length];
        if(cam.Three)
        {
            // Use the actual DEM, not the visually exaggerated elevation,
            // to calculate visibility. Exaggeration only affects projection.
            var bounds=region??new View(area.Center,area.Width*3);
            double extent=Min(bounds.Width,area.Width*4);
            if(bounds.Width>extent)bounds=new View(area.Center,extent);
            int n=Clamp((int)Ceiling(extent/area.Width*width*.85),128,Clamp(width*2+64,128,1600));
            if(field!=null && bounds==region)n=Min(n,field.W-1);
            double size=bounds.Width/n;
            double east0=area.X(bounds.Center),north0=area.Y(bounds.Center);
            double eastStep=size*Nav.XScale(area.Center.Lat)/Nav.XScale(bounds.Center.Lat);
            double inverse=2*cam.Aperture/area.Width;
            double scale=cam.Scale;
            bool direct=field!=null && data.Dcs.Length==0 && bounds==region && (field.W-1)%n==0;
            var jobs=SceneWorkers.Options(ct,n,35);
            SceneWorkers.ForRows(0,(n+23)/24,jobs,band=>
            {
                var row=new MeshPoint[n+1];
                var next=new MeshPoint[n+1];
                int start=band*24;
                for(int j=start;j<=Min(start+24,n);j++)
                {
                    double north=north0+(n*.5-j)*size;
                    int gy=direct ? (int)Round(j*(field!.W-1d)/n)*field.W:0;
                    for(int i=0;i<=n;i++)
                    {
                        double east=east0+(i-n*.5)*eastStep;
                        double h=direct ? field!.Heights[gy+(int)Round(i*(field.W-1d)/n)] :
                            data.Height(area.Offset(east,north));
                        double forward=east*cam.SinR+north*cam.CosR;
                        double rise=(h-cam.Z)*view.Vertical;
                        double q=1/Max(.02,1+(forward*cam.CosP-rise*cam.SinP)*inverse);
                        double x=width*.5+scale*sx*q*(east*cam.CosR-north*cam.SinR);
                        double y=height*.5-scale*sy*q*(forward*cam.SinP+rise*cam.CosP);
                        next[i]=new((float)x,(float)y,(float)(h*q),(float)q);
                        if(i==0 || j==start)continue;
                        Raster(row[i-1],row[i],next[i-1]);
                        Raster(next[i],next[i-1],row[i]);
                    }
                    (row,next)=(next,row);
                }
            });
        }

        SceneWorkers.ForRows(0,height,SceneWorkers.Options(ct,height,35),y=>
        {
            for(int x=0;x<width;x++)
            {
                int k=y*width+x;
                double dx=(x+.5)/sx-view.Width*.5,dy=(y+.5)/sy-view.Height*.5;
                var h=z[k];
                var pos=cam.OnPlane(dx,dy,float.IsFinite(h)?h:cam.Z);
                if(!float.IsFinite(h))
                {
                    // Plan views have no relief displacement. At the edge of
                    // a 3D tile use the available coarser terrain as a fallback.
                    for(int i=0;i<(cam.Three?3:0);i++)
                    {
                        h=(float)data.Height(pos);
                        if(cam.Three)pos=cam.OnPlane(dx,dy,h);
                    }
                }
                // The camera mesh only locates the pixel. Its display LOD
                // must never provide the target's physical altitude.
                points[k]=new((float)area.X(pos),(float)area.Y(pos));
            }
        });
        return new(width,height,points);

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Raster(MeshPoint a,MeshPoint b,MeshPoint c)
        {
            int x0=Max(0,(int)Ceiling(Min(a.X,Min(b.X,c.X))-.5));
            int x1=Min(width-1,(int)Floor(Max(a.X,Max(b.X,c.X))-.5));
            if(x0>x1)return;
            int y0=Max(0,(int)Ceiling(Min(a.Y,Min(b.Y,c.Y))-.5));
            int y1=Min(height-1,(int)Floor(Max(a.Y,Max(b.Y,c.Y))-.5));
            if(y0>y1)return;
            float bx=b.X-a.X,by=b.Y-a.Y,cx=c.X-a.X,cy=c.Y-a.Y,det=bx*cy-by*cx;
            if(Abs(det)<1e-8f)return;
            for(int y=y0;y<=y1;y++)
            for(int x=x0;x<=x1;x++)
            {
                float dx=x+.5f-a.X,dy=y+.5f-a.Y;
                float u=(dx*cy-dy*cx)/det,v=(dy*bx-dx*by)/det,w=1-u-v;
                if(Min(w,Min(u,v))<-.00001f)continue;
                float h=(w*a.H+u*b.H+v*c.H)/(w*a.Q+u*b.Q+v*c.Q);
                ref float slot=ref z[y*width+x];
                // All camera rays point below the horizon. At a given
                // pixel the highest intersection is also the closest one.
                float old=slot;
                while(h>old)
                {
                    float found=Interlocked.CompareExchange(ref slot,h,old);
                    if(found==old)break;
                    old=found;
                }
            }
        }
    }
}
