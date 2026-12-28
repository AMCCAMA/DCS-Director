using static System.Math;
using static Director.TerrainColors;
namespace Director;

// Buffers are owned by the calling bake and never retained by the shader.
// CPU fallback and GPU edge repair share the exact same row implementation.
internal static class TerrainShading
{
    internal readonly record struct Grid(int Size,View View,double Step,float[] Heights,byte[] Kinds,
        float[] Smooth,float[] Horizon,byte[]? Banks,byte[]? Zones,WaterMask? Coverage);
    internal readonly record struct Material(string Style,bool Depth,Sky Sky,Sky Rays,int[] Palette,
        MapPalette? Finish,int Interval,int NearRadius,int FarRadius,bool RoadsEnabled,RoadStroke? Roads);
    internal readonly record struct Output(int[] Pixels,int[]? Plan,bool Gpu,SurfaceFrame.Layout? Projection);

    internal static void Apply(Grid grid,Material material,Output output,Satellite sat,int[]? columns,ParallelOptions options)
    {
        var (n,v,step,heights,kinds,smooth,horizon,banks,zones,coverage)=grid;
        var (style,depth,sky,rays,palette,finish,interval,a,b,roadsEnabled,strokeLayer)=material;
        var (pixels,flatInk,gpu,projection)=output;
        double dy=step/Nav.M;
        double inv = .5/step, wideInv = inv/a, farInv = inv/b;
        bool chartLines = style is "contour" or "relief";
        bool requirePlan = !depth || flatInk != null;
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
        void ShadeRow(int j)
        {
            if (!gpu && columns != null) sat.FillRow(columns,Nav.MercY(v.Center.Lat + (n/2-j)*dy),pixels,j*n);
            int north = Max(0, j - 1) * n, south = Min(j + 1, n - 1) * n;
            int wideN = Max(0, j - a) * n, wideS = Min(n - 1, j + a) * n;
            int farN = Max(0, j - b) * n, farS = Min(n - 1, j + b) * n;
            int begin=projection?.Clip.Left[j] ?? 0, end=projection?.Clip.Right[j] ?? n;
            for (int i = begin; i < end; i++)
            {
                int k = j*n+i;
                byte kind = kinds[k];
                // Ordinary land is complete on the GPU. Keep surveyed coasts,
                // road junctions, airport markings and cut-cell coverage on
                // their original numerical path for sub-pixel alignment.
                if(gpu && kind==GroundField.Land && (coverage==null || coverage.Clear(k)))continue;
                if ((kind & 15) == 0)
                {
                    pixels[k] = Blank(i,j);
                    if (flatInk != null) flatInk[k] = pixels[k];
                    continue;
                }
                int water = -1;
                int dayWater = -1;
                if ((kind & (GroundField.Sea|GroundField.Lake|GroundField.River|GroundField.Line)) != 0)
                {
                    if (finish!=null)
                    {
                        var bank = banks?[k] ?? (byte)255;
                        if (requirePlan) dayWater = finish.WaterTint(kind,bank,step,true);
                        water=depth?finish.Reflection(finish.WaterTint(kind,bank,step,false),i-n/2,j-n/2,
                            (float)Clamp((horizon[k]-smooth[k])/(step*1.15+sky.Softness),0,1),kind,bank):dayWater;
                    }
                    else {dayWater=banks==null?Water(kind):BankColor(kind,banks[k],step);water=depth?sky.Water[kind&7]:dayWater;}
                    if (coverage == null || coverage.Solid(k))
                    {
                        pixels[k] = water;
                        if(flatInk!=null)flatInk[k]=dayWater;
                        continue;
                    }
                }
                if(gpu && style=="sat")
                {
                    if(coverage!=null)
                    {
                        if(flatInk!=null)flatInk[k]=coverage.Blend(k,kind,flatInk[k],dayWater);
                        pixels[k]=coverage.Blend(k,kind,pixels[k],water,depth?sky.Water:null);
                    }
                    continue;
                }
                float h = heights[k], z = smooth[k];
                double gx = (smooth[i<n-1?k+1:k]-smooth[i>0?k-1:k])*inv;
                double gy = (smooth[south+i]-smooth[north+i])*inv;
                double slope = Sqrt(gx*gx+gy*gy);
                double left=smooth[k-Min(i,a)], right=smooth[k+Min(n-i-1,a)];
                double top=smooth[wideN+i], bottom=smooth[wideS+i];
                double west=smooth[k-Min(i,b)], east=smooth[k+Min(n-i-1,b)];
                double high=smooth[farN+i], low=smooth[farS+i];
                double sx=.60*gx+.28*(right-left)*wideInv+.12*(east-west)*farInv;
                double sy=.60*gy+.28*(bottom-top)*wideInv+.12*(low-high)*farInv;
                // Raking light and soft skylight. The response is steeper near
                // the horizontal so shallow hollows survive on low relief maps.
                double ridge=Clamp((4*z-left-right-top-bottom)*(.30*wideInv)
                    +(4*z-west-east-high-low)*(.20*farInv),-.34,.34);
                double cast=depth ? Clamp((horizon[k]-z)/(step*1.15+rays.Softness),0,1) : 0;
                if (finish!=null)
                {
                    float contour=1;
                    if(requirePlan && h>0 && slope>.003)
                    {
                        double level=h/(double)interval, nearest=Round(level);
                        bool major=(int)nearest%5==0;
                        double stride=step*slope;
                        double stroke=Clamp((major?1.25:.84)-Abs(level-nearest)*interval/stride,0,1);
                        contour=(float)(1-stroke*(major?.127:.044)*Min(1,(slope-.003)*52)*Min(1,interval/(stride*6)));
                    }
                    float crease=(float)((4*z-smooth[i<n-1?k+1:k]-smooth[i>0?k-1:k]-smooth[north+i]-smooth[south+i])*inv*.38);
                    var (day,sun)=finish.Surface(i-n/2,j-n/2,h,zones?[k]??0,(float)slope,(float)sx,(float)sy,
                        (float)ridge,(float)cast,crease,contour,depth,flatInk!=null);
                    if((kind & GroundField.Pavement)!=0)
                    {
                        day=Airfield.Mix(day,0xadb3be,Min(.97,35/step));
                        sun=Airfield.Mix(sun,sky.Mode==MapLight.Moon?0x304460:0x9a917e,Min(.90,25/step));
                    }
                    else if(roadsEnabled && (kind&GroundField.Road)!=0 && (strokeLayer?.ShowSurface(k)??true))
                    {
                        double near=Clamp((2-step)/1.3,0,1);
                        day=Airfield.Mix(day,Airfield.Mix(0xffffff,0x646c6f,near),Min(.85,8/step)+near*.13);
                        sun=Airfield.Mix(sun,sky.Mode==MapLight.Moon?0x404859:Airfield.Mix(0xb6ad9a,0x646c6f,near),Min(.60,5/step)+near*.38);
                    }
                    if (!depth || flatInk!=null) day=coverage?.Blend(k,kind,day,dayWater,MapPalette.DayWater)??day;
                    if (flatInk!=null) flatInk[k]=day;
                    pixels[k]=depth ? coverage?.Blend(k,kind,sun,water,sky.Water)??sun : day;
                    continue;
                }
                double pitch2=sx*sx+sy*sy;
                double light=(.78*sx+.625*sy)/Sqrt(.22+pitch2);
                double detail = light*.46 + ridge*.87;
                double shade = 1 + detail/(1+.50*Abs(detail)) - .105*Min(1,pitch2);
                if (shade>1 && h>2200) shade -= (shade-1)*Clamp((h-2200)/2050,0,.76);
                int color = style == "sat" ? pixels[k] : -1;
                if (color >= 0) shade = .48 + .54 * shade;
                else
                {
                    color = palette[Clamp((int)h+1000,0,13000)];
                    // Exposed steep faces and snow lines remain legible at low sun angles.
                    double cliff = Clamp((slope - .48) * .85, 0, .58);
                    if (cliff > 0)
                    {
                        int r0 = color >> 16, g0 = color >> 8 & 255, b0 = color & 255;
                        color = ((int)(r0 + cliff * (142 - r0)) << 16) | ((int)(g0 + cliff * (135 - g0)) << 8) | (int)(b0 + cliff * (127 - b0));
                    }
                }
                if (chartLines && h>0 && slope>.003)
                {
                    double level=h/(double)interval, nearest=Round(level);
                    bool major=(int)nearest%5==0;
                    double stride=step*slope;
                    double stroke=Clamp((major ? 1.36 : .95)-Abs(level-nearest)*interval/stride,0,1);
                    double strength=style=="contour" ? (major ? .53 : .32) : (major ? .19 : .072);
                    shade *= 1-stroke*strength*Min(1,(slope-.003)*52)*Min(1,interval/(stride*6));
                }
                if (style == "grid") shade *= .76;
                double tint = style == "relief" ? shade-1 : 0;
                int r = (int)Clamp((color >> 16)*shade + 18*tint,0,255);
                int g = (int)Clamp(((color >> 8)&255)*shade + 4*tint,0,255);
                int blue = (int)Clamp((color&255)*shade - 26*tint,0,255);
                int land = (r << 16) | (g << 8) | blue;
                if (style != "sat")
                {
                    if ((kinds[k] & GroundField.Pavement) != 0) land = Airfield.Mix(land, 0x90979a, Min(.93, 25 / step));
                    else if (roadsEnabled && (kinds[k] & GroundField.Road) != 0 && (strokeLayer?.ShowSurface(k) ?? true))
                    {
                        // RN4 splines stop short of intersections. Use DCS road
                        // surface coverage for the junctions and connecting lanes.
                        double near = Clamp((2-step)/1.3,0,1);
                        int road = Airfield.Mix(0xb6ad9a,0x646c6f,near);
                        land = Airfield.Mix(land,road,Min(.60,5/step) + near*.38);
                    }
                }
                if(flatInk!=null)flatInk[k]=coverage?.Blend(k,kind,land,dayWater)??land;
                // Some satellite levels already contain very dark baked
                // slope shadows. Restore diffuse skylight before applying
                // the 3D rig. Keep the daylight plan and bright areas intact.
                if(depth && style=="sat" && pixels[k]>=0)
                {
                    double shadeLoss=Max(0,1-(r+g*2+blue)/328d);
                    double fill=shadeLoss*shadeLoss;
                    land=Min(255,(int)(r+fill*32))<<16 | Min(255,(int)(g+fill*35))<<8 |
                         Min(255,(int)(blue+fill*41));
                }
                if(depth)land=sky.Illuminate(land,sx,sy,cast);
                pixels[k]=coverage?.Blend(k,kind,land,water,depth?sky.Water:null)??land;
            }
        }
        SceneWorkers.ForRows(0,n,options,ShadeRow);
    }
}
