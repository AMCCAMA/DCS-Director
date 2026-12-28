using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media.Imaging;

namespace Director;

public partial record Book
{
    internal static string Prefix(Flight g)=>"DCSDirector-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(g.Id)))[..16]+"-";
    static IEnumerable<string> Folders(Flight g)
    {
        var types=g.Category is "plane" or "helicopter"?g.Units.Select(u=>u.Type).Where(s=>s!="").Distinct(StringComparer.OrdinalIgnoreCase).ToArray():[];
        if(types.Length==0)yield return "KNEEBOARD/IMAGES/";
        foreach(var type in types)
        {
            if(type is "." or ".." || type.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new InvalidDataException(Ui.T("机型目录无效  ")+type);
            yield return $"KNEEBOARD/{type}/IMAGES/";
        }
    }
    static bool IsOurs(string path,HashSet<string> prefixes)
    {
        var parts=path.Split('/');
        if(parts.Length is not (3 or 4) || !parts[0].Equals("KNEEBOARD",StringComparison.OrdinalIgnoreCase) ||
            !parts[^2].Equals("IMAGES",StringComparison.OrdinalIgnoreCase))return false;
        var file=parts[^1];var split=file.LastIndexOf('-');
        return split>0 && file.Length>split+5 && prefixes.Contains(file[..(split+1)]) && file.EndsWith(".png",StringComparison.OrdinalIgnoreCase)
            && int.TryParse(file.AsSpan(split+1,file.Length-split-5),out _);
    }
    static Dictionary<string,string> Fingerprints(ZipArchive zip,HashSet<string> prefixes,CancellationToken ct)
    {
        var hashes=new Dictionary<string,string>(StringComparer.Ordinal);
        int index=0;
        foreach(var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if(IsOurs(entry.FullName,prefixes))continue;
            using var s=entry.Open();
            hashes.Add((index++)+"|"+entry.FullName,Convert.ToHexString(SHA256.HashData(s)));
        }
        return hashes;
    }
    public async Task<string?> Install(string source,string target,List<Flight> groups,Action<string>? update=null,CancellationToken ct=default,MissionSync sync=MissionSync.None)
    {
        groups=groups.Where(g=>!g.Support).ToList();
        source=Path.GetFullPath(source);target=Path.GetFullPath(target);
        if(!source.EndsWith(".miz",StringComparison.OrdinalIgnoreCase)||!target.EndsWith(".miz",StringComparison.OrdinalIgnoreCase)||groups.Count==0)
            throw new IOException(Ui.T("请选择 .miz 任务和至少一个编组"));
        bool replace=source.Equals(target,StringComparison.OrdinalIgnoreCase);
        if(!replace && File.Exists(target))throw new IOException(Ui.T("另存任务请指定新文件名，避免覆盖其他任务。"));
        var tmp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        var prefixes=groups.Select(Prefix).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var generated=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            update?.Invoke(Ui.T("核对原任务…"));
            var original=await Task.Run(()=>{
                using var input=File.OpenRead(source);
                using(var output=File.Create(tmp))input.CopyTo(output);
                input.Position=0;
                var digest=SHA256.HashData(input);
                using var original=ZipFile.OpenRead(tmp);
                if(original.GetEntry("mission")==null)throw new InvalidDataException(Ui.T("压缩包中没有 mission"));
                var saved=Fingerprints(original,prefixes,ct);
                var mission=MissionEdit.Prepare(original,source,Mission,groups,sync);
                string? newHash=null;
                if(mission!=null)
                {
                    newHash=Convert.ToHexString(SHA256.HashData(mission));
                    var key=saved.Keys.Single(k=>k.EndsWith("|mission",StringComparison.Ordinal));
                    saved[key]=newHash;
                }
                return (digest,saved,mission,newHash);
            },ct);
            using(var zip=ZipFile.Open(tmp,ZipArchiveMode.Update))
            {
                if(original.mission!=null)
                {
                    using var stream=zip.GetEntry("mission")!.Open();
                    stream.SetLength(0);
                    stream.Write(original.mission);
                }
                foreach(var entry in zip.Entries.Where(e=>IsOurs(e.FullName,prefixes)).ToArray())entry.Delete();
                foreach(var g in groups)
                {
                    int total=Pages(g);
                    for(int i=0;i<total;i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        update?.Invoke(Ui.F($"写入 {g.Name}    {i+1} / {total}"));
                        var bmp=await Render(g,i,ct);
                        await Task.Run(()=>{
                            using var ms=new MemoryStream();
                            var enc=new PngBitmapEncoder();enc.Frames.Add(BitmapFrame.Create(bmp));enc.Save(ms);
                            var hash=Convert.ToHexString(SHA256.HashData(ms.GetBuffer().AsSpan(0,(int)ms.Length)));
                            foreach(var folder in Folders(g))
                            {
                                var path=folder+Prefix(g)+$"{i+1:0000}.png";
                                generated.Add(path,hash);
                                using var output=zip.CreateEntry(path,CompressionLevel.NoCompression).Open();
                                ms.WriteTo(output);
                            }
                        },ct);
                    }
                }
            }
            update?.Invoke(Ui.T("校验任务内容和每一张膝板…"));
            var result=await Task.Run<string?>(()=>{
                using(var candidate=ZipFile.OpenRead(tmp))
                {
                    var saved=Fingerprints(candidate,prefixes,ct);
                    if(saved.Count!=original.saved.Count || saved.Any(p=>original.saved.GetValueOrDefault(p.Key)!=p.Value))
                        throw new InvalidDataException(Ui.T("原任务条目验证失败，未替换原文件"));
                    foreach(var entry in candidate.Entries.Where(e=>IsOurs(e.FullName,prefixes)))
                    {
                        ct.ThrowIfCancellationRequested();
                        using var content=entry.Open();
                        if(!generated.Remove(entry.FullName,out var expected)||Convert.ToHexString(SHA256.HashData(content))!=expected)
                            throw new InvalidDataException(Ui.T("膝板图片校验失败"));
                    }
                    if(generated.Count>0)throw new InvalidDataException(Ui.T("膝板页面不完整"));
                }
                ct.ThrowIfCancellationRequested();
                if(!replace){File.Move(tmp,target);return null;}
                using(var f=File.OpenRead(source))
                    if(!SHA256.HashData(f).SequenceEqual(original.digest))throw new IOException(Ui.T("导出期间任务有变动，请重新导入"));
                string backup=source+"."+DateTime.Now.ToString("yyyyMMdd-HHmmss-fff")+".bak";
                File.Replace(tmp,source,backup);
                return backup;
            },ct);
            if(replace && original.newHash!=null)
            {
                Mission.SourceHash=original.newHash;
                if(sync.HasFlag(MissionSync.Route))
                    foreach(var g in groups.Where(MissionEdit.Aircraft))
                        for(int i=0;i<g.Points.Count;i++)
                            g.Points[i]=g.Points[i] with {SourceIndex=(g.Points[i].Number??i)+1};
            }
            return result;
        }
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
}
