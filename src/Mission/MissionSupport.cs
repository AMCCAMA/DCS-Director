namespace Director;

internal sealed partial class MissionEdit
{
    static void UpdateSupport(Table group,Flight before,Flight current)
    {
        var units=group.Sub("units").Entries.ToArray();
        if(units.Length==0)throw new IOException(Ui.T("找不到支援机成员。"));
        if(current.Callsign!=before.Callsign)
        {
            if(before.NumericCallsign)throw new IOException(Ui.T("请保留该机型的数字呼号。"));
            var (name,number,member)=SupportComms.ParseCall(current);
            for(int i=0;i<units.Length;i++)
            {
                var call=Ensure(units[i],"callsign");
                call["1"]=(double)name.Index;
                call["2"]=(double)number;
                call["3"]=(double)(member+i);
                call["name"]=$"{name.Name}{number}{member+i}";
            }
        }
        if(before.Contact==current.Contact && before.Tacan==current.Tacan)return;
        var waypoints=group.Sub("route").Sub("points").Entries.ToList();
        if(waypoints.Count==0)throw new IOException(Ui.F($"{current.Name} 缺少任务起始航点。"));
        double leader=units[0].Num("unitId");
        List<(Table wrapper,Table param)> Find(string id,bool initial)
        {
            var found=new List<(Table,Table)>();
            foreach(var wp in waypoints)
            {
                foreach(var wrapper in wp.Sub("task").Sub("params").Sub("tasks").Entries)
                {
                    var action=wrapper.Sub("params").Sub("action");
                    if(wrapper.GetValueOrDefault("enabled") is false || action.Str("id")!=id)continue;
                    var param=Ensure(action,"params");
                    if(id=="ActivateBeacon" && (param.Num("type") is not (0 or 4) ||
                        param.Num("unitId")>0 && param.Num("unitId")!=leader))continue;
                    found.Add((wrapper,param));
                }
                if(initial||found.Count>0)break;
            }
            return found;
        }
        Table Append(string id)
        {
            var task=Ensure(waypoints[0],"task");
            if(task.Str("id") is not ("" or "ComboTask"))throw new IOException(Ui.F($"{current.Name} 起始航点任务不支持追加通信指令。"));
            task["id"]="ComboTask";
            var tasks=Ensure(Ensure(task,"params"),"tasks");
            int number=tasks.Indexed.Select(t=>t.index).DefaultIfEmpty(0).Max()+1;
            var param=new Table();
            tasks[number.ToString()]=new Table
            {
                ["enabled"]=true,["auto"]=false,["number"]=(double)number,["id"]="WrappedAction",
                ["params"]=new Table{["action"]=new Table{["id"]=id,["params"]=param}}
            };
            return param;
        }
        if(before.Contact!=current.Contact)
        {
            var (mhz,mode)=SupportComms.Frequency(current.Contact);
            var hz=Math.Round(mhz*1e6);
            group["frequency"]=mhz;group["modulation"]=(double)mode;
            group["radioSet"]=true;group["communication"]=true;
            foreach(var u in units)
            {
                if(u.ContainsKey("frequency"))u["frequency"]=u.Num("frequency")>=100000?hz:mhz;
                if(u.ContainsKey("modulation"))u["modulation"]=(double)mode;
            }
            var commands=Find("SetFrequency",true).Select(x=>x.param).ToList();
            if(commands.Count==0)commands.Add(Append("SetFrequency"));
            foreach(var p in commands)
            {
                p["frequency"]=hz;p["modulation"]=(double)mode;
                if(!p.ContainsKey("power"))p["power"]=10d;
            }
        }
        if(before.Tacan==current.Tacan)return;
        var beacons=Find("ActivateBeacon",false);
        if(beacons.Count>1)throw new IOException(Ui.F($"{current.Name} 同一航点存在多个导航台，请先在任务编辑器确认。"));
        var (ch,band,ident)=SupportComms.Beacon(current.Tacan);
        if(ch==0)
        {
            if(beacons.Count==0)throw new IOException(Ui.F($"{current.Name} 未找到可安全关闭的 TACAN 动作。"));
            beacons[0].wrapper["enabled"]=false;
            return;
        }
        if(leader<=0)throw new IOException(Ui.T("TACAN 未找到有效的飞机编号。"));
        var b=beacons.Count>0?beacons[0].param:Append("ActivateBeacon");
        bool aa=beacons.Count>0 && b.ContainsKey("AA")?b.Flag("AA"):
            SupportComms.Awacs(current)||BriefData.Type(current.Units[0].Type)?.Tacan!=true;
        bool y=band=="Y";
        int mhzBase=aa||y?(ch<64?1087:961):(ch<64?961:1087);
        b["type"]=4d;b["system"]=aa?(y?14d:13d):(y?5d:4d);
        b["unitId"]=leader;b["AA"]=aa;b["bearing"]=!aa;
        b["frequency"]=(mhzBase+ch)*1e6;b["modeChannel"]=band;b["channel"]=(double)ch;b["callsign"]=ident;
    }
}
