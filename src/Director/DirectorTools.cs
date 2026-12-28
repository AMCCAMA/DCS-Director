using System.Text;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    int directorPage,smokeSize=1;
    string groupText="",messageSeconds="15",laserCode="1688",laserStatusKey="",smokeSeconds="120";
    OrderTarget? laserTarget,messageTarget,recipient;
    Geo? laserPoint,messagePoint,effectPoint;
    StackPanel? laserRows;
    readonly Dictionary<string,TextBlock> laserLabels = new();
    TextBlock? coordinatePreview,recipientSummary;

    void ResetDirectorTools()
    {
        laserTarget=messageTarget=recipient=null;
        laserPoint=messagePoint=effectPoint=null;
        groupText="";directorPage=0;
    }

    void DirectorEditor(Snapshot snap)
    {
        PageTitle(Ui.T("指挥"));
        FixedHead.Children.Add(Segments([Ui.T("特效"),Ui.T("激光"),Ui.T("消息"),Ui.T("爆炸列表")],directorPage,n=>
        {
            directorPage=n;SetTool("选择");LiveEditor();DetailsScroll.ScrollToHome();
        }));
        if(!snap.DirectorV2 && directorPage is 0 or 1)
        {
            Add(Tip(Ui.T("定时烟柱和自动激光源需要更新主机插件。关闭 DCS 后在设置中安装，再重新开服。"),Amber,"#FFF4DE"));
            Add(Link(Ui.T("目录与主机插件"),Folders,"\uE713"));
        }
        switch(directorPage)
        {
            case 0: EffectsPanel(snap);break;
            case 1: if(snap.DirectorV2)LaserPanel();break;
            case 2: if(snap.DirectorTools)MessagePanel(snap);break;
            case 3: BlastEditor();break;
        }
    }

    static string CoordinateReport(Geo p,double altitude)=>
        Ui.F($"{Nav.Coordinates(p)}\n海拔   {altitude:0.0} m   /   {altitude/.3048:0} ft");
    static string PositionArgs(Geo p)=>FormattableString.Invariant($"{p.Lat:F7} {p.Lon:F7}");
    static int Seconds(string text,int maximum)
    {
        if(!int.TryParse(text,out int seconds) || seconds<1 || seconds>maximum)
            throw new IOException(Ui.F($"持续时间须为 1 至 {maximum} 秒的整数"));
        return seconds;
    }
    void EffectsPanel(Snapshot snap)
    {
        Add(Beside(Heading(Ui.T("特效位置")),Link(Ui.T("地图选点"),()=>SetTool("特效地点"))));
        Add(Tip(effectPoint is {} p ? Nav.Coordinates(p) : Ui.T("点击「地图选点」，再点选投放地点。")));
        void Fire(string action)
        {
            if(effectPoint is not {} point)throw new IOException(Ui.T("请先选择特效位置"));
            if(server.Current?.Session!=snap.Session)throw new IOException(Ui.T("任务已切换"));
            _=SendOrder(action+" "+PositionArgs(point),()=>effectPoint=null);
        }
        if(snap.DirectorV2)
        {
            Add(Heading(Ui.T("定时烟柱")));
            var sizes=new ComboBox{ItemsSource=new[]{Ui.T("小型"),Ui.T("中型"),Ui.T("大型"),Ui.T("特大型")},SelectedIndex=smokeSize};
            sizes.SelectionChanged+=(_,_)=>smokeSize=sizes.SelectedIndex;
            Row(Caption(Ui.T("烟雾大小"),sizes),Entry(Ui.T("烟雾持续时间（秒）"),smokeSeconds,v=>smokeSeconds=v));
            Add(Hint(Ui.T("纯烟雾 · 1 至 3600 秒，按任务时间自动停止。")));
            Add(ActionButton(Ui.T("投放定时烟柱"),()=>TryUi(()=>Fire($"plume 0 {smokeSize+5} {Seconds(smokeSeconds,3600)} 0")),true,!sending));
            Add(Rule());
        }
        Add(Heading(Ui.T("彩色标记")));
        var colors=new ComboBox{ItemsSource=new[]{Ui.T("白色"),Ui.T("绿色"),Ui.T("红色")},SelectedIndex=effectColor};
        colors.SelectionChanged+=(_,_)=>effectColor=colors.SelectedIndex;
        Add(Caption(Ui.T("标记颜色"),colors));Add(Hint(Ui.T("彩烟和信号弹使用 DCS 默认大小和时长。")));
        string ColorKey()=>new[]{"white","green","red"}[effectColor];
        Row(ActionButton(Ui.T("投放彩烟"),()=>TryUi(()=>Fire($"smoke 0 {ColorKey()} 0 0")),false,!sending),
            ActionButton(Ui.T("信号弹"),()=>TryUi(()=>Fire($"flare 0 {ColorKey()} 0 0")),false,!sending));
    }

    void RecipientControls(Snapshot snap)
    {
        Add(Beside(Heading(Ui.T("收件组群")),Link(Ui.T("地图选组"),()=>SetTool("收件组群"))));
        var box=new ComboBox{MaxDropDownHeight=310,IsTextSearchEnabled=true};
        System.Windows.Automation.AutomationProperties.SetName(box,Ui.T("收件组群"));
        void Refresh(Snapshot now)
        {
            var options=now.Groups.Values.Where(g=>g.Kind!="static" && g.Members.Count>0)
                .OrderByDescending(g=>g.PlayerNames!="").ThenBy(g=>g.Name)
                .Select(g=>new OrderTarget($"g{g.Id}x{g.Native}",$"{g.Name}   /   {TeamName(g.Side)}")).ToList();
            box.ItemsSource=options;
            box.SelectedItem=options.FirstOrDefault(o=>o.Key==recipient?.Key);
        }
        Refresh(snap);
        box.DropDownOpened+=(_,_)=>{if(server.Current is {} now)Refresh(now);};
        box.SelectionChanged+=(_,_)=>
        {
            if(box.SelectedItem is OrderTarget selected){recipient=selected;UpdateDirectorStatus();}
        };
        Add(box);recipientSummary=Hint("");Add(recipientSummary);
        Add(Entry(Ui.T("持续时间（秒）"),messageSeconds,v=>messageSeconds=v));
        UpdateDirectorStatus();
    }
    void SendGroup(Snapshot snap,string text)
    {
        var now=server.Current;
        if(now==null || snap.Session!=now.Session)throw new IOException(Ui.T("任务已切换，请重新选择"));
        if(recipient?.Find(now) is not {} pair || pair.group.Kind=="static")throw new IOException(Ui.T("请指定仍在场的收件组群"));
        var body=text.Trim().ReplaceLineEndings("\n");
        if(body=="" || body.Any(c=>char.IsControl(c)&&c!='\n'))throw new IOException(Ui.T("请输入消息或选择坐标"));
        var bytes=Encoding.UTF8.GetBytes(body);
        if(bytes.Length>2048)throw new IOException(Ui.T("消息最长 2048 字节，请缩短内容"));
        _=SendOrder($"message {pair.group.Id} {pair.group.Native} {Seconds(messageSeconds,600)} {Convert.ToHexString(bytes)}");
    }
    static string MemberReport(OrderTarget target,Snapshot now)
    {
        var hit=target.Find(now)??throw new IOException(Ui.T("坐标目标已离场，请重新选择"));
        return $"{hit.member.Name}   /   {hit.member.Model}\n{CoordinateReport(hit.member.At,hit.member.Alt)}";
    }
    Button MemberSend(Snapshot snap,Group group,Member m)
    {
        var target=OrderTarget.For(group,m,false);
        var button=ActionButton(Ui.T("发送该成员坐标与高度"),()=>TryUi(()=>
            SendGroup(snap,MemberReport(target,server.Current??throw new IOException(Ui.T("主机已断开"))))),false,!sending);
        button.ToolTip=m.Name;
        return button;
    }
    string Attachment(Snapshot snap)
    {
        if(messageTarget!=null)return MemberReport(messageTarget,snap);
        return messagePoint is {} p ? Ui.T("指定地点\n")+Nav.Coordinates(p) : "";
    }
    void MessagePanel(Snapshot snap)
    {
        RecipientControls(snap);
        Add(Rule());
        Add(Beside(Heading(Ui.T("附加坐标")),Link(Ui.T("移除坐标"),()=>{messagePoint=null;messageTarget=null;LiveEditor();})));
        Row(ActionButton(Ui.T("选取地点"),()=>SetTool("消息地点")),ActionButton(Ui.T("选取单位"),()=>SetTool("消息单位")));
        coordinatePreview=Hint("");coordinatePreview.Foreground=B(Navy);Add(coordinatePreview);
        UpdateDirectorStatus();
        var text=Input(groupText);
        text.VerticalContentAlignment=VerticalAlignment.Top;text.AcceptsReturn=true;text.TextWrapping=TextWrapping.Wrap;
        text.MinHeight=84;text.MaxHeight=160;text.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        text.TextChanged+=(_,_)=>groupText=text.Text;
        Add(Caption(Ui.T("消息内容"),text));
        Footer(ActionButton(Ui.T("发送组群消息"),()=>TryUi(()=>
        {
            var now=server.Current??throw new IOException(Ui.T("主机已断开"));
            SendGroup(snap,groupText.Trim()+"\n"+Attachment(now));
        }),true,!sending));
    }

    void LaserPanel()
    {
        Add(Entry(Ui.T("激光编码"),laserCode,v=>laserCode=v));
        Add(Hint(Ui.T("首位为 1，第二位 1–7，后两位各 1–8。开始后自动创建隐藏的空中照射源。")));
        if (server.Current is { LaserFeedback:false })
            Add(Tip(Ui.T("主机插件不支持光斑回读。请在开服电脑更新主机插件。"),Amber,"#FFF4DE"));
        else Add(Hint(Ui.T("绿圈表示主机光斑回读与目标一致，橙色虚线表示尚未确认。")));
        Add(Heading(Ui.T("照射目标")));
        Row(ActionButton(Ui.T("跟随单位"),()=>SetTool("激光目标")),ActionButton(Ui.T("固定地点"),()=>SetTool("激光地点")));
        coordinatePreview=Hint("");coordinatePreview.Foreground=B(Navy);Add(coordinatePreview);
        Add(Rule());Add(Heading(Ui.T("正在照射")));laserRows=new StackPanel();Add(laserRows);
        UpdateDirectorStatus();
        Footer(ActionButton(Ui.T("开始照射"),()=>TryUi(()=>
        {
            var now=server.Current??throw new IOException(Ui.T("主机已断开"));
            if(!System.Text.RegularExpressions.Regex.IsMatch(laserCode,@"^1[1-7][1-8][1-8]\z"))
                throw new IOException(Ui.T("请输入有效的四位激光编码，如 1688"));
            if(now.Lasers.ContainsKey(laserCode))throw new IOException(Ui.T("编码已占用，请先停止原照射"));
            if(laserPoint is {} point)_=SendOrder($"autolase {laserCode} point {PositionArgs(point)}");
            else if(laserTarget?.Find(now)!=null)_=SendOrder($"autolase {laserCode} {laserTarget.Key}");
            else throw new IOException(Ui.T("请选择在场单位或地图地点"));
        }),true,!sending));
    }

    void UpdateDirectorStatus()
    {
        if(server.Current is not {} snap)return;
        if(recipientSummary!=null)
            recipientSummary.Text=recipient?.Find(snap) is {} to
                ? (to.group.PlayerNames==""?Ui.T("未识别到在座玩家"):Ui.T("在座玩家    ")+to.group.PlayerNames)
                : recipient==null ? Ui.T("选择编组或点击「地图选组」。") : Ui.T("原收件组已离场，请重新选择。");
        if(coordinatePreview!=null)
        {
            try
            {
                coordinatePreview.Text=directorPage==1 ?
                    laserPoint is {} p ? Nav.Coordinates(p) : laserTarget!=null?MemberReport(laserTarget,snap):Ui.T("请选择单位或地点。")
                    : messageTarget==null && messagePoint==null ? Ui.T("可单独发送文字，也可附加坐标。单位位置取自发送时的最新快照。") : Attachment(snap);
            }
            catch(IOException ex){coordinatePreview.Text=ex.Message;}
        }
        if(laserRows==null)return;
        var key=":"+string.Join(";",snap.Lasers.Select(x=>x.Key+x.Value.Token+x.Value.Target.Key));
        if(laserStatusKey!=key)
        {
            laserStatusKey=key;
            laserRows.Children.Clear();
            laserLabels.Clear();
            if(snap.Lasers.Count==0)laserRows.Children.Add(Hint(Ui.T("暂无照射。停止或目标离场时自动清除照射源。")));
            var session = snap.Session;
            foreach(var (code,laser) in snap.Lasers.OrderBy(x=>x.Key))
            {
                var label = laserLabels[code] = Hint("");
                laserRows.Children.Add(Beside(label,ActionButton(Ui.T("停止"),()=>
                {
                    if(server.Current?.Session==session)_=SendOrder($"unlase {code} {laser.Token} {laser.Target.Key}");
                },false,!sending)));
            }
        }
        foreach(var (code,laser) in snap.Lasers)
        {
            var label=laserLabels[code];
            string target=laser.Point!=null ? Ui.T("固定地点") : laser.Target.Find(snap)?.member.Name ?? Ui.T("目标离场");
            string status=laser.Confirmed ? Ui.T("光斑已确认") : laser.Tracking switch
            {
                "offset"=>Ui.T("光斑偏离"),
                "blocked"=>Ui.T("地形遮挡照射路径"),
                "recovering"=>Ui.T("正在恢复照射"),
                "stale"=>Ui.T("照射更新中断"),
                "stopping"=>Ui.T("正在停止照射"),
                "pending"=>Ui.T("等待光斑回读"),
                _=>Ui.T("光斑未验证")
            };
            label.Foreground=B(laser.Confirmed ? Green : Amber);
            label.Text=$"{code}   ·   {target}\n{status}"+(laser.Spot is {} spot ? "\n"+Nav.Coordinates(spot) :
                laser.Point is {} point ? "\n"+Nav.Coordinates(point) : "");
        }
    }
}
