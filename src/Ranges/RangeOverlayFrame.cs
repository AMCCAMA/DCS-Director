using System.Buffers;
using System.Numerics;

namespace Director;

// Ownership transfers to the render worker after packing. The payload is
// independent of the live roster, WPF resources and mutable camera state.
internal sealed record RangeOverlayFrame(int W,int H,int[] Style,int[] Cells,RangeFill[] Fills,
    RangeBucket[] Buckets,int[] Heads,RangeInk[] Lines,byte[] Depth) : OverlayFrame(W,H)
{
    internal long Bytes=>4L*(Style.Length+Cells.Length+Heads.Length)+24L*Fills.Length+
                         8L*(Buckets.Length+Lines.Length)+Depth.Length;
}
internal readonly record struct RangeFill(int Bounds,int Body,int Left,int Right,int PrevLeft,int PrevRight);
internal readonly record struct RangeBucket(uint Mask,int Start);
internal readonly record struct RangeInk(int Index,int Color);

internal static partial class RangeRenderer
{
    // As before, a pathological scene exceeds the GPU budget and falls
    // back to the exact CPU raster. Limits are independent of unit count.
    const int MaxFills=512*1024,MaxInk=1024*1024;
    static readonly ArrayPool<RangeInk> inkPool=ArrayPool<RangeInk>.Create(128*1024,6);

    static RangeOverlayFrame? PackOverlay(PaintPlan plan,CancellationToken ct)
    {
        using var timing=RenderTrace.Measure("range.pack");
        int w=plan.Width,h=plan.Height,teams=plan.Fills.Length;
        if(teams is <1 or >3 || w is <1 or >16384 || h is <1 or >16384 || (long)w*h>3_000_000)return null;
        int stride=(w+63)/64;
        var cells=new int[2*h*teams*stride];
        var fills=PackFills(plan,cells,stride,ct);
        if(fills==null)return null;
        var buckets=new RangeBucket[(2*w*h+31)/32];
        if(PackInk(plan,buckets,ct) is not {} ink)return null;
        var depth=new byte[(w*h+3)&~3];
        using(RenderTrace.Measure("range.pack.depth"))
            if(!plan.Accumulate(depth,ct))return null;
        return new(w,h,[w,h,plan.Period,plan.Shade,plan.Shadow,teams,0,stride],
            cells,fills,buckets,ink.Heads,ink.Lines,depth);
    }

    // Each 64-column cell points at its newest edge. A fully covered
    // cell forgets all earlier writes: CPU Fill assigns the interior colour
    // unconditionally, while partial edge pixels take the unsigned maximum.
    static RangeFill[]? PackFills(PaintPlan plan,int[] cells,int stride,CancellationToken ct)
    {
        using var timing=RenderTrace.Measure("range.pack.fills");
        int teams=plan.Fills.Length,total=0;
        foreach(var team in plan.Fills)
        foreach(var entry in team)
        {
            total+=entry.Body.Intervals.Length;
            if(total>MaxFills || ct.IsCancellationRequested)return null;
        }
        var fills=new RangeFill[total];
        var counts=new int[2*plan.Height*teams];
        int id=0;
        for(int t=0;t<teams;t++)
        foreach(var (body,color) in plan.Fills[t])
        {
            if(ct.IsCancellationRequested)return null;
            foreach(var span in body.Intervals)
            {
                if(span.Left>=span.Right)continue;
                int row=span.Y*teams+t;
                if(++counts[row]>512)return null;
                int l=(int)span.Left,r=(int)span.Right;
                int first=row*stride+(l>>6),last=row*stride+(Math.Min(plan.Width-1,r)>>6);
                int a=Fade(color,l==r?span.Right-span.Left:l+1-span.Left);
                fills[id]=new(l|(r<<16),color,a,Fade(color,span.Right-r),cells[first],cells[last]);
                // Positive links are 1-based edge commands. A negative
                // link is a final interior write; zero is untouched.
                id++;
                cells[first]=cells[last]=id;
                if(last>first+1)cells.AsSpan(first+1,last-first-1).Fill(-id);
            }
        }
        return fills;
    }

    // The mask ranks only pixels touched by strokes. Build one chain for
    // each occupied subpixel, never scanning neighbouring pixels' strokes.
    // Band boundaries are multiples of 16 rows, hence complete 32-bit
    // subpixel masks even when the image width is not divisible by 32.
    static (int[] Heads,RangeInk[] Lines)? PackInk(PaintPlan plan,RangeBucket[] buckets,CancellationToken ct)
    {
        using var timing=RenderTrace.Measure("range.pack.ink");
        int bands=SceneWorkers.Count(Math.Clamp(plan.Height/128,1,6),30);
        int rows=((plan.Height+bands*16-1)/(bands*16))*16;
        var parts=new (RangeInk[] Buffer,int Count)[bands];
        try
        {
            if(!SceneWorkers.ForRows(0,bands,SceneWorkers.Options(ct,bands,30),Collect))return null;
            int count=parts.Sum(p=>p.Count);
            if(count>MaxInk)return null;
            int occupied=0;
            for(int b=0;b<buckets.Length;b++)
            {
                uint mask=buckets[b].Mask;
                if(mask==0)continue;
                buckets[b]=new(mask,occupied);
                occupied+=BitOperations.PopCount(mask);
            }
            var heads=new int[occupied];
            var lines=GC.AllocateUninitializedArray<RangeInk>(count);
            // Scatter backwards to restore the original overdraw order.
            // Integer premultiplied alpha cannot be reassociated.
            foreach(var (buffer,length) in parts)
            {
                if(ct.IsCancellationRequested)return null;
                for(int i=length-1;i>=0;i--)
                {
                    var op=buffer[i];
                    var bucket=buckets[op.Index>>5];
                    uint earlier=(1u<<(op.Index&31))-1;
                    int rank=bucket.Start+BitOperations.PopCount(bucket.Mask&earlier);
                    lines[--count]=new(heads[rank],op.Color);
                    heads[rank]=count+1;
                }
            }
            return (heads,lines);
        }
        finally
        {
            foreach(var (buffer,_) in parts)if(buffer!=null)inkPool.Return(buffer);
        }

        void Collect(int band)
        {
            int count=0;
            var scratch=inkPool.Rent(4096);
            try { plan.Lines([],band*rows,Math.Min(plan.Height,(band+1)*rows),Record); }
            finally { parts[band]=(scratch,count); }

            void Record(int pixel,int color)
            {
                if(count>MaxInk)return;
                ref var bucket=ref buckets[pixel>>5];
                if(count==MaxInk || bucket.Start>=2048){count=MaxInk+1;return;}
                bucket=new(bucket.Mask|(1u<<(pixel&31)),bucket.Start+1);
                if(count==scratch.Length)
                {
                    var larger=inkPool.Rent(count*2);
                    scratch.CopyTo(larger,0);
                    inkPool.Return(scratch);
                    scratch=larger;
                }
                scratch[count++]=new(pixel,color);
            }
        }
    }
}
