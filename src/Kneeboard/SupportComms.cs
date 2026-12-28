using System.Text.RegularExpressions;
using System.Windows.Automation;
using static Director.WorkspaceWidgets;

namespace Director;

internal static class SupportComms
{
    internal static bool Awacs(Flight g)=>g.Task=="AWACS"||BriefData.Type(g.Units.FirstOrDefault()?.Type??"")?.Service=="awacs";
    internal static RadioName[] Names(Flight g)
    {
        if(g.NumericCallsign)return [];
        var type=BriefData.Type(g.Units.FirstOrDefault()?.Type??"");
        string[] standard=Awacs(g)?["Overlord","Magic","Wizard","Focus","Darkstar"]:["Texaco","Arco","Shell"];
        var names=type?.Names(g.CountryId);
        return names is {Length:>0} && names.All(x=>standard.Contains(x.Name)) ? names :
            standard.Select((s,i)=>new RadioName(i+1,s)).ToArray();
    }
    internal static (RadioName Name,int Flight,int Member) ParseCall(Flight group)
    {
        var s=group.Callsign;
        var name=Names(group).FirstOrDefault(n=>s.Length==n.Name.Length+2&&s.StartsWith(n.Name,StringComparison.Ordinal));
        if(name==null||s[^2] is <'1' or >'9'||s[^1] is <'1' or >'9'||s[^1]-'0'+group.Units.Count>10)
            throw new IOException(group.Name+Ui.T(" 的呼号不符合 DCS 编队号与机号规则。"));
        return(name,s[^2]-'0',s[^1]-'0');
    }
    internal static (int Channel,string Band,string Id) Beacon(string s)
    {
        if(s=="")return (0,"X","");
        var m=Regex.Match(s.Trim().ToUpperInvariant(),@"^(\d{1,3})\s*([XY])\s*([A-Z0-9]{0,3})$");
        if(!m.Success||!int.TryParse(m.Groups[1].Value,out int ch)||ch is <1 or >126)throw new IOException(Ui.T("TACAN 频道为 1–126，识别码可填最多 3 位字母或数字。"));
        return(ch,m.Groups[2].Value,m.Groups[3].Value);
    }
    internal static (double Mhz,int Mode) Frequency(string s)
    {
        var m=Regex.Match(s,@"^(\d{1,3}(?:\.\d{1,6})?)\s*(?:MHz)?\s*(AM|FM)?$",RegexOptions.IgnoreCase);
        if(!m.Success||!double.TryParse(m.Groups[1].Value,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out double mhz)
            ||mhz is <30 or >399.975)throw new IOException(Ui.T("联系频率范围为 30–399.975 MHz。"));
        return (mhz,m.Groups[2].Value.ToUpperInvariant()=="FM"?1:0);
    }
}
public partial class Main
{
    void SupportControls(StackPanel box,Flight group)
    {
        T Field<T>(T element,string name) where T:FrameworkElement
        {
            AutomationProperties.SetName(element,name);return element;
        }
        var names=SupportComms.Names(group);
        var prefix=names.FirstOrDefault(n=>group.Callsign.StartsWith(n.Name,StringComparison.Ordinal));
        var suffix=prefix==null?"11":group.Callsign.Substring(prefix.Name.Length);
        string Digit(int i)=>suffix.Length>i && suffix[i] is >= '1' and <= '9'?suffix[i].ToString():"1";
        var call=Field(Choice(names,prefix??names.FirstOrDefault(),_=>{}),Ui.T("支援呼号"));
        var digits=Enumerable.Range(1,9).Select(x=>x.ToString());
        var flight=Field(Choice(digits,Digit(0),_=>{}),Ui.T("编队号"));
        var member=Field(Choice(digits,Digit(1),_=>{}),Ui.T("机号"));
        if(group.NumericCallsign)
            box.Children.Add(Hint(Ui.F($"任务使用数字呼号 {group.Callsign}，保留原编号。")));
        else box.Children.Add(Columns((1.8,Caption(Ui.T("呼号"),call)),(1,Caption(Ui.T("编队号"),flight)),(1,Caption(Ui.T("机号"),member))));
        var channel=Field(Input(""),Ui.T("TACAN 频道"));var ident=Field(Input(""),Ui.T("TACAN 识别码"));
        var freq=Field(Input(""),Ui.T("联系频率 MHz"));
        var tacan=Field(new CheckBox{Content=Ui.T("启用 TACAN"),IsChecked=group.Tacan!=""},Ui.T("启用 TACAN"));
        string band="X",mode="AM";
        try
        {
            var beacon=SupportComms.Beacon(group.Tacan);
            channel.Text=beacon.Channel==0?"":beacon.Channel.ToString();band=beacon.Band;ident.Text=beacon.Id;
            if(group.Contact!="")
            {
                var radio=SupportComms.Frequency(group.Contact);
                freq.Text=radio.Mhz.ToString("0.######",CultureInfo.InvariantCulture);
                mode=radio.Mode==1?"FM":"AM";
            }
        }
        catch(IOException){box.Children.Add(Hint(Ui.T("旧工程的通信设置需要重新确认。")));}
        var modulation=Field(Choice(new[]{"AM","FM"},mode,_=>{}),Ui.T("调制方式"));
        var xy=Field(Choice(new[]{"X","Y"},band,_=>{}),Ui.T("TACAN 波段"));
        box.Children.Add(Equal(Caption(Ui.T("联系频率 MHz"),freq),Caption(Ui.T("调制方式"),modulation)));
        box.Children.Add(tacan);
        var beaconFields=Equal(Caption(Ui.T("频道"),channel),Caption(Ui.T("波段"),xy),Caption(Ui.T("识别码"),ident));
        beaconFields.IsEnabled=tacan.IsChecked==true;
        tacan.Checked+=(_,_)=>beaconFields.IsEnabled=true;tacan.Unchecked+=(_,_)=>beaconFields.IsEnabled=false;
        box.Children.Add(beaconFields);
        var type=BriefData.Type(group.Units[0].Type);
        if(type?.Tacan!=true)box.Children.Add(Hint(Ui.T("按空对空信标配置，实际收台能力取决于 DCS 机型。")));
        box.Children.Add(Btn(Ui.T("应用通信设置"),()=>TryUi(()=>{
            string callsign=group.NumericCallsign?group.Callsign:$"{call.SelectedItem}{flight.SelectedItem}{member.SelectedItem}";
            if(!group.NumericCallsign && int.Parse((string)member.SelectedItem)+group.Units.Count>10)throw new IOException(Ui.T("组内机号不能超过 9。"));
            string radio="";
            if(freq.Text.Trim()!="")
            {
                var parsed=SupportComms.Frequency($"{freq.Text.Trim()} MHz {modulation.SelectedItem}");
                radio=$"{parsed.Mhz.ToString("0.######",CultureInfo.InvariantCulture)} MHz {modulation.SelectedItem}";
            }
            else if(group.Contact!="")throw new IOException(Ui.T("请填写联系频率。"));
            string beacon="";
            if(tacan.IsChecked==true)
            {
                var value=SupportComms.Beacon($"{channel.Text.Trim()}{xy.SelectedItem} {ident.Text.Trim()}");
                beacon=$"{value.Channel}{value.Band}  {value.Id}".Trim();
            }
            Stash();group.Callsign=callsign;group.Contact=radio;group.Tacan=beacon;
            Changed();Say(Ui.F($"已更新 {callsign}。写入任务时勾选「支援机通信」可同步。"));
        }),true));
    }
}
