using System.Buffers;
using System.Windows.Media.Imaging;
using System.Runtime.CompilerServices;
using static System.Math;
namespace Director;

internal static partial class RangeRenderer
{
    static Shell PlanCircle(RangeView view,RangeKey key)
    {
        var center=view.Project(key.At,0);
        double radius=view.Camera.Scale*key.Radius;
        using var body=new RangePath(view,true);
        using var edge=new RangePath(view);
        using var empty=new RangePath(view);
        body.Disc(center,radius);
        double w=view.Width,h=view.Height;
        double dx=Max(Abs(center.X),Abs(center.X-w)),dy=Max(Abs(center.Y),Abs(center.Y-h));
        if(radius>Sqrt(dx*dx+dy*dy)+3)return new(body,empty,empty,empty,empty,0);
        // Keep chord error below a tenth of a device pixel.
        int n=Max(16,(int)Ceiling(PI*Sqrt(5*radius*view.Dpi)));
        Point previous=new(center.X+radius,center.Y);
        for(int i=1;i<=n;i++)
        {
            var (s,c)=SinCos(2*PI*i/n);
            Point next=new(center.X+radius*c,center.Y+radius*s);
            edge.Segment(previous,next);
            previous=next;
        }
        return new(body,edge,empty,empty,empty,0);
    }

    // Projected paths are combined on workers at the chosen display scale.
    // Turn the projected triangles into the union of their scanline intervals
    // so the front and back of one sphere still receive just one coat of paint.
    internal sealed class RangePath : IDisposable
    {
        readonly double dpi;
        readonly int width,height;
        int[]? rows;
        internal readonly record struct Interval(int Y,float Left,float Right);
        Interval[] spans=[];
        internal ReadOnlySpan<Interval> Intervals=>spans;
        struct Run { public double Left,Right; public int Next; }
        Run[] runs=[];
        int used;
        int first=int.MaxValue,last;
        readonly record struct Stroke(Point A,Point B);
        // Temporary line storage grows in the shared pool. Only the exact
        // length survives in an immutable frame used by multiple render jobs.
        Stroke[] strokes=[];
        int strokeCount;
        bool rented;
        double minY=double.PositiveInfinity,maxY=double.NegativeInfinity;
        internal RangePath(RangeView view,bool fill=false)
        {
            dpi=view.Dpi;
            width=(int)Ceiling(view.Width*dpi);
            height=(int)Ceiling(view.Height*dpi)*2;
            if(fill)
            {
                rows=MapScratch<int>.Pool.Rent(height);
                Array.Clear(rows,0,height);
            }
        }
        public bool IsEmpty()=>first>last;
        public void Dispose()
        {
            if(rented)
            {
                var buffer=strokes;
                strokes=buffer.AsSpan(0,strokeCount).ToArray();
                MapScratch<Stroke>.Pool.Return(buffer);
                rented=false;
            }
            if(rows==null)return;
            // Only keep the final, sorted runs. The much larger per-row work
            // lists are temporary and reusable even when zoom changes every frame.
            int count=0;
            for(int y=first;y<=last;y++)
                for(int k=rows[y];k!=0;k=runs[k].Next)count++;
            if(count>0)
            {
                spans=new Interval[count];
                int i=0;
                for(int y=first;y<=last;y++)
                    for(int k=rows[y];k!=0;k=runs[k].Next)
                        spans[i++]=new(y,(float)runs[k].Left,(float)runs[k].Right);
            }
            MapScratch<int>.Pool.Return(rows);
            rows=null;
            if(runs.Length>0)MapScratch<Run>.Pool.Return(runs);
            runs=[];
        }
        internal void Segment(Point from,Point to)
        {
            if((from-to).LengthSquared<1e-8)return;
            Point a=new(from.X*dpi,from.Y*dpi),b=new(to.X*dpi,to.Y*dpi);
            double margin=2*dpi+1;
            if(Max(a.X,b.X)<-margin || Min(a.X,b.X)>width+margin ||
                Max(a.Y,b.Y)<-margin || Min(a.Y,b.Y)>height*.5+margin)return;
            minY=Min(minY,Min(a.Y,b.Y));maxY=Max(maxY,Max(a.Y,b.Y));
            if(strokeCount==strokes.Length)
            {
                var next=MapScratch<Stroke>.Pool.Rent(Max(16,strokeCount*2));
                strokes.CopyTo(next,0);
                if(rented)MapScratch<Stroke>.Pool.Return(strokes);
                strokes=next;
                rented=true;
            }
            strokes[strokeCount++]=new(a,b);
        }
        internal void Face(Point a,Point b,Point c)
        {
            if(a==b || b==c || c==a)return;
            Triangle(new(a.X*dpi,a.Y*dpi),new(b.X*dpi,b.Y*dpi),new(c.X*dpi,c.Y*dpi));
        }
        internal void Disc(Point center,double radius)
        {
            double cx=center.X*dpi,cy=center.Y*dpi,r=radius*dpi;
            int y0=Max(0,(int)Floor((cy-r)*2));
            int y1=Min(height,(int)Ceiling((cy+r)*2));
            for(int y=y0;y<y1;y++)
            {
                double dy=(y+.5)*.5-cy;
                double dx=Sqrt(Max(0,r*r-dy*dy));
                Add(y,cx-dx,cx+dx);
            }
        }
        void Triangle(Point p,Point q,Point r)
        {
            if(p.Y>q.Y)(p,q)=(q,p);
            if(q.Y>r.Y)(q,r)=(r,q);
            if(p.Y>q.Y)(p,q)=(q,p);
            int y0=Clamp((int)Ceiling(p.Y*2-.5),0,height);
            int y2=Clamp((int)Ceiling(r.Y*2-.5),0,height);
            if(y0>=y2)return;
            int y1=Clamp((int)Ceiling(q.Y*2-.5),y0,y2);
            double longStep=(r.X-p.X)/(r.Y-p.Y)*.5;
            double x=p.X+(y0+.5-p.Y*2)*longStep;
            if(y0<y1)
            {
                double step=(q.X-p.X)/(q.Y-p.Y)*.5;
                double other=p.X+(y0+.5-p.Y*2)*step;
                for(int y=y0;y<y1;y++,x+=longStep,other+=step)Add(y,x,other);
            }
            if(y1<y2)
            {
                double step=(r.X-q.X)/(r.Y-q.Y)*.5;
                double other=q.X+(y1+.5-q.Y*2)*step;
                for(int y=y1;y<y2;y++,x+=longStep,other+=step)Add(y,x,other);
            }
        }
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void Add(int y,double l,double r)
        {
            if(l>r)(l,r)=(r,l);
            l=Max(0,l);r=Min(width,r);
            if(l>=r)return;
            ref int link=ref rows![y];
            while(link!=0)
            {
                ref var run=ref runs[link];
                if(run.Left>r+.00001)break;
                if(run.Right<l-.00001){link=ref run.Next;continue;}
                run.Left=Min(l,run.Left);run.Right=Max(r,run.Right);
                while(run.Next!=0 && runs[run.Next].Left<=run.Right+.00001)
                {
                    run.Right=Max(run.Right,runs[run.Next].Right);
                    run.Next=runs[run.Next].Next;
                }
                return;
            }
            // Re-find the predecessor after growing the work array.
            if(used+1>=runs.Length)
            {
                var larger=MapScratch<Run>.Pool.Rent(Max(256,runs.Length*2));
                if(runs.Length>0)
                {
                    runs.CopyTo(larger,0);
                    MapScratch<Run>.Pool.Return(runs);
                }
                runs=larger;
                Add(y,l,r);return;
            }
            first=Min(first,y);last=Max(last,y);
            runs[++used]=new Run{Left=l,Right=r,Next=link};
            link=used;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void Fill(int[] pixels,int top,int end,int color,int[]? union=null)
        {
            top*=2; end*=2;
            if(first>=end || last<top || spans.Length==0)return;
            int lo=0,hi=spans.Length;
            while(lo<hi)
            {
                int mid=(lo+hi)/2;
                if(spans[mid].Y<top)lo=mid+1;
                else hi=mid;
            }
            for(int i=lo;i<spans.Length && spans[i].Y<end;i++)
            {
                ref readonly var span=ref spans[i];
                int y=span.Y,row=y*width;
                if(span.Left>=span.Right)continue;
                int l=(int)span.Left,r=(int)span.Right;
                if(l==r)
                {
                    Dot(l,span.Right-span.Left);
                    continue;
                }
                Dot(l,l+1-span.Left);
                if(r<width)Dot(r,span.Right-r);
                if(union!=null)Array.Fill(union,color,row+l+1,r-l-1);
                else BlendSpan(pixels,row+l+1,row+r,color);
                void Dot(int x,double f)
                {
                    int v=Fade(color,f);
                    if(union!=null)
                    {
                        if((uint)v>(uint)union[row+x])union[row+x]=v;
                    }
                    else pixels[row+x]=Over(pixels[row+x],v);
                }
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        internal void StrokeLines(int[] pixels,int w,int top,int end,int color,double thickness,bool dashed,
            Action<int,int>? record=null)
        {
            double half=thickness*dpi*.5;
            if(maxY+half+1<top || minY-half-1>end)return;
            foreach(var line in strokes)
            {
                Point p=line.A,q=line.B;
                if(Max(p.Y,q.Y)+half+1<top || Min(p.Y,q.Y)-half-1>end)continue;
                double dx=q.X-p.X,dy=q.Y-p.Y;
                double length=Sqrt(dx*dx+dy*dy);
                if(length<1e-5)continue;
                double u=dx/length,v=dy/length;
                bool horizontal=Abs(u)>=Abs(v);
                int y0=Max(top*2,(int)Floor(2*(Min(p.Y,q.Y)-half-1)));
                int y1=Min(end*2,(int)Ceiling(2*(Max(p.Y,q.Y)+half+1)));
                int left=Max(0,(int)Floor(Min(p.X,q.X)-half-1));
                int right=Min(w,(int)Ceiling(Max(p.X,q.X)+half+1));
                if(left>=right)continue;
                for(int y=y0;y<y1;y++)
                {
                    double cy=(y+.5)*.5-p.Y;
                    int start=left,stop=right;
                    if(Abs(v)>.00001)
                    {
                        double xMid=p.X+cy*u/v,extent=(half+.6)/Abs(v);
                        start=Max(start,(int)Floor(Max(0,xMid-extent)));
                        stop=Min(stop,(int)Ceiling(Min(w,xMid+extent)));
                    }
                    for(int x=start;x<stop;x++)
                    {
                        double cx=x+.5-p.X;
                        double t=cx*u+cy*v;
                        if(t<0 || t>length)continue;
                        // Stable phase through short adjacent contour segments.
                        if(dashed && (horizontal?x:y*.5)%(14*dpi)>8*dpi)continue;
                        double coverage=half+.5-Abs(cx*v-cy*u);
                        if(coverage<=0)continue;
                        int index=y*w+x;
                        int ink=coverage>=1?color:Fade(color,coverage);
                        if(record==null)pixels[index]=Over(pixels[index],ink);
                        else record(index,ink);
                    }
                }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Weight(int c,uint factor)
    {
        const uint rb=0x00ff00ff;
        return (int)((((uint)c&rb)*factor>>8&rb) | ((((uint)c>>8)&rb)*factor&0xff00ff00));
    }
    static int Fade(int c,double coverage)=>Weight(c,(uint)(coverage*256+.5));
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static int Over(int dest,int src)=>src+Weight(dest,256-((uint)src>>24)-((uint)src>>31));
    // Premultiplied BGRA. Blend adjacent interior pixels in parallel,
    // using the same integer rounding as the antialiased edges.
    static void BlendSpan(int[] pixels,int start,int end,int color)
    {
        int i=start;
        if(System.Numerics.Vector.IsHardwareAccelerated && end-start>=System.Numerics.Vector<uint>.Count)
        {
            var src=new System.Numerics.Vector<uint>((uint)color);
            var mask=new System.Numerics.Vector<uint>(0x00ff00ff);
            var alpha=new System.Numerics.Vector<uint>(256-((uint)color>>24)-((uint)color>>31));
            var dst=System.Runtime.InteropServices.MemoryMarshal.Cast<int,uint>(pixels.AsSpan());
            int lanes=System.Numerics.Vector<uint>.Count;
            for(;i<=end-lanes;i+=lanes)
            {
                var d=new System.Numerics.Vector<uint>(dst.Slice(i,lanes));
                var rb=(((d&mask)*alpha)>>8)&mask;
                var ga=(((d>>8)&mask)*alpha)&~mask;
                (src+(rb|ga)).CopyTo(dst.Slice(i,lanes));
            }
        }
        for(;i<end;i++)pixels[i]=Over(pixels[i],color);
    }

    static int InkPixel(Color c,double opacity)
    {
        int a=(int)Round(255*Clamp(opacity,0,1));
        return (a<<24)|((c.R*a+127)/255<<16)|((c.G*a+127)/255<<8)|(c.B*a+127)/255;
    }

    static readonly ArrayPool<int> pixelPool=ArrayPool<int>.Create(4*1024*1024,2);
    internal static BitmapSource? RasterRanges(RangeRequest request,Dictionary<RangeKey,RangeShape> shapes,
        CancellationToken token,out int cut,out int shaded,RangeBlendSample? sample=null)
    {
        using var timing=RenderTrace.Measure("range.raster");
        var plan=new PaintPlan(request,shapes);
        var view=plan.View;
        var layers=plan.Layers;
        int width=plan.Width,height=plan.Height;
        cut=plan.Cut;
        shaded=plan.Shaded;
        var pool=pixelPool;
        int size=checked(width*height*2);
        int[] pixels=pool.Rent(size);
        // A dense formation shares one translucent fill per side. Repeated
        // overlapping spans must not build up to an opaque sheet.
        bool merge=view.MergedShadows;
        var fills=plan.Fills;
        int[]? union=fills.Length>1 || !view.Depth && merge && request.Paint!=null?pool.Rent(size):null;
        byte[]? depth=view.Depth && shaded>0?MapScratch<byte>.Pool.Rent(size/2):null;
        int[] output=pool.Rent(size/2);
        try
        {
            int shade=plan.Shade,tint=plan.Tint,shadow=plan.Shadow,period=plan.Period;
            const int band=PaintPlan.Band;
            int jobs=(height+band-1)/band;
            if(depth!=null)
            {
                if(!plan.Accumulate(depth,token))return null;
                if(sample!=null)Array.Copy(depth,sample.Depth,size/2);
            }
            if(sample!=null)sample.Settings=(period,shade,shadow,band);
            SceneWorkers.ForRows(0,jobs,SceneWorkers.Options(token,jobs,45),job=>
            {
                int top=job*band,end=Min(top+band,height);
                int lo=top*width*2,hi=end*width*2;
                Array.Clear(pixels,lo,hi-lo);
                foreach(var team in fills)
                {
                    var target=union??pixels;
                    if(union!=null)Array.Clear(union,lo,hi-lo);
                    foreach(var x in team)x.Body.Fill(pixels,top,end,x.color,union:target);
                    if(union!=null)for(int k=lo;k<hi;k++)pixels[k]=Over(pixels[k],union[k]);
                }
                if(depth!=null)
                {
                    if(sample!=null)Array.Copy(pixels,lo,sample.Body,lo,hi-lo);
                    BlendShadow(pixels,depth,width,height,top,end,period,shade,shadow);
                }
                if(merge && !view.Depth && request.Paint!=null)
                {
                    Array.Clear(union!,lo,hi-lo);
                    foreach(var x in layers)x.mesh.Shadow.Fill(pixels,top,end,tint,union:union);
                    // Dash just the outside of the union. Edge tests stay
                    // within the band's own rows so workers never race.
                    for(int y=top*2;y<end*2;y++)
                    for(int x=0,k=y*width;x<width;x++,k++)
                    {
                        int c=union![k];
                        if(c==0)continue;
                        bool edge=(x>0 && union[k-1]==0 || x+1<width && union[k+1]==0) && y/2%period<period*.55 ||
                            (k>=lo+width && union[k-width]==0 || k+width<hi && union[k+width]==0) && x%period<period*.55;
                        pixels[k]=Over(pixels[k],edge?shade:c);
                    }
                }
                plan.Lines(pixels,top,end);
                for(int y=top;y<end;y++)for(int x=0;x<width;x++)
                {
                    int k=y*width*2+x;
                    int a=pixels[k],b=pixels[k+width];
                    output[y*width+x]=(a&b)+((int)((uint)(a^b)>>1)&0x7f7f7f7f);
                }
            });
            if(token.IsCancellationRequested)return null;
            var image=BitmapSource.Create(width,height,96*view.Dpi,96*view.Dpi,PixelFormats.Pbgra32,null,output,width*4);
            image.Freeze();
            return image;
        }
        finally
        {
            pool.Return(pixels);pool.Return(output);
            if(union!=null)pool.Return(union);
            if(depth!=null)MapScratch<byte>.Pool.Return(depth);
        }
    }

    static void BlendShadow(int[] pixels,byte[] depth,int width,int height,int top,int end,int period,int shade,int shadow)
    {
        for(int y=top;y<end;y++)
        for(int x=0,k=y*width;x<width;x++,k++)
        {
            uint thickness=depth[k];
            if(thickness==0)continue;
            bool outline=thickness>12 && (((x>0 && depth[k-1]<9 || x+1<width && depth[k+1]<9) && y%period<period/2) ||
                 ((y>0 && depth[k-width]<9 || y+1<height && depth[k+width]<9) && x%period<period/2));
            int color=outline?shade:Weight(shadow,thickness);
            int dest=k+y*width;
            // Replace the range tint in proportion to the hidden thickness.
            pixels[dest]=Over(Weight(pixels[dest],256-thickness),color);
            pixels[dest+width]=Over(Weight(pixels[dest+width],256-thickness),color);
        }
    }
}
