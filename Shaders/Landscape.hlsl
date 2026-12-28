// DirectCompute 5.0. All buffers are scalar to work on FL 11_0 hardware.
// Rows outside a dispatch band form a read-only halo, not a seam. Height
// data remains on the CPU for precise map picking and section inspection.
cbuffer Lighting : register(b0)
{
    float4 grid;      // side, style, 3D, separate daylight plan
    float4 meters;    // cell width, normal radii, contour interval
    float4 world;     // world centre and ground increments
    float4 light;     // diagonal shadow direction, tangent, cosine
    float4 environment; // softness, lighting rig, dry, zones
    float4 ambient;
    float4 key;
    float4 band;      // uploaded row 0, output first/end rows, count
}
StructuredBuffer<float> heightField : register(t0);
StructuredBuffer<float> filtered : register(t1);
StructuredBuffer<float> horizon : register(t2);
StructuredBuffer<uint> extras : register(t3);
StructuredBuffer<uint> tables : register(t4);
RWStructuredBuffer<uint> image : register(u0);

uint packRGB(float3 c)
{
    uint3 u=(uint3)clamp(c,0,255);
    return (u.r<<16)|(u.g<<8)|u.b;
}
float3 rgb(uint c) { return float3(c>>16,(c>>8)&255,c&255); }
float3 tint(float3 a, uint color, float t)
{
    return floor(lerp(a,rgb(color),floor(saturate(t)*256)/256));
}
float sampleRandom(int2 ij)
{
    return asfloat(tables[(ij.x*1811+ij.y*36353)&65535]);
}
float field(float2 at)
{
    int2 p=(int2)floor(at);
    float2 f=frac(at);f=f*f*(3-2*f);
    float a=lerp(sampleRandom(p),sampleRandom(p+int2(1,0)),f.x);
    float b=lerp(sampleRandom(p+int2(0,1)),sampleRandom(p+int2(1,1)),f.x);
    return lerp(a,b,f.y);
}
float pulse(int p) { return asfloat(tables[65536+(p&2047)]); }
float2 foldWave(float2 at,float2 axis,float warp)
{
    int2 p=(int2)floor(at);
    float2 f=frac(at);
    float phase=dot(f,axis)*2900+warp*2048;
    float4 seed=float4(sampleRandom(p),sampleRandom(p+int2(1,0)),sampleRandom(p+int2(0,1)),sampleRandom(p+int2(1,1)));
    int4 s=(int4)(phase-float4(0,axis.x,axis.y,axis.x+axis.y)*2900+seed*1024);
    f=f*f*(3-2*f);
    float4 w=float4(1-f.x,f.x,1-f.x,f.x)*float4(1-f.y,1-f.y,f.y,f.y);
    return float2(dot(w,float4(pulse(s.x+512),pulse(s.y+512),pulse(s.z+512),pulse(s.w+512))),
                  dot(w,float4(pulse(s.x),pulse(s.y),pulse(s.z),pulse(s.w))));
}
float3 erosion(float2 at,float2 slope,float phase)
{
    float2 axis=slope.yx*rsqrt(.0004+dot(slope,slope));
    float2 a=foldWave(at/465,axis,phase*.11);
    float2 b=foldWave(at/183,axis+float2(axis.y,-axis.x)*a.y*.41,a.y*.10+phase*.07);
    float2 c=foldWave(at/71,axis,b.y*.13+a.y*.085);
    float amount=saturate((26-meters.x)/14);
    float crest=a.x*.57+b.x*.34+c.x*.23*amount;
    float incline=-(a.y*.73+b.y*.48+c.y*.29*amount)*.70710678;
    return float3(crest,incline*(axis.x*light.x-axis.y*light.y),incline*(axis.x-axis.y));
}
float3 compressColour(float3 color)
{
    float3 start=float3(217,222,224);
    float3 above=max(0,color-start),limit=255-start;
    return min(start,color)+limit*above/(above+limit);
}

// Same palette and material coordinates as Terrain.MapPalette. No doubles,
// atomics, wave intrinsics or vendor-specific extensions are required.
void relief(float2 at,float h,uint zone,float slope,float2 gradient,float ridge,float shadeMask,
            float crease,float contour,out uint main,out uint daylight)
{
    const bool dry=environment.z>.5;
    const float step=meters.x;
    float small=saturate((8-step)/5),grainAmount=saturate((37-step)/26);
    float broadAmount=saturate((180-step)/120), zoneAmount=saturate((95-step)/45);
    float broad=field(at/1417);
    float pool=broadAmount*field((at+float2(at.y,-at.x)*.37)/217);
    float grain=grainAmount*field(at/28);
    float fine=small*field(float2(at.x-at.y,at.x+at.y)/8);
    float fleck=pool*.41+grain*.74+fine*.54;
    float scrub=saturate(.43+broad*.58+pool*.49+grain*.16);
    float wooded=(zone&8)!=0?zoneAmount:0;
    float built=(zone&1)!=0?zoneAmount*(.43+saturate(.15+scrub*.83)*.55):0;
    float plain=saturate(1-slope*8);
    float farmland=saturate((100-step)/70)*plain*(1-wooded)*(1-built*.35)*(dry?.10:1);
    float patch=0;
    if(farmland>.01)
    {
        float2 q=at*.922+float2(at.y,-at.x)*.386;
        float row=sampleRandom((int2)floor(q/float2(358,195)));
        float detail=sampleRandom((int2)floor((q+float2(q.y,-q.x)*.295)/float2(120,81)));
        patch=farmland*(row*.76+detail*.38)*((zone&2)!=0?1:.66);
    }
    int level=clamp((int)(h+87*broad+89*fleck)+1000,0,13000);
    float talus=saturate((slope-.46)*1.72+fleck*.24+saturate((h-2160)/1400)*.5);
    float trees=wooded*(.78+scrub*.22)*(1-talus*.84);
    float norm=dot(gradient,gradient);
    float fold=clamp(ridge*1.8+crease,-.7,.7);
    float rough=saturate(slope*2.21);
    float cliff=rough*broadAmount;
    float3 ridges=0;
    if(cliff>.095) ridges=erosion(at,gradient,pool+grain*.23+fine*.12)*cliff;
    float bank=ridges.x, facet=ridges.y;
    daylight=0;
    if(grid.z==0 || grid.w!=0)
    {
        float keyLight=dot(gradient,float2(.735,.678))*rsqrt(.135+norm);
        float3 p=rgb(tables[67584+level]);
        p=tint(p,dry?0x9db67e:0x69ad74,trees*.53);
        p=tint(p,0xd0d2c2,built*.49);
        p=tint(p,0xd4bf9d,talus*.34*saturate((3700-h)/710));
        float wash=keyLight*.76+fold*.9-saturate(-keyLight-.18)*.12+bank*.115+ridges.z*.31;
        float hill=wash/(1+.79*abs(wash));
        float speck=broad*5+patch*21+fleck*(4+2*trees+5*talus);
        daylight=packRGB((p+hill*float3(149,112,62)+speck*float3(1.24,.74,.42))*contour);
    }
    if(grid.z==0) { main=daylight;return; }
    if(ambient.w!=0){trees*=.08;built*=.34;patch*=.10;}
    float vertical=saturate((h-1640)/1180);
    float snow=saturate((h-3290-220*rough+pool*140+grain*82)/570);
    float normal=(light.z+dot(light.xy,gradient)*.70710678)*rsqrt(1+norm)*light.w;
    float crust=saturate((slope-.52)*2.7+vertical*.8+fleck*.21+fold*.4-bank*.32);
    float meadow=saturate(1.24-crust*1.8-snow*2);
    float forest=dry ? trees*.68 : saturate(trees*.8+(1-trees*.85)*saturate(.58+pool*.66+broad*.34-bank*.44)*saturate(rough*1.42))*meadow;
    float3 c=rgb(tables[80585+level]);
    if(!dry && h<2860)c=tint(c,0x4b621c,.72*meadow*saturate(.38+rough*.77));
    c=tint(c,dry?0x565d39:0x183e1f,forest*.73);
    c=tint(c,0x99715a,built*.22);
    c=tint(c,dry?0x9c7351:0x7e7974,crust*.94);
    c=tint(c,0xe3e4e3,snow);
    float fineEdge=grain*.14+fine*.17;
    float mineral=0;
    if(rough>.08 && broadAmount>0)
    {
        float displace=field((at+float2(at.y,-at.x)*.41)*.004);
        float2 uv=(at+float2(at.y,-at.x)*.32)*float2(.0115,.0092)+float2(displace*.63,pool*.64);
        float face=field(uv);
        float seam=field(uv*float2(2.37,1.76)+face*float2(.48,-.44));
        float crag=(.43-abs(face+.29*seam))*.83;
        float bed=field(float2(uv.x*3.08-uv.y*.8,uv.y*1.2+displace*.74));
        mineral=(crag*.65+bed*.26+seam*.27+fineEdge)*rough*broadAmount;
    }
    float detail=pool*.15+grain*.09+fine*.07;
    float grit=0, roughLight=0;
    if(grainAmount>.02 && rough>.09)
    {
        float2 uv=(at*.82+float2(at.y,-at.x)*.57)/25+float2(grain*.27,pool*.33);
        float t=field(uv);
        float s=field(uv+float2(.41,-.36));
        float canopy=saturate(forest*.9+trees*.73);
        float structure=saturate(.11+canopy+crust*.61);
        float tone=(t-.35*grain+.21*fine)*structure*rough*grainAmount;
        grit=tone*(13+canopy*11+crust*7);
        roughLight=(s*light.y-t*light.x)*structure*rough*grainAmount*.093;
    }
    float side=saturate(1-shadeMask*.965);
    float bump=fold*.84+mineral*.25+facet*.36+bank*.135+roughLight;
    float direct=saturate(normal+bump*.76)*side;
    float scatter=saturate(.59+fold*.68-.205*shadeMask+mineral*.13+bank*.18+facet*.27);
    float spec=saturate((normal+bump-.31)*1.7)*side;
    float textureValue=patch*51+detail*27+mineral*15+fineEdge*forest*30+bank*17+facet*9+grit;
    float3 albedo=c+textureValue*float3(1.06,.95,.63);
    float3 col;
    if(environment.y==3)
    {
        float lum=dot(albedo,float3(.27,.56,.17));
        float night=.086+scatter*.115+direct*.67;
        float rim=spec*(.55+.45*crust);
        col=float3(4,11,21+scatter*6)+lum*night*float3(.62,.9,1.25)+rim*float3(14,21,30);
    }
    else if(environment.y==1)
    {
        float diff=.315+.37*scatter;
        float sunlight=direct*(dry?.69:.89);
        col=albedo*(diff+sunlight*float3(1,.98,.94))+float3(8,14,22)+spec*float3(13,12,10);
    }
    else
    {
        bool dusk=environment.y==0;
        float falloff=saturate((1-direct)*1.06);
        float diffuse=.22+scatter*.394;
        float sunlit=direct*(dry?1.37:1.75+.19*rough);
        float edge=spec*(.76+.24*crust)*(dry?.68:1);
        col=albedo*(diffuse+sunlit*float3(1.26,dusk?.76:.66,dusk?.265:.48))+
            falloff*float3(dusk?4:17,20,(dusk?29:45)+saturate(h/3400)*25)+edge*float3(82,dusk?15:13,dusk?1:14);
    }
    main=packRGB(compressColour(col));
}

float4 neighbours(int i,int j,int n,int k,int radius)
{
    return float4(filtered[k-min(i,radius)], filtered[k+min(n-i-1,radius)],
        filtered[k-min(j,radius)*n], filtered[k+min(n-j-1,radius)*n]);
}

[numthreads(16,16,1)]
void Landscape(uint3 tid : SV_DispatchThreadID)
{
    int i=tid.x,j=tid.y+(int)band.y,n=grid.x;
    if(i>=n || j>=band.z)return;
    int local=tid.y*n+i;
    int k=(j-(int)band.x)*n+i;
    float h=heightField[k],z=filtered[k];
    float4 fine=neighbours(i,j,n,k,1);
    float4 near=neighbours(i,j,n,k,(int)meters.y);
    float4 far=neighbours(i,j,n,k,(int)meters.z);
    float inv=.5/meters.x;
    float2 g=(fine.yw-fine.xz)*inv;
    float slope=length(g);
    float2 normal=.60*g+.28*(near.yw-near.xz)*(inv/meters.y)+.12*(far.yw-far.xz)*(inv/meters.z);
    float ridge=clamp((4*z-dot(near,1))*.30*inv/meters.y+(4*z-dot(far,1))*.20*inv/meters.z,-.34,.34);
    float shadow=grid.z==0?0:saturate((horizon[k]-z)/(meters.x*1.15+environment.x));
    float width=meters.x*slope;
    float level=h/meters.w, nearest=round(level);
    bool major=(int)nearest%5==0;
    float contour=0;
    if(h>0 && slope>.003)
    {
        float stroke=grid.y==0 ? (major?1.25:.84) : (major?1.36:.95);
        contour=saturate(stroke-abs(level-nearest)*meters.w/width)*min(1,(slope-.003)*52)*min(1,meters.w/(width*6));
    }
    uint colour,plan;
    if(grid.y==0)
    {
        float2 at=world.xy+(float2(i,j)-(n/2))*world.zw;
        float crease=(4*z-dot(fine,1))*inv*.38;
        uint zone=environment.w==0?0:((extras[local>>2]>>((local&3)*8))&255);
        relief(at,h,zone,slope,normal,ridge,shadow,crease,1-contour*(major?.127:.044),colour,plan);
    }
    else
    {
        float norm=dot(normal,normal);
        float detail=dot(float2(.78,.625),normal)*rsqrt(.22+norm)*.46+ridge*.87;
        float shade=1+detail/(1+.50*abs(detail))-.105*min(1,norm);
        if(shade>1 && h>2200)shade-=(shade-1)*clamp((h-2200)/2050,0,.76);
        int input=grid.y==3?(int)extras[local]:-1;
        float3 col;
        if(input>=0){col=rgb(input);shade=.48+.54*shade;}
        else
        {
            col=rgb(tables[67584+clamp((int)h+1000,0,13000)]);
            col=floor(lerp(col,float3(142,135,127),clamp((slope-.48)*.85,0,.58)));
        }
        if(grid.y==1)shade*=1-contour*(major?.53:.32);
        if(grid.y==2)shade*=.76;
        col=clamp(floor(col*shade),0,255);
        plan=packRGB(col);colour=plan;
        if(grid.z!=0)
        {
            float d=saturate((light.z+.707*dot(light.xy,normal))*light.w*rsqrt(1+norm))*(1-shadow*.87);
            if(grid.y==3 && input>=0)
            {
                float loss=saturate(1-dot(col,float3(1,2,1))/328);
                col=min(255,floor(col+loss*loss*float3(32,35,41)));
            }
            float3 exposed=col*(ambient.xyz+key.xyz*d*.92)/(environment.y==1?258:220);
            float peak=max(exposed.x,max(exposed.y,exposed.z));
            if(peak>202)exposed*=(202+53*(peak-202)/(peak-149))/peak;
            colour=packRGB(exposed);
        }
    }
    image[local]=colour;
    if(grid.w!=0) image[local+(int)band.w]=plan;
}
