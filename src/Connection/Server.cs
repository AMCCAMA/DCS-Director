using System.Diagnostics;
using System.Text;
using System.Security.Cryptography;
namespace Director;

public record Member(string Id, string Name, string Model, bool Player, Geo At, double Alt, double Speed, double Heading, string Fuel, string Agl)
{
    public double Life {get;init;}
    public double? InitialLife {get;init;}
    public string Callsign {get;init;}="";
    public string PlayerName {get;init;}="";
    public string OperatorLabel=>PlayerName!="" ? Ui.T("玩家  ")+PlayerName : Player ? Ui.T("玩家") : "AI";
    public double? Health=>InitialLife>0 ? Math.Clamp(Life/InitialLife.Value,0,1):null;
    public string HealthText=>Health is double h ? $"{h:P0}  ·  {Life:0.##}/{InitialLife:0.##}" : $"{Life:0.##} HP";
    public double Threat { get; init; }
    public int? Ammo { get; init; }
    public string[] Weapons { get; init; } = [];
}
public readonly record struct RouteHeight(double Metres,bool Agl)
{
    internal static RouteHeight? Read(string s)
    {
        if(s.Length<2 || s[0] is not ('M' or 'R') ||
           !double.TryParse(s.AsSpan(1),NumberStyles.Float,CultureInfo.InvariantCulture,out var value) ||
           !double.IsFinite(value) || value is < -1000 or > 100000) return null;
        return new(value,s[0]=='R');
    }
}
public record Group(string Id, string Name, string Kind, string Side, string Model, Geo At, string Lock, string Native, string UnitId, List<Geo> Route)
{
    public List<Member> Members { get; } = [];
    public string PlayerNames=>Members.Exists(m=>m.PlayerName!="")
        ? string.Join("、",Members.Where(m=>m.PlayerName!="").Select(m=>m.PlayerName)) : "";
    public string CrewKey=>Members.Exists(m=>m.Player)
        ? string.Join("\t",Members.Where(m=>m.Player).Select(m=>m.Id+"\t"+m.PlayerName)) : "";
    public RouteHeight?[] Levels { get; init; } = [];
    public RouteHeight? HeightAt(int index) => (uint)index < Levels.Length ? Levels[index] : null;
    internal IEnumerable<(Geo at,double alt,bool agl)> Waypoints => Route.Select((p,i)=>HeightAt(i) is {} z ? (p,z.Metres,z.Agl):(p,0d,true));
    public override string ToString() => Name;
}
public record Template(string Id, string Side, string Kind, string Model)
{
    public string Info = "";
    public Dictionary<int, string> DisplaySmoke = [];
    public override string ToString() => $"{(Side == "red" ? Ui.T("红方") : Side == "blue" ? Ui.T("蓝方") : Ui.T("中立"))} · {Model}   {Info}";
}
public sealed partial class Server : IDisposable
{
    readonly string settingsRoot,savedRoot;
    string ProfileConfig=>Path.Combine(settingsRoot,"profile.txt");
    static readonly string Saved=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Saved Games");
    static readonly string[] KnownProfiles=["DCS.dcs_serverrelease","DCS","DCS.openbeta","DCS.openbeta_server","DCS.release_server"];
    static IEnumerable<string> Installed(string root)=>KnownProfiles.Select(n=>Path.Combine(root,n))
        .Where(p=>Directory.Exists(Path.Combine(p,"Config")));
    internal IEnumerable<string> Profiles(bool dedicated) =>
        Installed(savedRoot).Where(p => ServerName(p) == dedicated);
    internal Task<RunningHost[]> FindHosts(HostDiscovery discovery)
    {
        var selected = Profile;
        return Task.Run(() => discovery.Scan(savedRoot, selected, ProfileFor(true) ?? "", ProfileFor(false) ?? ""));
    }
    public string Profile;
    public bool Dedicated {get;private set;}
    public string HostLabel=>Remote ? AccessLabel : Dedicated?Ui.T("DCS 专服"):Ui.T("DCS 客户端");
    string Remembered(bool dedicated)=>Path.Combine(settingsRoot,dedicated?"profile-server.txt":"profile-client.txt");
    static bool ServerName(string path)=>Path.GetFileName(Path.TrimEndingDirectorySeparator(path)).Contains("server",StringComparison.OrdinalIgnoreCase);
    public Server():this(DirectorInfo.Local,Saved){}
    internal Server(string root,string saved)
    {
        settingsRoot=root;savedRoot=saved;
        Profile=File.Exists(ProfileConfig)?File.ReadAllText(ProfileConfig).Trim():Installed(saved).FirstOrDefault()??Path.Combine(saved,"DCS");
        Dedicated=ServerName(Profile);
        foreach(var mode in new[]{false,true})
            if(File.Exists(Remembered(mode)) && string.Equals(File.ReadAllText(Remembered(mode)).Trim(),Profile,StringComparison.OrdinalIgnoreCase))
                Dedicated=mode;
    }
    internal string? ProfileFor(bool dedicated)
    {
        var file=Remembered(dedicated);
        var path=File.Exists(file)?File.ReadAllText(file).Trim():"";
        if(path!="" && Directory.Exists(Path.Combine(path,"Config"))) return path;
        return Profiles(dedicated).FirstOrDefault();
    }
    internal void SwitchHost(bool dedicated, string? path=null)
    {
        if(Connected)throw new IOException(Ui.T("请先断开当前主机再切换实例"));
        if(Dedicated==dedicated && path==null)return;
        path??=ProfileFor(dedicated);
        if(path==null)throw new IOException(Ui.F($"未找到{(dedicated?Ui.T("专服"):Ui.T("客户端"))}目录，请在设置中指定主机配置目录"));
        Configure(path,dedicated);
    }
    public void Configure(string path,bool? mode=null)
    {
        if(Connected)throw new IOException(Ui.T("请先断开当前主机再切换实例"));
        path=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(Path.Combine(path, "Config"))) throw new IOException(Ui.T("请选择含 Config 的主机配置目录"));
        if (commands.CurrentCount==0 || grids.CurrentCount==0) throw new IOException(Ui.T("请等待当前操作完成再切换主机"));
        var known=KnownProfiles.Contains(Path.GetFileName(path),StringComparer.OrdinalIgnoreCase);
        bool dedicated=known?ServerName(path):mode??Dedicated;
        if(mode.HasValue && mode!=dedicated)
            throw new IOException(Ui.F($"此目录属于 DCS {(dedicated?Ui.T("专服"):Ui.T("客户端"))}，请先切换主机类型。"));
        Directory.CreateDirectory(settingsRoot);
        if(Directory.Exists(Path.Combine(Profile,"Config")) && Dedicated!=dedicated)
            File.WriteAllText(Remembered(Dedicated),Profile);
        File.WriteAllText(Remembered(dedicated),path);
        File.WriteAllText(ProfileConfig,path);
        Disconnect();Profile=path;Dedicated=dedicated;
    }
    string FileAt(string name) => Path.Combine(Profile, @"Scripts\SkyDirector", name);
    FileStream? owner;
    public bool Connected => owner != null || Remote;
    public Snapshot? Current;
    DateTime last, heartbeat,lastStats;
    internal static string StatsPath=>Path.Combine(DirectorInfo.Local,"host-performance.tsv");
    void LogStats(Snapshot snap,DateTime now)
    {
        if(snap.Performance=="" || !SceneSettings.SavePreferences || (now-lastStats).TotalSeconds<2)return;
        lastStats=now;
        try
        {
            var path=StatsPath;
            if(File.Exists(path) && new FileInfo(path).Length>4000000)File.Move(path,path+".old",true);
            File.AppendAllText(path,$"{now.ToLocalTime():yyyy-MM-dd HH:mm:ss}\t{snap.Theatre}\t{snap.Frame}\t{snap.Groups.Count}\t{snap.Joining}\t{snap.Performance}\r\n");
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning(Ui.T("主机性能记录写入失败。{0}"),ex.Message);
        }
    }
    public string Status = Ui.T("尚未连接");
    public async Task<UnitCatalog> Catalog(string session)
    {
        if (link is { } client)
        {
            string raw = await client.Request("catalog","");
            return await Task.Run(() => UnitCatalog.Parse(raw,session));
        }
        var path = FileAt("catalog");
        return await Task.Run(() => UnitCatalog.Parse(ReadShared(path), session));
    }
    public string Install()
    {
        if (Process.GetProcessesByName("DCS_server").Length > 0 || Process.GetProcessesByName("DCS").Length>0)
            throw new IOException(Ui.T("安装插件前请先关闭 DCS 客户端和专服"));
        if (!Directory.Exists(Path.Combine(Profile, "Config"))) throw new IOException(Ui.T("请先选择主机配置目录"));
        var prior = new Dictionary<string, string>
        {
            ["Mission.lua"] = "48E6D233C63419DEC1B7BD80AA096DB869B640C48C579985C464A7FFFCFFE0D8",
            ["SkyDirectorHook.lua"] = "2EC9CEA375B0504E5320BC11361A44B51A2C705C853C0E998D2A773B761125B3"
        };
        var changes = new List<(string path, byte[] next, byte[]? old)>();
        foreach (string name in new[] { "Catalog.lua", "Mission.lua", "SkyDirectorHook.lua" })
        {
            string file = name == "SkyDirectorHook.lua" ? Path.Combine(Profile, @"Scripts\Hooks", name) : FileAt(name);
            var next = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Bridge", name));
            byte[]? old = null;
            if (File.Exists(file))
            {
                old = File.ReadAllBytes(file);
                if (old.SequenceEqual(next)) continue;
                var oldHash=Convert.ToHexString(SHA256.HashData(old));
                bool known140=name=="Mission.lua"&&oldHash=="51EBAD933AEA28FAF3DB1AE408565A140B0BE1B46062D83EB05B56ECA85EB4F0";
                bool known15=name=="Mission.lua"&&oldHash=="21B15DF8E2DDFF621C11C9F4898F2B5841A66E7C9D8DD01607050E3DC95AC73C";
                bool known16 = name switch
                {
                    "SkyDirectorHook.lua" => oldHash is "68DC8BA60FFBF2CC1CB85850273073652C738CBE53573B3CF5806A0C788576AB"
                        or "7578F09D832972B1B0A0D24E5AA3F0DE92B32829C545E357DB2D9A5A24A42C40"
                        or "46A9D206DBF35EC562C3F0A0F6C511C0192C8E5CAFEDDC1BC79E85469FC3C319"
                        or "B93BE6DDFE243D44673816A6DD889658E07AE09CEE3E302BE3707ED82FF23839"
                        or "68E0600CC84F3158D671465E6799EA12898937BC3F0C96538BBEB513C5EDC2A1"
                        or "5830E29F9146399F28D49EFDDC598F4B7E61E6F129C2CDEE4E19D78DC06D2AA5",
                    "Mission.lua" => oldHash=="1173D1644D62FDAB71177FEFE01CCD3BCE885A239BA5F6CE70AA2E4D7926CB50" || oldHash=="467706F55EBD98529D7540AA4B5CD4061D1C470487DAC35F08DE6102400A9202" || oldHash=="41D2F3F52843746826872589B947C5416948176A6483FC9F4A5F5F87C15540DD" || oldHash=="F8671AE560F1E87AAA2BBDAD2546B710F2BA3AFB9864147967B6D116BE7164C1" || oldHash=="BE920BEBBB08FEA308D1A40A93F858D65166B5E44FAB5102461E4F4B7D21FB40" || oldHash=="B068AF83B1F4FB38DE82C5EB1C62745A98CB5E3D028D7B61D1E6B786C6C853F6" || oldHash=="DF19CABB185EB6D6E0EDF13A81BB15C6D9A716B02A273F1FFF2063BCB186CBA8" || oldHash=="CB8CB86FFB103E6766A0EDE55280846258742C2B53BD08A066BA5DF74E95065F",
                    "Catalog.lua" => oldHash=="FD74905C23C244A49EDFBFA7D912700B565169AEAA12D528660B18FCCDFE4A20" || oldHash=="8BEDCA2824440502C915E405CA9601DAF31AF364228B7D3EE02BA46D00258C56" || oldHash=="A9440C6E8E2C9296B1B89E3D259D4268AE806F7C07D286A0B7E2BE7AB4E89499",
                    _ => false
                };
                if (!known16 && !known140 && !known15 && (!prior.TryGetValue(name, out var hash) || oldHash != hash))
                    throw new IOException(Ui.T("检测到自定义或未知插件，未覆盖 ") + file);
            }
            changes.Add((file, next, old));
        }
        var backup = FileAt("backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        bool upgrade = changes.Any(p => p.old != null);
        if (upgrade)
        {
            Directory.CreateDirectory(backup);
            foreach (var c in changes.Where(c => c.old != null)) File.WriteAllBytes(Path.Combine(backup, Path.GetFileName(c.path)), c.old!);
        }
        var done = new Stack<(string path, byte[]? old)>();
        try
        {
            foreach (var c in changes)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(c.path)!);
                var tmp = c.path + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllBytes(tmp, c.next);
                    File.Move(tmp, c.path, c.old != null);
                    done.Push((c.path, c.old));
                }
                finally { if (File.Exists(tmp)) File.Delete(tmp); }
            }
        }
        catch
        {
            foreach (var c in done) { if (c.old != null) File.WriteAllBytes(c.path, c.old); else File.Delete(c.path); }
            throw;
        }
        return upgrade ? Ui.T("原版插件已备份到 ") + backup : "";
    }
    public void Connect()
    {
        if (Connected) return;
        RemoteError = null;
        if (!File.Exists(FileAt("Mission.lua")) || !File.Exists(Path.Combine(Profile, @"Scripts\Hooks\SkyDirectorHook.lua"))) throw new IOException(Ui.T("未找到主机插件，请检查配置目录"));
        if (Process.GetProcessesByName("SkyDirectorServer").Length > 0 || DateTime.UtcNow - File.GetLastWriteTimeUtc(FileAt("active")) < TimeSpan.FromSeconds(2)) throw new IOException(Ui.T("通道正忙，请退出旧服务并稍后重试"));
        owner = new FileStream(FileAt("director.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        last = File.GetLastWriteTimeUtc(FileAt("state")); heartbeat = DateTime.MinValue; Status = Ui.T("等待主机任务");
        Poll();
    }
    public void Disconnect()
    {
        StopSharing();
        link?.Dispose(); link = null;
        owner?.Dispose(); owner = null;
        Current = null; weaponFrame = null; localState = localWeapons = null;
        Status = Ui.T("尚未连接");
    }
    public void Dispose() => Disconnect();
    public bool Poll()
    {
        if (link is { } client) return PollRemote(client);
        if (!Connected) return false;
        try
        {
            var now = DateTime.UtcNow;
            if ((now - heartbeat).TotalSeconds > .85) { File.WriteAllText(FileAt("active"), "DCS Director"); heartbeat = now; }
            var file = FileAt("state");
            var stamp = File.GetLastWriteTimeUtc(file);
            if (stamp.Year < 2000 && (now - last).TotalSeconds < 4) return false;
            if ((now - stamp).TotalSeconds > 4) throw new IOException(Ui.T("等待主机任务 · 快照已过期"));
            if (last == stamp) return false;
            var raw = ReadShared(file);
            var snap = Snapshot.Read(raw);
            if (snap.Session == Current?.Session && snap.Frame < Current.Frame) throw new IOException(Ui.T("丢弃过期帧"));
            if (Current?.Session != snap.Session)
            {
                StopSharing();
                localWeapons = null;
            }
            last = stamp; Current = snap; localState = raw;
            Sharing?.Publish(raw);
            LogStats(snap,now);
            Status = $"{(snap.Paused ? Ui.T("暂停") : Ui.T("在线"))}   {snap.Theatre}   {Nav.Time(snap.Seconds)}   #{snap.Frame}" + (snap.Joining > 0 ? Ui.T(" · 加入同步") : ""); return true;
        }
        catch (Exception ex)
        {
            if ((ex is IOException or UnauthorizedAccessException) && (ex.HResult & 65535) is 2 or 5 or 32 && (DateTime.UtcNow - last).TotalSeconds < 4) return false;
            StopSharing();
            Status = ex.Message; bool clear = Current != null; Current = null; return clear;
        }
    }
    static string ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream); return reader.ReadToEnd();
    }
    readonly SemaphoreSlim commands = new(1), grids = new(1);
    async Task<string> Request(string input, string output, string body, int ttl, CancellationToken ct)
    {
        var snap = Current ?? throw new IOException(Ui.T("主机离线"));
        if (snap.Paused) throw new IOException(Ui.T("任务暂停中"));
        if (link is { } client)
        {
            if (input != "request" || client.Session != snap.Session) throw new IOException(Ui.T("远程模式使用本机地图数据"));
            return await client.Request("command",body);
        }
        string id = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        string tmp = FileAt(id + ".tmp");
        var sw = Stopwatch.StartNew();
        try
        {
            File.WriteAllText(tmp, $"{snap.Session} {id} {DateTimeOffset.UtcNow.ToUnixTimeSeconds() + ttl} {body}", Encoding.ASCII);
            File.Move(tmp, FileAt(input), false);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
        var prev = DateTime.MinValue;
        while (sw.Elapsed.TotalSeconds < ttl + 1)
        {
            await Task.Delay(45, ct);
            if (Current?.Session != snap.Session) throw new IOException(Ui.T("会话已改变，请刷新确认 · ") + Status);
            string value;
            try
            {
                var file = FileAt(output); var stamp = File.GetLastWriteTimeUtc(file);
                if (stamp == prev) continue;
                value = ReadShared(file); prev = stamp;
            }
            // A file being unlinked by the hook may briefly report ACCESS_DENIED.
            // Only retry reading this reply. Resending the action could duplicate entities.
            catch (Exception ex) when(ex is IOException or UnauthorizedAccessException) { continue; }
            if (value.Length<27 || !value.StartsWith(id + " ", StringComparison.Ordinal)) continue;
            if (value[25] != 'Y') throw new InvalidOperationException(Ui.HostText(value[27..]));
            return value[27..];
        }
        throw new TimeoutException(Ui.T("没有收到对应回执，请检查主机实际状态"));
    }
    public async Task<string> Submit(Deployment plan)
    {
        if (!await commands.WaitAsync(0)) throw new IOException(Ui.T("请等待上一个操作完成"));
        try
        {
            var snap = Current ?? throw new IOException(Ui.T("主机离线"));
            var body = plan.ToCommand(snap);
            plan.Pending = true;
            try
            {
                plan.Receipt = await Request("request", "reply", body, 5, CancellationToken.None);
                return plan.Receipt;
            }
            catch (TimeoutException) { plan.Receipt = Ui.T("回执未知"); throw; }
            finally { plan.Pending = false; }
        }
        finally { commands.Release(); }
    }
    public async Task<string> Send(string body)
    {
        if (!await commands.WaitAsync(0)) throw new IOException(Ui.T("请等待上一个操作完成"));
        try
        {
            var snap = Current ?? throw new IOException(Ui.T("请连接主机"));
            var a = body.Split(' ');
            var old = snap.Groups.GetValueOrDefault(a[1]);
            var reply = await Request("request", "reply", body, a[0]=="place" ? 5 : 3, CancellationToken.None);
            if (a[0] is not ("spawn" or "delete" or "route")) return reply;
            for (int i = 0; i < 45; i++)
            {
                await Task.Delay(125);
                var next = Current;
                if (next?.Session != snap.Session) break;
                if (next.Frame <= snap.Frame) continue;
                if (a[0] == "spawn" && next.Groups.Values.Any(g => g.Name == reply && g.Members.Count > 0)) return reply + Ui.T(" · 已在主机出现");
                if (a[0] == "delete" && old != null && !next.Groups.Values.Any(g => g.Native == old.Native || g.Members.Any(u => u.Id == old.UnitId))) return Ui.T("已确认离场");
                if (a[0] == "route" && next.Groups.TryGetValue(a[1], out var g1) && g1.Route.Count * 2 == a.Length - 5 && g1.Route.SelectMany(p => new[] { p.Lat, p.Lon }).SequenceEqual(a.Skip(5).Select(double.Parse))) return Ui.T("主机已记录航路");
            }
            throw new IOException(Ui.T("收到执行回执，尚未确认后续快照"));
        }
        finally { commands.Release(); }
    }
    public async Task<Surface> Sample(string theatre, Geo at, int width, CancellationToken ct, int n = 385)
    {
        if (Remote) throw new IOException(Ui.T("远程模式使用本机地图数据"));
        await grids.WaitAsync(ct);
        try
        {
            if (theatre != Current?.Theatre) throw new IOException(Ui.T("当前地图与主机不符"));
            var session = Current.Session;
            for (int i = 0; File.Exists(FileAt("terrain.in")) && i < 140; i++) await Task.Delay(80, ct);
            ct.ThrowIfCancellationRequested();
            if (Current?.Session != session) throw new IOException(Ui.T("当前主机会话已经切换"));
            at = new(Math.Round(at.Lat, 6), Math.Round(at.Lon, 6));
            var raw = await Request("terrain.in", "terrain.out", $"{at.Lat:F6} {at.Lon:F6} {width} {n}", 30, ct);
            var values = await Task.Run(() =>
            {
                var arr = new float[n * n]; int i = 0;
                foreach (var part in raw.AsSpan().Split(' '))
                {
                    int dm = int.Parse(raw.AsSpan()[part]);
                    if (Math.Abs(dm) > 120000) throw new InvalidDataException(Ui.T("异常高程"));
                    arr[i++] = dm / 10f;
                }
                if (i != arr.Length) throw new InvalidDataException(Ui.T("高程采样不完整"));
                return arr;
            }, ct);
            return new(at, width, n, values);
        }
        finally { grids.Release(); }
    }
}
