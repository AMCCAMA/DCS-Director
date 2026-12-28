using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows.Media.Imaging;

namespace Director;

// Opt-in diagnostic across device switches. Digests never authorize a cache
// hit. Count both repeated object identities and byte-identical replacements.
internal static class MaterialUploadAudit
{
    static readonly ConditionalWeakTable<object,object> uploaded=new();
    static readonly HashSet<string> signatures=[];

    internal static void Mesh<T>(object owner,string kind,T[] vertices,int[] indices) where T:unmanaged
    {
        if(!RendererOptions.MaterialAudit)return;
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var data=MemoryMarshal.AsBytes(vertices.AsSpan());
        var faces=MemoryMarshal.AsBytes(indices.AsSpan());
        hash.AppendData(data);
        hash.AppendData(faces);
        Record(owner,kind,$"{data.Length}/{faces.Length}",(long)data.Length+faces.Length,hash.GetHashAndReset());
    }

    internal static void Texture(BitmapSource source,byte[] hash)=>
        Record(source,"texture",$"{source.PixelWidth}x{source.PixelHeight}",source.PixelWidth*(long)source.PixelHeight*4,hash);

    static void Record(object owner,string kind,string shape,long bytes,byte[] hash)
    {
        lock(signatures)
        {
            bool same=uploaded.TryGetValue(owner,out _);
            if(!same)uploaded.Add(owner,new());
            string key=$"{kind}/{shape}/{Convert.ToHexString(hash)}";
            bool repeat=same || signatures.Contains(key);
            if(!repeat)
            {
                if(signatures.Count<512)signatures.Add(key);
                else RenderCounters.Count("material.audit.capacity");
            }
            string layer="material.audit."+kind;
            RenderCounters.Count(layer+(same?".sameObject":repeat?".sameContent":".unique"));
            if(repeat)RenderCounters.Count(layer+".repeat."+shape);
            RenderCounters.Add(layer+"RepeatBytes",repeat?bytes:0);
            RenderCounters.Add("material.audit.repeatBytes",repeat?bytes:0);
        }
    }
}
