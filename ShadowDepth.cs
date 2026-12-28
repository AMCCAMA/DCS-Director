using System.Buffers;
using static System.Math;
namespace Director;

internal static partial class RangeRenderer
{
    // Accumulate signed entry and exit distances of the closed shadow mesh.
    // Disjoint valleys add just their own thickness, never the gap between
    // them. The retained byte image is independent of user colour and opacity.
    internal sealed class ShadowDepth(int x0,int y0,int width,int height,byte[] density)
    {
        readonly record struct Vertex(float X,float Y,float Q,float D,float W);
        readonly record struct Pair(Vertex Floor,Vertex Roof);
        static readonly ArrayPool<Pair> pairPool=ArrayPool<Pair>.Create(32768,12);
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        public static ShadowDepth? Project(RangeView view,RangeKey key,RangeVolume volume,CancellationToken ct)
        {
            var cam=view.Camera;
            var (at,alt,r,steps)=key;
            var projection=new RangeProjection(view,key);
            int bands=volume.GapBands;
            int w=(int)Ceiling(view.Width*view.Dpi),h=(int)Ceiling(view.Height*view.Dpi);
            int l=w,t=h,right=0,bottom=0;
            double offset=(view.Area.X(at)*cam.SinR+view.Area.Y(at)*cam.CosR)*cam.CosP-(alt-cam.Z)*view.Vertical*cam.SinP;
            double inverse=2*cam.Aperture/view.Area.Width;
            double reach=r*Max(1,Max(view.Vertical,Nav.XScale(view.Area.Center.Lat)/Nav.XScale(at.Lat)));
            // Use the near plane as depth zero if it can intersect the
            // shadow. Its closing face then contributes exactly zero.
            bool clip=1+(offset-reach)*inverse<NearW;
            if(clip)offset=(NearW-1)/inverse;
            Span<double> radii=stackalloc double[bands+1];
            for(int j=0;j<=bands;j++)radii[j]=r*Sin(j*PI/(2*bands));
            var vertices=pairPool.Rent(volume.Gaps.Length);
            try
            {
                for(int i=0;i<steps;i++)
                {
                    if(ct.IsCancellationRequested)return null;
                    var (sin,cos)=SinCos(2*PI*i/steps);
                    for(int j=0;j<=bands;j++)
                    {
                        int k=i*(bands+1)+j;
                        var gap=volume.Gaps[k];
                        double distance=radii[j];
                        var axes=projection.Axes(distance*cos,distance*sin);
                        var a=ProjectPoint(axes,gap.Bottom);
                        var b=gap.Top>gap.Bottom?ProjectPoint(axes,gap.Top):a;
                        vertices[k]=new(a,b);
                        if(gap.Top-gap.Bottom<.05)continue;
                        l=Min(l,(int)Min(a.X,b.X));t=Min(t,(int)Min(a.Y,b.Y));
                        right=Max(right,(int)Max(a.X,b.X));bottom=Max(bottom,(int)Max(a.Y,b.Y));
                    }
                }
                if(l>right || t>bottom)return null;
                int pad=Clamp((int)(r*cam.Scale*view.Dpi*2/bands),4,Max(w,h));
                l=Max(0,l-pad);t=Max(0,t-pad);
                int width=Min(w,right+pad+1)-l,height=Min(h,bottom+pad+1)-t;
                if(width<=0 || height<=0)return null;
                var depth=MapScratch<float>.Pool.Rent(width*height);
                try
                {
                    Array.Clear(depth,0,width*height);
                    for(int i=0;i<steps;i++)
                    {
                        if(ct.IsCancellationRequested)return null;
                        int a=i*(bands+1),b=((i+1)%steps)*(bands+1);
                        for(int j=0;j<bands;j++,a++,b++)
                        {
                            Face(vertices[a],vertices[a+1],vertices[b]);
                            Face(vertices[b],vertices[a+1],vertices[b+1]);
                        }
                    }
                    byte[] pixels=new byte[width*height];
                    bool any=false;
                    for(int k=0;k<pixels.Length;k++)
                    {
                        double d=Max(0,Abs(depth[k])-.00025);
                        if(d<=0)continue;
                        pixels[k]=(byte)Min(255,Round(255*d/(.065+d)));
                        any|=pixels[k]>0;
                    }
                    return any?new(l,t,width,height,pixels):null;

                    void Face(Pair a,Pair b,Pair c)
                    {
                        if(a.Floor==a.Roof && b.Floor==b.Roof && c.Floor==c.Roof)return;
                        Draw(a.Roof,b.Roof,c.Roof,1);
                        Draw(a.Floor,b.Floor,c.Floor,-1);
                    }
                    Vertex Cut(Vertex a,Vertex b)
                    {
                        var p=OnNearPlane(new(a.X,a.Y),a.W,new(b.X,b.Y),b.W,view.Width*view.Dpi*.5,view.Height*view.Dpi*.5);
                        return new((float)p.X,(float)p.Y,(float)(1/NearW),0,(float)NearW);
                    }
                    void Draw(Vertex a,Vertex b,Vertex c,int sign)
                    {
                        if(!clip || a.W>=NearW && b.W>=NearW && c.W>=NearW){Raster(a,b,c,sign);return;}
                        if(a.W<NearW && b.W<NearW && c.W<NearW)return;
                        // Preserve winding for the signed thickness sum.
                        if((a.W<NearW)==(b.W<NearW))(a,b,c)=(c,a,b);
                        else if((a.W<NearW)==(c.W<NearW))(a,b,c)=(b,c,a);
                        var u=Cut(a,b);var v=Cut(a,c);
                        if(a.W>=NearW)Raster(a,u,v,sign);
                        else {Raster(u,b,c,sign);Raster(u,c,v,sign);}
                    }
                    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
                    void Raster(Vertex a,Vertex b,Vertex c,int sign)
                    {
                        // Half-open scanlines give a shared edge to exactly
                        // one triangle. Work scales with covered pixels,
                        // including long, thin cells at grazing angles.
                        if(a.Y>b.Y){(a,b)=(b,a);sign= -sign;}
                        if(b.Y>c.Y){(b,c)=(c,b);sign= -sign;}
                        if(a.Y>b.Y){(a,b)=(b,a);sign= -sign;}
                        int y1=Max(t,(int)Ceiling(a.Y-.5));
                        int y2=Min(t+height,(int)Ceiling(c.Y-.5));
                        if(y1>=y2)return;
                        float bx=b.X-a.X,by=b.Y-a.Y,cx=c.X-a.X,cy=c.Y-a.Y;
                        float det=bx*cy-by*cx;
                        if(Abs(det)<.00001f)return;
                        if(det<0)sign= -sign;
                        float dq=((b.Q-a.Q)*cy-(c.Q-a.Q)*by)/det;
                        float dd=((b.D-a.D)*cy-(c.D-a.D)*by)/det;
                        for(int y=y1;y<y2;y++)
                        {
                            float u=(y+.5f-a.Y)/cy;
                            float xa=a.X+cx*u;
                            float xb=y+.5f<b.Y ? a.X+bx*((y+.5f-a.Y)/by)
                                : b.X+(c.X-b.X)*((y+.5f-b.Y)/(c.Y-b.Y));
                            int x1=Max(l,(int)Ceiling(Min(xa,xb)-.5));
                            int x2=Min(l+width,(int)Ceiling(Max(xa,xb)-.5));
                            float q=a.Q+(c.Q-a.Q)*u+(x1+.5f-xa)*dq;
                            float d=a.D+(c.D-a.D)*u+(x1+.5f-xa)*dd;
                            for(int x=x1,k=(y-t)*width+x1-l;x<x2;x++,k++,q+=dq,d+=dd)
                                depth[k]+=sign*d/q;
                        }
                    }
                }
                finally{MapScratch<float>.Pool.Return(depth);}
            }
            finally{pairPool.Return(vertices);}

            Vertex ProjectPoint((double Right,double Forward) axes,double z)
            {
                var p=projection.PointAt(axes,z,out double d,out double denominator);
                double q=1/Max(NearW,denominator);
                return new((float)(p.X*view.Dpi),(float)(p.Y*view.Dpi),(float)q,(float)((d-offset)/r*q),(float)denominator);
            }
        }

        // One thickness mask for the entire formation. Overlapping launchers
        // must not multiply opacity or draw their interior dash patterns.
        internal void Accumulate(byte[] mask,int stride,int top,int end)
        {
            for(int y=Max(top,y0);y<Min(end,y0+height);y++)
            {
                int src=(y-y0)*width,dst=y*stride+x0,x=0;
                if(System.Numerics.Vector.IsHardwareAccelerated)
                {
                    int n=System.Numerics.Vector<byte>.Count;
                    for(;x<=width-n;x+=n)
                        System.Numerics.Vector.Max(new System.Numerics.Vector<byte>(mask,dst+x),
                            new System.Numerics.Vector<byte>(density,src+x)).CopyTo(mask,dst+x);
                }
                for(;x<width;x++)mask[dst+x]=Max(mask[dst+x],density[src+x]);
            }
        }
    }
}
