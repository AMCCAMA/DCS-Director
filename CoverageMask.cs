using System.Runtime.CompilerServices;
namespace Director;

// Streets and shoreline coverage are usually sparse. Allocate only the
// occupied 32x32 cells, retaining all of the original subpixel bits.
internal sealed class CoverageMask<T>(int width) where T:unmanaged
{
    readonly int columns=(width+31)>>5;
    readonly T[]?[] cells=new T[((width+31)>>5)*((width+31)>>5)][];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T Read(int index)
    {
        int y=index/width,x=index-y*width;
        var cell=cells[(y>>5)*columns+(x>>5)];
        return cell==null?default:cell[(y&31)*32+(x&31)];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal ref T At(int x,int y)
    {
        ref var cell=ref cells[(y>>5)*columns+(x>>5)];
        if(cell==null)Interlocked.CompareExchange(ref cell,new T[1024],null);
        return ref cell![(y&31)*32+(x&31)];
    }
}
