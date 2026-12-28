using System.Runtime.CompilerServices;
using static System.Math;
namespace Director;

// Display-only surface above the surveyed DEM. Heights, classifications,
// bridge placement, profiles and mission coordinates never use this array.
// Scales are in ground metres, locked to a theatre, not to a map sheet.
internal sealed class NaturalRelief
{
    readonly int n;
    readonly bool arid,island,gulf;
    readonly float cell,near,small,groves,amount;
    readonly double east,north,dx;
    readonly int[] material;
    internal readonly float[] Geometry;

    NaturalRelief(View view,string region,int size)
    {
        n=size;
        arid=region is "Syria" or "PersianGulf";
        gulf=region=="PersianGulf";
        island=region is "MarianaIslands" or "MarianasWWII";
        cell=(float)(view.Width/(n-1));
        double scale=Nav.XScale(island?14:arid?32:43);
        east=(view.Center.Lon-(island?145:region=="Syria"?36:arid?55:42))*scale;
        north=(view.Center.Lat-(island?14:arid?32:43))*Nav.M;
        dx=view.Width/(n-1)*scale/Nav.XScale(view.Center.Lat);
        amount=Ease((120-cell)/66);
        near=Ease((5.8f-cell)/4.4f);
        small=Ease((14-cell)/9);
        groves=Ease((39-cell)/29);
        material=new int[n*n];
        Geometry=GC.AllocateUninitializedArray<float>(n*n);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Unit(float t)=>Clamp(t,0,1);
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Ease(float t){ t=Unit(t);return t*t*(3-2*t); }

    // A small, immutable permutation texture. Bilinear reads at different
    // orientations make the strata follow aspect, not a screen-space grid.
    static readonly float[] data=Seed();
    static readonly int[] gpuValues=System.Runtime.InteropServices.MemoryMarshal.Cast<float,int>(data).ToArray();
    internal bool ComputedByGpu {get;private set;}
    static float[] Seed()
    {
        var source=new Random(831721);
        var field=new float[65536];
        for(int i=0;i<field.Length;i++)field[i]=source.NextSingle()*2-1;
        return field;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Value(int k)=>data[k&65535];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Field(float x,float y)
    {
        int i=(int)MathF.Floor(x),j=(int)MathF.Floor(y);
        int k=i*1471+j*31277;
        float u=x-i,v=y-j;
        u*=u*(3-2*u);v*=v*(3-2*v);
        float a=Value(k),b=Value(k+31277);
        a+=(Value(k+1471)-a)*u;b+=(Value(k+32748)-b)*u;
        return a+(b-a)*v;
    }
    // The nearest four jittered crowns form a continuous upper envelope.
    // A second, tilted stand provides a smaller understorey and forest edge.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Crown(float x,float y)
    {
        int i=(int)MathF.Floor(x),j=(int)MathF.Floor(y);
        float a=x-i,b=y-j;
        int seed=i*9829+j*197;
        float Dome(int k,float u,float v)
        {
            float dx=u-.36f*Value(k+147);
            float dy=v-.36f*Value(k+9629);
            float choice=Value(k);
            float h=1-(dx*dx+dy*dy)*(3.42f+choice*1.05f);
            return h*(.84f+choice*.16f);
        }
        float one=Max(Dome(seed,a,b),Dome(seed+9829,a-1,b));
        float two=Max(Dome(seed+197,a,b-1),Dome(seed+10026,a-1,b-1));
        return MathF.Sqrt(Max(0,Max(one,two)));
    }

    // Soften coarse polygon edges in the vegetation hint alone. Never
    // smooth the measured coastline or let a crown spread onto a runway.
    void ForestHint(byte[] zones,ParallelOptions jobs)
    {
        int r=Clamp((int)Round(67/cell),2,90), width=2*r+1;
        using var memory=new MapBuffer<int>(n);
        var tmp=memory.Data;
        // Packed counters for forest and settlement hints. Each channel
        // fits 15 bits through both box passes, including border replication.
        static int Hint(byte z)=>((z>>3)&1)|((z&1)<<16);
        SceneWorkers.ForRows(0,n,jobs,y=>
        {
            int i=y*n,end=i+n-1,total=Hint(zones[i])*r;
            for(int j=0;j<=r;j++)total+=Hint(zones[i+j]);
            for(int k=i;k<=end;k++)
            {
                tmp[k]=total;
                total+=Hint(zones[Min(end,k+r+1)])-Hint(zones[Max(i,k-r)]);
            }
        });
        float factor=255f/(width*width);
        SceneWorkers.ForRows(0,(n+127)/128,jobs,x=>
        {
            int first=x*128,count=Min(n-first,128);
            Span<int> sums=stackalloc int[128];
            for(int i=0;i<count;i++)sums[i]=tmp[first+i]*r;
            for(int y=0;y<=r;y++)
                for(int i=0;i<count;i++)sums[i]+=tmp[y*n+first+i];
            for(int y=0;y<n;y++)
            {
                int k=y*n+first, next=Min(n-1,y+r+1)*n+first,last=Max(0,y-r)*n+first;
                for(int i=0;i<count;i++)
                {
                    int t=sums[i];
                    material[k+i]=(int)((t&65535)*factor)|((int)((t>>16)*factor)<<8);
                    sums[i]+=tmp[next+i]-tmp[last+i];
                }
            }
        });
    }

    internal static NaturalRelief Create(View view,string theatre,int n,float[] heights,byte[] types,byte[]? zones,
        CancellationToken ct,bool moving,SceneProfile profile)
    {
        var output=new NaturalRelief(view,theatre,n);
        var jobs=SceneWorkers.Options(ct,n,moving?38:80);
        if(zones!=null)output.ForestHint(zones,jobs);
        if(profile.Gpu)
        {
            var meta=output.material;
            SceneWorkers.ForRows(0,n,jobs,y=>
            {
                for(int k=y*n,end=k+n;k<end;k++)
                    meta[k]|=(zones?[k]??0)<<16 | types[k]<<24;
            });
            int radius=Clamp((int)Round(32/output.cell),1,64);
            float[] parameters=[n,output.arid?1:0,output.island?1:0,output.gulf?1:0,
                output.cell,radius,output.groves,output.near,
                (float)output.east,(float)output.north,(float)output.dx,-output.cell,
                output.small,output.amount,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0, 0,0,0,0];
            if(GpuTerrain.TryShade(profile,new(n,meta,null,heights,null,null,null,gpuValues,parameters,radius,meta,output.Geometry),ct))
            {
                output.ComputedByGpu=true;
                return output;
            }
            if(ct.IsCancellationRequested)return output;
            // A lost device may leave a prefix of the input overwritten.
            Array.Clear(meta);
            if(zones!=null)output.ForestHint(zones,jobs);
        }
        SceneWorkers.ForRows(0,n,jobs,y=>output.BuildRow(y,heights,types,zones));
        return output;
    }
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void BuildRow(int j,float[] heights,byte[] types,byte[]? zones)
    {
        int a=Clamp((int)Round(32/cell),1,64);
        int high=Max(0,j-a)*n,low=Min(n-1,j+a)*n;
        float y=(float)(north+(n/2-j)*cell);
        float inv=.5f/(a*cell);
        for(int i=0;i<n;i++)
        {
            int k=j*n+i;
            float h=heights[k];
            Geometry[k]=h;
            if(types[k]!=GroundField.Land){material[k]=-1;continue;}
            float dx0=heights[k-Min(a,i)],dx1=heights[k+Min(a,n-1-i)];
            float dy0=heights[high+i],dy1=heights[low+i];
            float gx=(dx1-dx0)*inv,gy=(dy1-dy0)*inv;
            float slope=MathF.Sqrt(gx*gx+gy*gy);
            float ridge=Clamp((4*h-dx0-dx1-dy0-dy1)*inv,-.5f,.5f);
            float x=(float)(east+(i-n/2)*dx);
            float broad=Field((x+.46f*y)*.00128f,(y-.46f*x)*.00128f);
            float hummock=Field(x*.0087f+broad*.93f,y*.0087f);
            float trunk=Field((x-.7f*y)*.029f+hummock*.47f,(y+.7f*x)*.029f)*groves;
            float grass=small*Field((x+.51f*y)*.092f,(y-.51f*x)*.092f+trunk*.37f);
            float grit=near*Field((x-y)*.29f+grass*.21f,(y+x)*.29f);
            int zone=zones?[k]??0;
            float urban=(material[k]>>8)*(1/255f);
            float farmland=(zone&2)!=0?.60f:0;
            float hint=(material[k]&255)*(1/255f);
            float bump=.40f*hummock+.33f*trunk+.20f*grass+.16f*grit;
            float bare=Ease((slope-.32f)*2.5f+bump*.76f+ridge*.5f+Unit((h-2030)/950)*.52f);
            float treeline=Ease((2490-h+205*broad+93*bump)/630);
            float moisture=broad*.38f+hummock*.34f+trunk*.22f-.4f*ridge;
            float woody=arid ? hint*.89f-.26f+moisture*.29f : hint*.69f+(island?.35f:.09f)
                +Unit((slope-.045f)*4.8f)*.47f+moisture*.80f;
            float forest=Ease((woody-.12f)*1.4f)*treeline*(1-bare*.96f)*(1-urban)*(1-.59f*farmland);
            float crown=0,rise=0,materialShade=0,detail=0;
            if(forest>.015f)
            {
                // Resolve individual crowns only when they span pixels.
                float cluster=groves*Crown((x+.37f*y)/25.7f+hummock*.83f,(y-.37f*x)/25.7f+broad*.52f);
                float needles=0;
                if(near>.005f)
                {
                    float jitter=Field((x+y)/43,(y-x)/43);
                    needles=Crown((x-.24f*y)/8.4f+trunk*.57f,(y+.24f*x)/8.4f+jitter*.61f);
                }
                crown=cluster*.58f+near*(needles-.42f)*.84f+grass*.20f+grit*.13f;
                rise=forest*Max(0,7.8f+8.2f*crown+2.5f*trunk+1.7f*hummock)*(island?1.19f:1);
                detail+=forest*(.55f*crown+.27f*trunk+.15f*grass+.16f*grit);
            }
            if(slope>.115f)
            {
                // Interrupted bedding follows real contours and steep faces.
                float exposure=Unit((slope-.115f)*3.05f)*(1-.75f*forest);
                float u=x*.015f-y*.009f+hummock*.91f;
                float z=h*.013f+x*.0065f+y*.00255f+trunk*.27f+hummock*.46f;
                float outcrop=Field(u,z);
                float joint=Field(u*1.73f+y*.023f+outcrop*.65f,z*1.83f+x*.011f);
                float fracture=Field((x+.57f*y)*.032f+outcrop*.46f,(y-.57f*x)*.029f+joint*.29f);
                float broken=Abs(outcrop+.33f*joint);
                float seam=Ease((.23f-broken)*5);
                float stone=(.42f-broken)*.54f-.19f*seam+joint*.21f+fracture*.37f+grass*.14f+grit*.20f;
                rise+=exposure*(2.25f*stone+.8f*trunk+.33f*grass);
                materialShade+=exposure*(.44f*stone+.16f*joint-.14f*seam);
                detail+=exposure*(.7f*stone+.19f*joint);
            }
            float country=treeline*(1-forest)*(1-urban*(arid?.90f:.40f))*Unit(1.4f-slope*6);
            if(arid && country>.025f)
            {
                // Leeward and windward faces have different slopes. Fade
                // ripples on rock, around towns and below their sampling size.
                float along=x*.44f+y*.898f;
                float across=x*.898f-y*.44f;
                float warp=Field(along*.00097f,across*.00186f);
                float baseWind=along*.00114f+warp*.38f;
                float drift=across*.0035f+warp*.83f+hummock*.067f;
                float dune=Field(drift,baseWind);
                float ridgelet=Field(drift*1.81f+baseWind*.41f+dune*.54f,baseWind*1.73f);
                // The broad crosswind envelope splits a crest into curved
                // segments. A lee slope is much shorter than the upwind face.
                float patch=Field(along*.0037f+warp*.68f,drift*.94f+baseWind*.36f);
                float swell=Field(along*.0025f+drift*.57f,across*.0018f+patch*.36f);
                float crest=drift*.87f+ridgelet*.21f+dune*.16f+hummock*.033f+patch*.24f+swell*.51f;
                float phase=crest-MathF.Floor(crest);
                float wave=phase<.763f?phase/.763f:(1-phase)/.237f;
                wave=wave*(.27f+.73f*wave)+.14f*dune;
                float spread=Ease(.53f+.54f*patch+.38f*swell+.33f*dune+.24f*ridgelet);
                float ripples=Field(along*.0063f+wave*.14f,across*.027f+warp*4.3f+wave*.38f);
                float sand=country*Ease(.83f+.41f*broad+.18f*hummock)*Unit(1.22f-slope*10)
                    *Unit((535-h)/225)*(gulf?1:.32f);
                float lee=Unit((phase-.763f)*6)*(1-phase)*6;
                rise+=sand*(wave*(.9f+14.6f*spread)+trunk*.11f+ripples*.84f+swell*1.8f);
                detail+=sand*(wave*spread*.42f+trunk*.08f+grass*.09f+ripples*.24f);
                materialShade+=country*(broad*.28f+hummock*.155f+trunk*.085f+grass*.06f+grit*.12f)
                    +sand*(warp*.11f+.19f*wave*spread-.27f*lee*spread+.18f*swell);
            }
            else if(!arid && country>.02f)
            {
                // Cultivation breaks up across wetter hollows and slopes.
                // Bend boundaries with two unrelated, low-frequency fields
                // and retain a continuous meadow between groups of parcels.
                float bank=Field((x-y*.3f)*.00165f,(y+x*.3f)*.00165f);
                float u=x*.872f+y*.49f+hummock*6+broad*106+bank*51;
                float v=y*.872f-x*.49f+broad*90+hummock*4-bank*97;
                int row=(int)MathF.Floor(v/128);
                float offset=Value(row*2677)*341;
                float wide=221+Value(row*377)*107;
                float column=(u+offset)/wide;
                float parcel=Value((int)MathF.Floor(column)*1731+row*391);
                float side=Min(Abs(column-MathF.Round(column))*wide,Abs(v-MathF.Round(v/128)*128));
                float edge=groves*Unit(1-side/Max(4.5f,cell*1.25f));
                float crop=Ease(.49f+.41f*broad+farmland*.78f+.16f*hummock-.22f*bank-2.15f*slope);
                float furrows=near*MathF.Sin(v*.81f+parcel*u*.28f);
                float meadow=Field((x-.42f*y)*.016f+bank,(y+.42f*x)*.055f+trunk*.21f);
                float hedge=edge*Unit(.61f+trunk*.52f+grass*.51f+.31f*bank)*crop;
                float rowTrees=Ease((.47f*hummock+.35f*trunk+.32f*broad-.23f*bank-.30f)*2.85f)*groves;
                float leaves=rowTrees*(.72f+.39f*grass+.24f*grit);
                rise+=country*(hedge*5.9f+leaves*6.2f+.24f*meadow);
                forest+=country*Unit(leaves*.82f+hedge*.73f);
                materialShade+=country*(.68f*crop*parcel+.17f*hummock+.18f*trunk+.17f*grass+.13f*grit
                    +.105f*furrows*crop-.71f*hedge+meadow*(.19f-.12f*crop));
                detail+=country*(trunk*.13f+grass*.19f+grit*.15f-.16f*hedge+.12f*meadow);
            }
            float e=Min(Min(i,n-1-i),Min(j,n-1-j));
            Geometry[k]=h+Clamp(rise,arid?-7f:-2.5f,19)*amount*Unit(e*.25f);
            int shade=(int)(Unit(.50f+.53f*(materialShade+.19f*broad+.12f*trunk))*255);
            int grain=(int)(Unit(.48f+.55f*detail)*255);
            material[k]=(int)(forest*255)|((int)(bare*255)<<8)|(shade<<16)|(grain<<24);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float SoftLimit(float v)
    {
        if(v<=216)return Max(0,v);
        return 216+39*(v-216)/(v-177);
    }
    // Small forms receive their own directional shadow and sky occlusion.
    // Use the original sky for the entire sheet, including the moon's bearing.
    internal void Light(int[] pixels,float[] heights,float[] smooth,float[] cast,Sky sky,
        SurfaceFrame.Coverage? clip,WaterMask? water,CancellationToken token,bool moving)
    {
        sky.Horizon(Geometry,cast,n,cell,token);
        SceneWorkers.ForRows(0,n,SceneWorkers.Options(token,n,moving?38:95),y=>
            LightRow(pixels,heights,smooth,cast,sky,water,y,clip?.Left[y]??0,clip?.Right[y]??n));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void LightRow(int[] image,float[] raw,float[] smooth,float[] cast,Sky sky,WaterMask? water,int y,int start,int end)
    {
        float inv=.5f/cell;
        int north=y>0?n:0,south=y<n-1?n:0;
        var mode=sky.Mode;
        bool night=mode==MapLight.Moon,sun=mode==MapLight.Day;
        float warm=mode==MapLight.Dawn?.9f:1;
        float penumbra=1/(.98f+cell*1.12f);
        for(int x=start;x<end;x++)
        {
            int k=y*n+x,bits=material[k];
            if(bits==-1 || water!=null && !water.Clear(k))continue;
            float tree=(bits&255)/255f,rock=(bits>>8&255)/255f;
            float tint=(bits>>16&255)/127.5f-1,grain=(bits>>>24)/127.5f-.96f;
            float h=raw[k],z=Geometry[k];
            int ir=x==n-1?k:k+1,il=x==0?k:k-1,it=k-north,ib=k+south;
            float gx=(smooth[ir]-smooth[il])*inv,gy=(smooth[ib]-smooth[it])*inv;
            float dx=((Geometry[ir]-raw[ir])-(Geometry[il]-raw[il]))*inv;
            float dy=((Geometry[ib]-raw[ib])-(Geometry[it]-raw[it]))*inv;
            float edge=(4*(z-h)-(Geometry[ir]-raw[ir])-(Geometry[il]-raw[il])-
                (Geometry[it]-raw[it])-(Geometry[ib]-raw[ib]))*inv;
            float slope=MathF.Sqrt(gx*gx+gy*gy);
            float rough=Unit(slope*2.35f);
            float scatter=Unit(((cast[k]-z)*penumbra));
            float incline=.70710678f*(sky.X*gx+sky.Y*gy);
            float response=Unit((sky.Lift+incline)*sky.Gain/MathF.Sqrt(1+slope*slope));
            float micro=.70710678f*(dx*sky.X+dy*sky.Y);
            float light=Clamp(micro/(1+Abs(micro)),-.65f,.65f);
            float cavity=Clamp(edge*.42f,-.44f,.38f);
            float snow=arid?0:Ease((h-3030+215*tint+135*grain-310*rock)/445);
            float direct=Unit(response+light*.64f+cavity*.52f)*(1-scatter*.93f);
            float occlusion=(1-.21f*scatter)*(1+Min(0,cavity)*.61f);
            int p=image[k];
            float r=p>>16&255,g=p>>8&255,b=p&255;
            float baseLum=.24f*r+.62f*g+.14f*b;
            float value=grain*(.19f+.21f*rough)+tint*(arid?.17f:.31f);
            float enhancement=1+value+(arid?.63f:.37f)*light+.37f*cavity;
            float ar=0,ag=0,ab=0,weight;
            if(arid)
            {
                float desert=1-rock;
                ar=154+26*desert+24*tint;
                ag=114+31*desert+27*tint;
                ab=87+14*desert+24*tint;
                weight=.30f+.16f*desert;
            }
            else
            {
                float alpine=Ease((h-1290)/1270);
                ar=91+48*alpine+67*tint;ag=132+17*tint;ab=44+24*alpine+13*tint;
                weight=.49f+.07f*alpine;
            }
            float cliffs=Unit(rock*1.19f+rough*.10f);
            ar+=((arid?143:127)+tint*19-ar)*cliffs;
            ag+=((arid?104:126)+tint*23-ag)*cliffs;
            ab+=((arid?76:124)+tint*25-ab)*cliffs;
            if(tree>.001f)
            {
                float needles=tree*(1-.52f*rock);
                ar+=(40+19*tint+grain*19+(arid?24:0)-ar)*needles;
                ag+=(78+22*tint+grain*18+(island?8:0)-ag)*needles;
                ab+=(34+15*tint+grain*13-ab)*needles;
            }
            if(snow>0)
            {
                ar+=(223-ar)*snow;ag+=(230-ag)*snow;ab+=(240-ab)*snow;
            }
            weight=Unit(weight+tree*.33f+cliffs*.21f+snow*.32f);
            float keyLight=direct*(sun?.80f:1.48f);
            float skyLight=(sun?.42f:.38f)*occlusion;
            float rim=Unit(direct*1.83f-.41f);
            if(night)
            {
                float lum=(.23f*ar+.6f*ag+.17f*ab)*(.17f*occlusion+.63f*direct);
                ar=4+lum*.68f+rim*8;ag=10+lum*.93f+rim*14;ab=22+lum*1.33f+rim*22;
                enhancement=1+(enhancement-1)*.75f;
            }
            else if(sun)
            {
                ar=ar*(skyLight+keyLight)+5+rim*11;
                ag=ag*(skyLight+.99f*keyLight)+10+rim*10;
                ab=ab*(skyLight+.94f*keyLight)+19+rim*9;
            }
            else
            {
                ar=ar*(skyLight+keyLight*1.33f)+7+rim*40;
                ag=ag*(skyLight+keyLight*.91f*warm)+16+rim*9;
                ab=ab*(skyLight+keyLight*(warm==1?.41f:.54f))+27+(1-direct)*Unit(h/2500)*21;
            }
            float preserve=1-weight*(sun?.91f:.81f);
            float shadow=1-(.14f+.13f*tree)*scatter;
            float mul=Clamp(enhancement,.47f,1.68f)*shadow;
            float tone=(.72f+.28f*Unit(baseLum/68))*amount;
            float mix=1-tone;
            // Retain cool shadows and mid-tones on pale rocks and broad
            // canopies. Bright summits keep a separate snow response.
            float lightness=sun ? (arid?.96f:.91f)-tree*.19f-rock*.045f+snow*.085f
                : 1+.065f*Unit(rough+tree);
            float m0=mix+tone*mul*preserve*lightness;
            float m1=tone*mul*(1-preserve)*lightness;
            image[k]=(int)SoftLimit(r*m0+ar*m1)<<16|(int)SoftLimit(g*m0+ag*m1)<<8|(int)SoftLimit(b*m0+ab*m1);
        }
    }
}
