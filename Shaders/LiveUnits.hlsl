// All units and trails have already been projected into the WPF DIP frame.
cbuffer UnitView : register(b0)
{
    float2 toClip;
    float pixelSize;
    float unused;
};
struct Quad
{
    float4 geometry;
    float4 ink;
    float4 style;
};
StructuredBuffer<Quad> quads : register(t0);
Texture2DArray<float4> icons : register(t1);
SamplerState linearClamp : register(s0);

struct Fragment
{
    float4 position : SV_POSITION;
    float2 local : TEXCOORD0;
    nointerpolation float4 style : TEXCOORD1;
    nointerpolation float4 ink : TEXCOORD2;
    nointerpolation float2 axis : TEXCOORD3;
};

Fragment UnitVertex(uint id : SV_VertexID)
{
    static const float2 corners[6]={float2(-1,-1),float2(1,-1),float2(1,1),
                                   float2(-1,-1),float2(1,1),float2(-1,1)};
    float2 corner=corners[id%6];
    Quad q=quads[id/6];
    Fragment o;
    o.ink=q.ink;
    o.style=q.style;
    float2 pos;
    if(q.style.w<0)
    {
        float2 delta=q.geometry.zw-q.geometry.xy;
        float span=max(.0001,length(delta));
        float2 along=delta/span;
        float r=q.style.y*.5+pixelSize;
        o.local=corner*float2(span*.5+r,r);
        o.axis=float2(span*.5,0);
        pos=(q.geometry.xy+q.geometry.zw)*.5+along*o.local.x+float2(-along.y,along.x)*o.local.y;
    }
    else
    {
        o.local=corner*(q.style.x*.72+pixelSize);
        o.axis=q.geometry.zw;
        pos=q.geometry.xy+o.local;
    }
    o.position=float4(pos*toClip+float2(-1,1),0,1);
    return o;
}

float Coverage(float distanceToEdge)
{
    return saturate(.5-distanceToEdge/pixelSize);
}
float4 Over(float4 front,float4 back)
{
    return front+back*(1-front.a);
}
float EdgeDistance(float2 p,float2 a,float2 b)
{
    float2 d=b-a;
    return length(p-a-d*saturate(dot(p-a,d)/dot(d,d)));
}

float4 UnitPixel(Fragment i) : SV_TARGET
{
    if(i.style.w<0)
    {
        float d=length(float2(max(0,abs(i.local.x)-i.axis.x),i.local.y));
        float4 stroke=i.ink*Coverage(d-i.style.x*.5);
        if(i.style.w< -1.5)return stroke;
        float alpha=(173.0/255.0)*Coverage(d-i.style.y*.5);
        return i.style.z*Over(stroke,alpha.xxxx);
    }
    float width=i.style.x;
    float2 rotated=float2(dot(i.local,i.axis.yx),dot(i.local,float2(-i.axis.x,i.axis.y)));
    float2 coord=(i.style.z==1 ? rotated : i.local)/width+.5;
    float4 symbol=icons.SampleLevel(linearClamp,float3(coord,i.style.w),0);
    if(i.style.y>0)
    {
        float circle=length(i.local)-width*.465;
        float4 fill=float4(float3(7,25,54)/255.0,1)*(80.0/255.0)*Coverage(circle);
        float edge=Coverage(abs(circle)-.8);
        symbol=Over(symbol,Over(edge.xxxx,fill));
    }
    if(i.style.z==2)
    {
        // Same 33-unit side-elevation pointer as SymbolPainter, with a
        // white 1.15-unit rounded outline independent of the bitmap.
        float2 p=float2(abs(rotated.x),rotated.y)*33/width;
        float2 corner=float2(4.5,-12);
        float d=min(EdgeDistance(p,float2(0,-18),corner),EdgeDistance(p,float2(0,-13.6),corner));
        if(p.y>=-18+p.x*(6/4.5) && p.y<=-13.6+p.x*(1.6/4.5))d=-d;
        float edge=Coverage((abs(d)-.575)*width/33);
        float4 arrow=Over(edge.xxxx,i.ink*Coverage(d*width/33));
        symbol=Over(arrow,symbol);
    }
    return symbol;
}
