// One 32x32 geographic block per instance. The CPU and device use the
// same diagonal choice. The depth buffer resolves overlapping ridge lines.
cbuffer Camera : register(b0)
{
    float4 origin;   // centre delta, x and y step
    float4 angles;   // sin/cos yaw, sin/cos pitch
    float4 lens;     // altitude, exaggeration, inverse distance, chart width
    float4 view;     // grid count, horizontal and vertical clip scale
    float4 sky;
    float4 sun;
    float4 direction;
}
StructuredBuffer<float> altitude : register(t0);
StructuredBuffer<uint> blocks : register(t1);
StructuredBuffer<uint> material : register(t2);
static const uint TileSide=32, Pitch=TileSide+3;
struct Fragment
{
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD0;
};
struct GridFragment
{
    float4 position : SV_POSITION;
    float2 uv : TEXCOORD0;
    nointerpolation uint3 block : TEXCOORD1;
};
GridFragment TerrainVertex(uint id:SV_VertexID,uint instance:SV_InstanceID)
{
    uint n=(uint)view.x;
    uint b=blocks[instance];
    uint cell=id/6;
    uint x=min(n-2,(b&65535)+(cell%TileSide)),y=min(n-2,(b>>16)+(cell/TileSide));
    // 32 cells, 33 vertices and one bilinear guard sample on each side.
    uint3 block=uint3(b&65535,b>>16,instance*Pitch*Pitch+Pitch+1);
    uint k=block.z+(y-block.y)*Pitch+x-block.x;
    bool diagonal=abs(altitude[k]-altitude[k+Pitch+1])<abs(altitude[k+Pitch]-altitude[k+1]);
    uint v=id%6;
    // The last block of a 4095 grid contains two fewer columns and rows.
    // Duplicate edge triangles are discarded by the depth test.
    uint i=(v==1 || v==3 || v==5)?1:0, j=(v==2 || v==3 || v==4)?1:0;
    if(diagonal)i=1-i;
    uint2 uv=uint2(x+i,y+j);
    float2 p=origin.xy+(float2(uv)-(n/2))*origin.zw;
    float h=(altitude[k+j*Pitch+i]-lens.x)*lens.y;
    float forward=dot(p,angles.xy);
    float d=forward*angles.w-h*angles.z;
    float w=max(.02,1+d*lens.z);
    float depth=.5+.49*d/(lens.w+abs(d));
    GridFragment pixel;
    pixel.block=block;
    pixel.position=float4((p.x*angles.y-p.y*angles.x)*view.y,
        (forward*angles.z+h*angles.w)*view.z,depth*w,w);
    pixel.uv=uv;
    return pixel;
}
uint blend(uint a,uint b,uint f)
{
    uint g=256-f;
    return ((((a&0xff00ff)*g+(b&0xff00ff)*f)>>8)&0xff00ff)|
        ((((a&0xff00)*g+(b&0xff00)*f)>>8)&0xff00);
}
uint TerrainPixel(GridFragment p):SV_TARGET
{
    uint n=(uint)view.x;
    float2 uv=clamp(p.uv,0,n-1);
    uint2 q=clamp((uint2)uv,max(p.block.xy,1u)-1u,min(p.block.xy+TileSide,n-2));
    uint k=p.block.z+(q.y-p.block.y)*Pitch+q.x-p.block.x;
    uint2 w=(uint2)(saturate(uv-q)*256);
    uint top=blend(material[k],material[k+1],w.x);
    uint bottom=blend(material[k+Pitch],material[k+Pitch+1],w.x);
    return 0xff000000|blend(top,bottom,w.y);
}

struct CityVertex
{
    float3 position;
    uint colour;
};
struct Solid
{
    float4 position : SV_POSITION;
    nointerpolation uint colour : COLOR0;
};
StructuredBuffer<CityVertex> city : register(t3);
StructuredBuffer<uint> elements : register(t4);

// Match the same projected vertices, light and linear depth as the terrain.
// Identical vertex IDs are shared by moving and stationary representations.
Solid BuildingVertex(uint id:SV_VertexID)
{
    uint a=id/3*3;
    CityVertex one=city[elements[a]],two=city[elements[a+1]],three=city[elements[a+2]];
    float3 normal=cross(two.position-one.position,three.position-one.position);
    normal.z/=lens.y;
    float d=max(0,dot(normal,direction.xyz)*rsqrt(max(1e-12,dot(normal,normal))));
    uint tint=one.colour;
    uint3 colour=(uint3)clamp(float3(tint>>16,(tint>>8)&255,tint&255)*(sky.xyz+sun.xyz*d)/255,0,255);
    float3 at=(id-a)==0?one.position:((id-a)==1?two.position:three.position);
    float2 p=origin.xy+at.xy*float2(view.w,1);
    float h=(at.z-lens.x)*lens.y;
    float forward=dot(p,angles.xy),z=forward*angles.w-h*angles.z;
    float w=max(.02,1+z*lens.z);
    float depth=.5+.49*z/(lens.w+abs(z));
    Solid pixel;
    pixel.position=float4((p.x*angles.y-p.y*angles.x)*view.y,
        (forward*angles.z+h*angles.w)*view.z,depth*w,w);
    pixel.colour=0xff000000|(colour.r<<16)|(colour.g<<8)|colour.b;
    return pixel;
}
uint BuildingPixel(Solid p,bool front:SV_IsFrontFace):SV_TARGET
{
    if(front)discard;
    return p.colour;
}

#ifdef MOTION_MAP
// Navigation draws the same triangulated relief mesh and material used by
// Viewport3D. Unlike a still, its target is a shared BGRA presentation surface.
struct ReliefPoint { float3 position; float2 uv; };
cbuffer ReliefMaterial : register(b1) { float4 brushViewport; }
StructuredBuffer<ReliefPoint> relief : register(t5);
Texture2D reliefColour : register(t6);
SamplerState linearClamp : register(s0);

Fragment MotionVertex(uint id:SV_VertexID)
{
    ReliefPoint vertex=relief[id];
    float2 p=origin.xy+vertex.position.xy*float2(view.w,1);
    float h=(vertex.position.z-lens.x)*lens.y;
    float forward=dot(p,angles.xy),z=forward*angles.w-h*angles.z;
    float w=max(.02,1+z*lens.z);
    float depth=.5+.49*z/(lens.w+abs(z));
    Fragment pixel;
    pixel.position=float4((p.x*angles.y-p.y*angles.x)*view.y,
        (forward*angles.z+h*angles.w)*view.z,depth*w,w);
    pixel.uv=(vertex.uv-brushViewport.xy)*brushViewport.zw;
    return pixel;
}
float4 MotionPixel(Fragment p):SV_TARGET
{
    return float4(reliefColour.Sample(linearClamp,p.uv).rgb,1);
}
float4 MotionFacade(Solid p,bool front:SV_IsFrontFace):SV_TARGET
{
    if(front)discard;
    return float4((p.colour>>16)&255,(p.colour>>8)&255,p.colour&255,255)/255.0;
}
#endif
