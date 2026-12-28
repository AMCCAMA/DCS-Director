using Microsoft.Win32.SafeHandles;
using System.Collections;
namespace Director;

// Warm only the indexed file pages. The OS can reclaim clean pages under
// pressure from DCS. Readers share file handles, never a mutable seek cursor.
internal sealed class SceneRecords
{
    internal readonly record struct Record(string File,long Start,int Length);
    readonly object gate=new();
    int generation;
    Dictionary<string,SharedFile>? files;
    internal int Opens;
    internal bool Ready=>Volatile.Read(ref files)!=null;
    internal long WarmBytes {get;private set;}
    internal sealed class SharedFile(string path)
    {
        internal readonly SafeFileHandle Handle=File.OpenHandle(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        internal int Users=1;
        internal void Release(){if(Interlocked.Decrement(ref Users)==0)Handle.Dispose();}
    }
    internal void Release()
    {
        lock(gate)
        {
            generation++;
            if(files!=null)foreach(var f in files.Values)f.Release();
            files=null;WarmBytes=0;
        }
    }
    SharedFile OpenFile(string path)
    {
        Interlocked.Increment(ref Opens);
        return new(path);
    }
    internal Reader Open(string path)
    {
        lock(gate)
        {
            if(files!=null && files.TryGetValue(path,out var shared))
            {
                Interlocked.Increment(ref shared.Users);
                return new(shared);
            }
        }
        return new(OpenFile(path));
    }
    internal sealed class Reader(SharedFile source):IDisposable
    {
        SharedFile? lease=source;
        internal SafeFileHandle File=>(lease??throw new ObjectDisposedException(nameof(Reader))).Handle;
        internal long Position;
        public void Dispose()=>Interlocked.Exchange(ref lease,null)?.Release();
        internal void ReadExactly(Span<byte> destination)
        {
            while(!destination.IsEmpty)
            {
                int n=RandomAccess.Read(File,destination,Position);
                if(n==0)throw new EndOfStreamException();
                Position+=n;destination=destination[n..];
            }
        }
    }
    internal bool Load(IEnumerable<Record> records,CancellationToken ct,IProgress<int>? progress=null)
    {
        int version;
        lock(gate)
        {
            if(ct.IsCancellationRequested)return false;
            if(files!=null)return true;
            version=++generation;
        }
        const int page=4096;
        var plan=new Dictionary<string,BitArray>();
        var opened=new Dictionary<string,SharedFile>();
        bool published=false;
        try
        {
            long pages=0;
            foreach(var r in records)
            {
                if(ct.IsCancellationRequested)return false;
                if(!plan.TryGetValue(r.File,out var bits))
                {
                    var f=OpenFile(r.File);
                    opened.Add(r.File,f);
                    long size=RandomAccess.GetLength(f.Handle);
                    plan.Add(r.File,bits=new BitArray(checked((int)((size+page-1)/page))));
                }
                int first=checked((int)(r.Start/page)),last=checked((int)((r.Start+r.Length-1)/page));
                if(first<0 || last>=bits.Length)throw new InvalidDataException("Invalid terrain record");
                for(int i=first;i<=last;i++)if(!bits[i]){bits[i]=true;pages++;}
            }
            var buffer=new byte[512*1024];
            long done=0;int reported=0;
            foreach(var (path,bits) in plan)
            {
                var handle=opened[path].Handle;
                long size=RandomAccess.GetLength(handle);
                for(int i=0;i<bits.Length;)
                {
                    if(ct.IsCancellationRequested)return false;
                    if(!bits[i]){i++;continue;}
                    int start=i++;
                    while(i<bits.Length && bits[i] && i-start<buffer.Length/page)i++;
                    long pos=(long)start*page;
                    int left=(int)Math.Min(size-pos,(i-start)*page);
                    while(left>0)
                    {
                        int n=RandomAccess.Read(handle,buffer.AsSpan(0,left),pos);
                        if(n==0)throw new EndOfStreamException();
                        left-=n;pos+=n;
                    }
                    done+=i-start;
                    int percent=(int)(done*100/pages);
                    if(percent>reported){reported=percent;progress?.Report(percent);}
                }
            }
            lock(gate)
            {
                if(ct.IsCancellationRequested || version!=generation)return false;
                WarmBytes=done*page;files=opened;published=true;return true;
            }
        }
        finally {if(!published)foreach(var f in opened.Values)f.Release();}
    }
}

internal sealed partial class CityScene
{
    internal readonly SceneRecords Records=new();
    internal IEnumerable<SceneRecords.Record> Sources()
    {
        foreach(var b in blocks)
        {
            yield return new(file,b.P,12*b.Count);
            yield return new(file,b.Tags,4*b.Count);
            yield return new(file,b.Scales,4*b.Count);
            yield return new(file,b.Axes,12*b.Count);
        }
        foreach(var model in kinds.Where(k=>k.HasValue).Select(k=>k!.Value.Model).Distinct())
            foreach(var r in model.Sources())yield return r;
    }
}

internal sealed partial class CityModel
{
    internal IEnumerable<SceneRecords.Record> Sources()
    {
        foreach(var level in levels)
        {
            if(level!=levels[0] && level.Triangles>26000)continue;
            yield return new(level.File,level.Points,12*level.Nodes);
            yield return new(level.File,level.Faces,12*level.Triangles);
        }
    }
}
