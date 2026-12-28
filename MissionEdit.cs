using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
namespace Director;

[Flags]
public enum MissionSync { None=0, Payload=1, Radio=2, Route=4, Support=8 }

internal sealed partial class MissionEdit
{
    internal string Text="";
    internal Table Root=new();
    internal readonly Dictionary<string,Table> Groups=[];
    internal static string Hash(string text)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    static Table Ensure(Table parent,string key)
    {
        if(parent.TryGetValue(key,out var value))
            return value as Table ?? throw new InvalidDataException(Ui.F($"字段 {key} 不是数据表，无法同步"));
        var t=new Table();
        parent[key]=t;
        return t;
    }
    static bool Changed(double a,double b)=>Math.Abs(a-b)>1e-7;
    internal static bool Aircraft(Flight g)=>g.Category is "plane" or "helicopter" && g.Side!="custom" && g.Units.Count>0;
    internal static byte[]? Prepare(ZipArchive archive,string path,Mission project,List<Flight> selected,MissionSync sync)
    {
        if(sync==MissionSync.None)return null;
        if(archive.Entries.Count(e=>e.FullName.Equals("mission",StringComparison.OrdinalIgnoreCase))!=1)
            throw new IOException(Ui.T("未找到唯一的 mission 条目"));
        var edit=new MissionEdit();
        var original=Files.FromArchive(archive,path,edit).Mission;
        if(original.Theatre!=project.Theatre || project.SourceHash!=null && original.SourceHash!=project.SourceHash)
            throw new IOException(Ui.T("原任务和导入时的版本不同，请选回原始任务或重新导入。也可取消同步，仅写膝板。"));
        var flights=selected.Where(Aircraft).ToArray();
        if(flights.Length==0)throw new IOException(Ui.T("没有可同步的飞行编组"));
        foreach(var flight in flights)
        {
            var old=original.Groups.SingleOrDefault(x=>x.Id==flight.Id);
            if(old==null || old.Category!=flight.Category || old.Country!=flight.Country ||
                !old.Units.Select(x=>(x.Type,x.Name)).SequenceEqual(flight.Units.Select(x=>(x.Type,x.Name))))
                throw new IOException(Ui.F($"无法匹配原任务编组或成员 {flight.Name}，已取消写入"));
            var group=edit.Groups[flight.Id];
            var units=group.Sub("units").Entries.ToArray();
            for(int i=0;i<units.Length;i++)
            {
                if((sync&(MissionSync.Payload|MissionSync.Radio))==0)break;
                var u=flight.Units[i];
                var card=u.Card??throw new IOException(Ui.F($"{u.Name} 未记录原始挂点和预设，请重新导入任务"));
                var before=old.Units[i].Card!;
                if(sync.HasFlag(MissionSync.Payload))Payload(units[i],before,card,u.Name);
                if(sync.HasFlag(MissionSync.Radio))Radio(units[i],before,card,u.Name);
            }
            if(sync.HasFlag(MissionSync.Route))Route(group,old,flight,original.Theatre);
        }
        if(sync.HasFlag(MissionSync.Support))
            foreach(var id in flights.SelectMany(f=>f.SupportIds).Distinct())
            {
                var current=project.Groups.SingleOrDefault(g=>g.Id==id);
                var before=original.Groups.SingleOrDefault(g=>g.Id==id);
                if(current is not {Support:true} || before is not {Support:true} ||
                    current.NumericCallsign!=before.NumericCallsign || current.Country!=before.Country ||
                    !current.Units.Select(u=>(u.Name,u.Type)).SequenceEqual(before.Units.Select(u=>(u.Name,u.Type))))
                    throw new IOException(Ui.F($"支援机 {current?.Name??id} 无法匹配原任务，请重新选择。"));
                UpdateSupport(edit.Groups[id],before,current);
            }
        var result=LuaSource.Rewrite(edit.Text,edit.Root);
        if(result==edit.Text)return null;
        var bytes=Encoding.UTF8.GetBytes(result);
        if(bytes.Length>64*1024*1024)throw new IOException(Ui.T("修改后的任务数据超过 64 MB"));
        return bytes;
    }

    static void Payload(Table unit,AircraftCard before,AircraftCard current,string name)
    {
        if(!before.Stations.SequenceEqual(current.Stations))
        {
            var payload=Ensure(unit,"payload");
            var pylons=Ensure(payload,"pylons");
            foreach(var slot in before.Stations.Keys.Union(current.Stations.Keys))
            {
                var id=current.Stations.GetValueOrDefault(slot);
                if(id==before.Stations.GetValueOrDefault(slot))continue;
                if(slot<=0 || id!=null && (string.IsNullOrWhiteSpace(id) || id=="<CLEAN>"))
                    throw new IOException(Ui.F($"{name} 的挂点 {slot} 无效"));
                if(id==null)pylons.Remove(slot.ToString());
                else pylons[slot.ToString()]=new Table{["CLSID"]=id};
            }
            // A named preset no longer describes the edited pylon list.
            payload.Remove("name");
        }
        void Set(string key,double? old,double? next,double limit,bool integer=false)
        {
            if(next is not double n || old==n)return;
            if(!double.IsFinite(n)||n<0||n>limit||integer&&n!=Math.Truncate(n))
                throw new IOException(Ui.F($"{name} 的 {key} 数值无效"));
            var payload=Ensure(unit,"payload");
            payload[key]=payload.GetValueOrDefault(key) is string?n.ToString("R",CultureInfo.InvariantCulture):n;
        }
        Set("fuel",before.Fuel,current.Fuel,1000000);
        Set("gun",before.Gun,current.Gun,100);
        Set("chaff",before.Chaff,current.Chaff,100000,true);
        Set("flare",before.Flare,current.Flare,100000,true);
    }

    static void Radio(Table unit,AircraftCard before,AircraftCard current,string name)
    {
        var old=before.Channels.ToDictionary(r=>(r.Radio,r.Channel));
        var next=current.Channels.ToDictionary(r=>(r.Radio,r.Channel));
        if(old.Count==next.Count && old.All(p=>p.Value==next.GetValueOrDefault(p.Key)))return;
        string field=unit.Sub("Radio").Count==0 && unit.Sub("radio").Count>0?"radio":"Radio";
        var radios=Ensure(unit,field);
        bool defaults=!radios.Indexed.Any(p=>p.value.Sub("channels").Count>0);
        foreach(var (id,ch) in old.Keys.Union(next.Keys))
        {
            var was=old.GetValueOrDefault((id,ch));
            var item=next.GetValueOrDefault((id,ch));
            if(!defaults && was==item)continue;
            if(id<1||ch<0)throw new IOException(Ui.F($"{name} 的预设编号无效"));
            var bank=Ensure(radios,id.ToString());
            string k=ch.ToString();
            if(item==null)
            {
                foreach(var key in new[]{"channels","modulations","channelsNames"})
                    if(bank.GetValueOrDefault(key) is Table array)array.Remove(k);
                continue;
            }
            if(!double.IsFinite(item.Frequency)||item.Frequency<0||item.Frequency>9999)
                throw new IOException(Ui.F($"{name} 电台 {id} CH{ch} 的频率无效"));
            var freqs=Ensure(bank,"channels");
            if(defaults||was?.Frequency!=item.Frequency)
            {
                var hz=freqs.Num(k)>=100000;
                freqs[k]=hz?item.Frequency*1e6:item.Frequency;
            }
            if(defaults||was?.Mode!=item.Mode)
            {
                var modes=Ensure(bank,"modulations");
                if(item.Mode=="")modes.Remove(k);
                else modes[k]=item.Mode switch{"AM"=>0d,"FM"=>1d,_=>throw new IOException(Ui.F($"{name} 的调制方式无效"))};
            }
            if(defaults||was?.Label!=item.Label)
            {
                var labels=Ensure(bank,"channelsNames");
                if(item.Label=="")labels.Remove(k);else labels[k]=item.Label;
            }
        }
    }

    static bool Anchored(Table p)=>p.ContainsKey("airdromeId") || p.ContainsKey("helipadId") ||
        p.ContainsKey("linkUnit") || p.Str("type").StartsWith("TakeOff") || p.Str("type").StartsWith("Land");
    static void Route(Table group,Flight old,Flight current,string theatre)
    {
        var route=group.Sub("route");
        var source=route.Sub("points");
        var points=current.Points;
        if(points.Count==0)throw new IOException(Ui.F($"{current.Name} 不能没有航点"));
        if(!source.Indexed.Any())
        {
            if(points.SequenceEqual(old.Points)&&old.Start==current.Start)return;
            throw new IOException(Ui.F($"{current.Name} 缺少原始航路表，无法同步"));
        }
        var plan=current.Plan();
        var original=old.Points.ToDictionary(p=>p.SourceIndex??throw new IOException(Ui.T("原任务航点编号无效")));
        var indices=points.Select(p=>p.SourceIndex).ToArray();
        // Older projects have only visible ordinals. Match by position only for the same number of points.
        if(indices.All(i=>i==null) && old.Points.Count==points.Count)
            indices=old.Points.Select(p=>p.SourceIndex).ToArray();
        var used=indices.OfType<int>().ToHashSet();
        if(used.Count!=indices.Count(i=>i.HasValue) || used.Any(i=>!original.ContainsKey(i)))
            throw new IOException(Ui.F($"{current.Name} 的航点无法与原任务对应，请重新导入"));
        bool rebuild=!indices.SequenceEqual(old.Points.Select(p=>p.SourceIndex));
        if(rebuild)
        {
            if(source.Count!=old.Points.Count)throw new IOException(Ui.F($"{current.Name} 航路含特殊条目，无法安全增删"));
            foreach(int key in original.Keys.Except(used))
            {
                var existing=source.Sub(key.ToString());
                if(Anchored(existing)||existing.Sub("task").Sub("params").Sub("tasks").Count>0 ||
                    existing.Sub("task").Str("id") is not ("" or "ComboTask"))
                    throw new IOException(Ui.F($"{current.Name} 的航点 {key-1:00} 含起降关联或任务动作，请保留该点或取消同步航路"));
            }
        }
        var start=source.Sub(old.Points[0].SourceIndex!.Value.ToString());
        var initialX=start.Num("x");var initialY=start.Num("y");
        var output=rebuild?new Table():source;
        bool timeChanged=Changed(old.Start,current.Start);
        if(timeChanged)group["start_time"]=current.Start;
        for(int i=0;i<points.Count;i++)
        {
            var point=points[i];
            int? key=indices[i];
            var prior=key.HasValue?original[key.Value]:null;
            var row=key.HasValue?source.Sub(key.Value.ToString()):new Table{
                ["action"]="Turning Point",["type"]="Turning Point",["formation_template"]="",
                ["task"]=new Table{["id"]="ComboTask",["params"]=new Table{["tasks"]=new Table()}}
            };
            if(rebuild)output[(i+1).ToString()]=row;
            if(prior==null || prior.Name!=point.Name)row["name"]=point.Name;
            bool moved=prior==null || Math.Abs(point.Lat-prior.Lat)>1e-9 || Math.Abs(point.Lon-prior.Lon)>1e-9;
            bool newStart=i==0 && key!=old.Points[0].SourceIndex;
            bool height=prior==null||Changed(point.Alt,prior.Alt);
            bool level=prior==null||point.Agl!=prior.Agl;
            bool speed=prior==null||Changed(point.Speed,prior.Speed);
            if(moved)
            {
                if(Anchored(row))throw new IOException(Ui.F($"{current.Name} 航点 {i:00} 绑定机场或舰船，请在 DCS 编辑器调整起降位置"));
                var (x,y)=Nav.MissionXY(point.Pos,theatre);
                var check=Nav.Unproject(y,x,Nav.Projection(theatre));
                if(!check.Valid || Nav.Inverse(check,point.Pos).Item1>1)throw new IOException(Ui.F($"{current.Name} 航点 {i:00} 坐标超出战区"));
                row["x"]=x;row["y"]=y;
            }
            if(height)row["alt"]=point.Alt;
            if(level)row["alt_type"]=point.Agl?"RADIO":"BARO";
            if(speed)row["speed"]=point.Speed;
            bool eta=i==0?timeChanged||newStart:prior==null || point.Eta!=prior.Eta;
            if(eta)
            {
                if(i>0 && point.Eta.HasValue && point.Eta<=plan[i-1].T)
                    throw new IOException(Ui.F($"{current.Name} 航点 {i:00} 抵达时间需晚于上一点，或留空自动估算"));
                row["ETA"]=plan[i].T;
                row["ETA_locked"]=i==0 || point.Eta!=null;
                row["speed_locked"]=i>0 && point.Eta==null;
            }
            else if(speed && i>0){row["speed_locked"]=true;row["ETA_locked"]=false;}
            if(i!=0)continue;
            if(moved||newStart)
            {
                double dx=row.Num("x")-initialX,dy=row.Num("y")-initialY;
                group["x"]=row.Num("x");group["y"]=row.Num("y");
                foreach(var unit in group.Sub("units").Entries.Where(u=>u.Placed))
                {
                    unit["x"]=unit.Num("x")+dx;unit["y"]=unit.Num("y")+dy;
                }
            }
            foreach(var unit in group.Sub("units").Entries)
            {
                if(height||newStart)unit["alt"]=point.Alt;
                if(level||newStart)unit["alt_type"]=point.Agl?"RADIO":"BARO";
                if(speed||newStart)unit["speed"]=point.Speed;
            }
        }
        if(rebuild)route["points"]=output;
    }
}
