// Both paths do the same integer operations as the CPU. Thickness is
// merged across all launchers before upload, without changing sight tests.
cbuffer Style : register(b0)
{
    uint width, height, period, shade;
    uint shadow, teams, verify, cellStride;
}
StructuredBuffer<uint> Thickness : register(t1);

uint density(uint k)
{
    return (Thickness[k >> 2] >> (8 * (k & 3))) & 255;
}

uint weight(uint colour, uint factor)
{
    const uint mask=0x00ff00ff;
    return ((((colour&mask)*factor)>>8)&mask) | ((((colour>>8)&mask)*factor)&~mask);
}

uint over(uint dest,uint ink)
{
    return ink+weight(dest,256-(ink>>24)-(ink>>31));
}

uint shadowInk(uint x,uint y,uint k,uint amount)
{
    bool outline=false;
    if(amount>12)
    {
        // Clamp to self at image edges. The centre already exceeds 12.
        outline=(y%period<period/2 && (density(k-(x>0?1:0))<9 || density(k+(x+1<width?1:0))<9)) ||
                (x%period<period/2 && (density(k-(y>0?width:0))<9 || density(k+(y+1<height?width:0))<9));
    }
    return outline?shade:weight(shadow,amount);
}

#ifdef OVERLAY
struct SpanFill
{
    uint bounds, body, left, right;
    int prevLeft, prevRight;
};
StructuredBuffer<int> Cells : register(t0);
StructuredBuffer<SpanFill> Fills : register(t2);
StructuredBuffer<uint2> Buckets : register(t3);
StructuredBuffer<uint2> Lines : register(t4);
StructuredBuffer<uint> Heads : register(t5);

float4 RangeVertex(uint id:SV_VertexID) : SV_Position
{
    return float4(id==1?3:-1,id==2?3:-1,0,1);
}

// Walk only spans whose edges touch this cell, newest first. Older
// writes are irrelevant once we encounter an interior assignment.
uint teamFill(uint x,int link)
{
    uint side=0;
    [loop] while(link>0)
    {
        SpanFill s=Fills[link-1];
        uint l=s.bounds & 65535, r=s.bounds >> 16;
        if(x>l && x<r)return max(side,s.body);
        if(x==l)side=max(side,s.left);
        else if(x==r)side=max(side,s.right);
        link=(x>>6)==(l>>6)?s.prevLeft:s.prevRight;
    }
    if(link<0)side=max(side,Fills[-link-1].body);
    return side;
}

uint subpixel(uint x,uint row,uint amount,uint ink)
{
    uint cell=row*teams*cellStride+(x>>6);
    uint colour=teamFill(x,Cells[cell]);
    if(teams>1)colour=over(colour,teamFill(x,Cells[cell+cellStride]));
    if(teams>2)colour=over(colour,teamFill(x,Cells[cell+2*cellStride]));
    if(amount>0)colour=over(weight(colour,256-amount),ink);
    uint pixel=row*width+x;
    uint2 bucket=Buckets[pixel>>5];
    uint flag=1u<<(pixel&31);
    if((bucket.x&flag)==0)return colour;
    uint rank=bucket.y+countbits(bucket.x&(flag-1));
    uint j=Heads[rank];
    [loop] while(j)
    {
        uint2 op=Lines[j-1];
        colour=over(colour,op.y);
        j=op.x;
    }
    return colour;
}

float4 RangePixel(float4 p:SV_Position) : SV_Target
{
    uint x=(uint)p.x,y=(uint)p.y,k=y*width+x;
    uint amount=density(k), ink=shadowInk(x,y,k,amount);
    uint a=subpixel(x,y*2,amount,ink), b=subpixel(x,y*2+1,amount,ink);
    uint c=(a&b)+(((a^b)>>1)&0x7f7f7f7f);
    return float4((c>>16)&255,(c>>8)&255,c&255,c>>24)/255.0;
}
#else
// QA only. Read back a counter, never a full image.
StructuredBuffer<uint> Body : register(t0);
StructuredBuffer<uint> Reference : register(t2);
RWStructuredBuffer<uint> Blended : register(u0);
RWStructuredBuffer<uint> Mismatches : register(u1);

void composite(uint dest, uint amount, uint ink)
{
    uint result=over(weight(Body[dest],256-amount),ink);
    Blended[dest]=result;
    if(verify && result!=Reference[dest])InterlockedAdd(Mismatches[0],1);
}

[numthreads(16,16,1)]
void RangeBlend(uint3 id:SV_DispatchThreadID)
{
    uint x=id.x,y=id.y;
    if(x>=width || y>=height)return;
    if(verify && x==0 && y==0)InterlockedAnd(Mismatches[0],0x7fffffff);
    uint k=y*width+x,amount=density(k),ink=shadowInk(x,y,k,amount);
    uint dest=k+y*width;
    composite(dest,amount,ink);
    composite(dest+width,amount,ink);
}

Texture2D<float4> Rendered : register(t3);
[numthreads(16,16,1)]
void CheckRangeImage(uint3 id:SV_DispatchThreadID)
{
    if(id.x>=width || id.y>=height)return;
    if(id.x==0 && id.y==0)InterlockedAnd(Mismatches[0],0x7fffffff);
    uint4 rgba=uint4(round(Rendered.Load(int3(id.xy,0))*255.0));
    uint pixel=(rgba.a<<24)|(rgba.r<<16)|(rgba.g<<8)|rgba.b;
    if(pixel!=Reference[id.y*width+id.x])InterlockedAdd(Mismatches[0],1);
}
#endif
