// Companion to NaturalRelief.BuildRow. Produces a visual surface and four
// material weights. Height data from the installed theatre is read-only.
cbuffer Region : register(b0)
{
    float4 grid;        // side, arid, island, gulf
    float4 meters;      // step, neighbourhood, stand gain, close gain
    float4 world;       // origin and increments, theatre-relative
    float4 strength;    // grass, full effect
    float4 reserved[3];
    float4 band;        // first input / output rows, end row, output length
}
StructuredBuffer<float> dem : register(t0);
StructuredBuffer<uint> mask : register(t3);
StructuredBuffer<uint> randomField : register(t4);
RWStructuredBuffer<uint> result : register(u0);

float val(int k){return asfloat(randomField[k&65535]);}
float field(float x,float y)
{
    int k=(int)floor(x)*1471+(int)floor(y)*31277;
    float u=frac(x),v=frac(y);
    u*=u*(3-2*u);v*=v*(3-2*v);
    return lerp(lerp(val(k),val(k+1471),u),lerp(val(k+31277),val(k+32748),u),v);
}
float ease(float t){t=saturate(t);return t*t*(3-2*t);}
float dome(int k,float u,float v)
{
    float2 d=float2(u,v)-.36*float2(val(k+147),val(k+9629));
    float choice=val(k);
    return (1-dot(d,d)*(3.42+choice*1.05))*(.84+choice*.16);
}
float crown(float x,float y)
{
    float a=frac(x),b=frac(y);
    int seed=(int)floor(x)*9829+(int)floor(y)*197;
    float one=max(dome(seed,a,b),dome(seed+9829,a-1,b));
    float two=max(dome(seed+197,a,b-1),dome(seed+10026,a-1,b-1));
    return sqrt(max(0,max(one,two)));
}

[numthreads(16,16,1)]
void Natural(uint3 tid : SV_DispatchThreadID)
{
    int i=tid.x,j=tid.y+(int)band.y,n=grid.x;
    if(i>=n || j>=band.z)return;
    int k=(j-(int)band.x)*n+i;
    int outPixel=tid.y*n+i,vertex=outPixel+(int)band.w;
    float h=dem[k];
    uint tag=mask[outPixel];
    if((tag>>24)!=8)
    {
        result[outPixel]=0xffffffff;result[vertex]=asuint(h);
        return;
    }
    bool arid=grid.y!=0,island=grid.z!=0,gulf=grid.w!=0;
    float cell=meters.x,groves=meters.z,near=meters.w;
    int a=meters.y;
    float inv=.5/(a*cell);
    float dx0=dem[k-min(a,i)],dx1=dem[k+min(a,n-1-i)];
    float dy0=dem[k-min(a,j)*n],dy1=dem[k+min(a,n-1-j)*n];
    float slope=length(float2(dx1-dx0,dy1-dy0)*inv);
    float ridge=clamp((4*h-dx0-dx1-dy0-dy1)*inv,-.5,.5);
    float x=world.x+(i-n/2)*world.z,y=world.y+(j-n/2)*world.w;
    float broad=field((x+.46*y)*.00128,(y-.46*x)*.00128);
    float hummock=field(x*.0087+broad*.93,y*.0087);
    float trunk=field((x-.7*y)*.029+hummock*.47,(y+.7*x)*.029)*groves;
    float grass=strength.x*field((x+.51*y)*.092,(y-.51*x)*.092+trunk*.37);
    float grit=near*field((x-y)*.29+grass*.21,(y+x)*.29);
    float urban=((tag>>8)&255)*(1/255.0);
    float farmland=(tag&0x20000)!=0?.60:0;
    float hint=(tag&255)*(1/255.0);
    float bump=.40*hummock+.33*trunk+.20*grass+.16*grit;
    float bare=ease((slope-.32)*2.5+bump*.76+ridge*.5+saturate((h-2030)/950)*.52);
    float treeline=ease((2490-h+205*broad+93*bump)/630);
    float moisture=broad*.38+hummock*.34+trunk*.22-.4*ridge;
    float woody=arid ? hint*.89-.26+moisture*.29 : hint*.69+(island?.35:.09)+saturate((slope-.045)*4.8)*.47+moisture*.80;
    float forest=ease((woody-.12)*1.4)*treeline*(1-bare*.96)*(1-urban)*(1-.59*farmland);
    float rise=0,material=0,detail=0;
    if(forest>.015)
    {
        float cluster=groves*crown((x+.37*y)/25.7+hummock*.83,(y-.37*x)/25.7+broad*.52);
        float needles=0;
        if(near>.005)
        {
            float jitter=field((x+y)/43,(y-x)/43);
            needles=crown((x-.24*y)/8.4+trunk*.57,(y+.24*x)/8.4+jitter*.61);
        }
        float leaves=cluster*.58+near*(needles-.42)*.84+grass*.20+grit*.13;
        rise=forest*max(0,7.8+8.2*leaves+2.5*trunk+1.7*hummock)*(island?1.19:1);
        detail+=forest*(.55*leaves+.27*trunk+.15*grass+.16*grit);
    }
    if(slope>.115)
    {
        float exposure=saturate((slope-.115)*3.05)*(1-.75*forest);
        float u=x*.015-y*.009+hummock*.91;
        float z=h*.013+x*.0065+y*.00255+trunk*.27+hummock*.46;
        float outcrop=field(u,z);
        float joint=field(u*1.73+y*.023+outcrop*.65,z*1.83+x*.011);
        float fracture=field((x+.57*y)*.032+outcrop*.46,(y-.57*x)*.029+joint*.29);
        float broken=abs(outcrop+.33*joint);
        float seam=ease((.23-broken)*5);
        float stone=(.42-broken)*.54-.19*seam+joint*.21+fracture*.37+grass*.14+grit*.20;
        rise+=exposure*(2.25*stone+.8*trunk+.33*grass);
        material+=exposure*(.44*stone+.16*joint-.14*seam);
        detail+=exposure*(.7*stone+.19*joint);
    }
    float country=treeline*(1-forest)*(1-urban*(arid?.90:.40))*saturate(1.4-slope*6);
    if(arid && country>.025)
    {
        float along=x*.44+y*.898;
        float across=x*.898-y*.44;
        float warp=field(along*.00097,across*.00186);
        float baseWind=along*.00114+warp*.38;
        float drift=across*.0035+warp*.83+hummock*.067;
        float dune=field(drift,baseWind);
        float ridgelet=field(drift*1.81+baseWind*.41+dune*.54,baseWind*1.73);
        // The broad crosswind envelope splits a crest into curved
        // segments. A lee slope is much shorter than the upwind face.
        float patch=field(along*.0037+warp*.68,drift*.94+baseWind*.36);
        float swell=field(along*.0025+drift*.57,across*.0018+patch*.36);
        float crest=drift*.87+ridgelet*.21+dune*.16+hummock*.033+patch*.24+swell*.51;
        float phase=crest-floor(crest);
        float wave=phase<.763?phase/.763:(1-phase)/.237;
        wave=wave*(.27+.73*wave)+.14*dune;
        float spread=ease(.53+.54*patch+.38*swell+.33*dune+.24*ridgelet);
        float ripples=field(along*.0063+wave*.14,across*.027+warp*4.3+wave*.38);
        float sand=country*ease(.83+.41*broad+.18*hummock)*saturate(1.22-slope*10)
            *saturate((535-h)/225)*(gulf?1:.32);
        float lee=saturate((phase-.763)*6)*(1-phase)*6;
        rise+=sand*(wave*(.9+14.6*spread)+trunk*.11+ripples*.84+swell*1.8);
        detail+=sand*(wave*spread*.42+trunk*.08+grass*.09+ripples*.24);
        material+=country*(broad*.28+hummock*.155+trunk*.085+grass*.06+grit*.12)
            +sand*(warp*.11+.19*wave*spread-.27*lee*spread+.18*swell);
    }
    else if(!arid && country>.02)
    {
        // Cultivation breaks up across wetter hollows and slopes.
        // Bend boundaries with two unrelated, low-frequency fields
        // and retain a continuous meadow between groups of parcels.
        float bank=field((x-y*.3)*.00165,(y+x*.3)*.00165);
        float u=x*.872+y*.49+hummock*6+broad*106+bank*51;
        float v=y*.872-x*.49+broad*90+hummock*4-bank*97;
        int row=(int)floor(v/128);
        float offset=val(row*2677)*341;
        float wide=221+val(row*377)*107;
        float column=(u+offset)/wide;
        float parcel=val((int)floor(column)*1731+row*391);
        float side=min(abs(column-round(column))*wide,abs(v-round(v/128)*128));
        float edge=groves*saturate(1-side/max(4.5,cell*1.25));
        float crop=ease(.49+.41*broad+farmland*.78+.16*hummock-.22*bank-2.15*slope);
        float furrows=near*sin(v*.81+parcel*u*.28);
        float meadow=field((x-.42*y)*.016+bank,(y+.42*x)*.055+trunk*.21);
        float hedge=edge*saturate(.61+trunk*.52+grass*.51+.31*bank)*crop;
        float rowTrees=ease((.47*hummock+.35*trunk+.32*broad-.23*bank-.30)*2.85)*groves;
        float leaves=rowTrees*(.72+.39*grass+.24*grit);
        rise+=country*(hedge*5.9+leaves*6.2+.24*meadow);
        forest+=country*saturate(leaves*.82+hedge*.73);
        material+=country*(.68*crop*parcel+.17*hummock+.18*trunk+.17*grass+.13*grit
            +.105*furrows*crop-.71*hedge+meadow*(.19-.12*crop));
        detail+=country*(trunk*.13+grass*.19+grit*.15-.16*hedge+.12*meadow);
    }
    float e=min(min(i,n-1-i),min(j,n-1-j));
    float display=h+clamp(rise,arid?-7:-2.5,19)*strength.y*saturate(e*.25);
    uint tint=(uint)(saturate(.50+.53*(material+.19*broad+.12*trunk))*255);
    uint grain=(uint)(saturate(.48+.55*detail)*255);
    result[outPixel]=(uint)(forest*255)|((uint)(bare*255)<<8)|(tint<<16)|(grain<<24);
    result[vertex]=asuint(display);
}
