using static Director.WorkspaceWidgets;
namespace Director;
public partial class Main
{
    void InitInstruments()
    {
        Map.AirportPicked = ShowAirport;
        CopyReport.Click+=(_,_)=>
        {
            try{Clipboard.SetText(InstrumentText.Text);Say(Ui.T("已复制完整资料"));}
            catch(Exception ex){Say(ex.Message,true);}
        };
        Map.MeasurementChanged = RefreshMeasures;
        InstrumentClose.Click += (_,_) => SetTool("选择");
        FieldInfo.Click += (_,_) => { if (Airports.SelectedItem is Airfield a) ShowAirport(a); };
        RangeBtn.Click += (_,_) => SetTool(Map.Measuring ? "选择" : "测距");
        RangeFree.Click += (_,_) => SetTool("测距");
        RangeBlue.Click += (_,_) => SetTool("蓝靶眼");
        RangeRed.Click += (_,_) => SetTool("红靶眼");
        RangeUndo.Click += (_,_) => Map.ResetMeasures(true);
        RangeClear.Click += (_,_) => Map.ResetMeasures();
        RangeFit.Click += (_,_) => Locate(Map.MeasurementPoints());
        Bulls.Click += (_,_) => { Map.ShowBulls = Bulls.IsChecked == true; Map.Overlay(); };
        SeeBulls.Click += (_,_) =>
        {
            Bulls.IsChecked = Map.ShowBulls = true;
            Locate(new[] { Map.Blue, Map.Red }.OfType<Geo>());
        };
        void Locate(IEnumerable<Geo> coords)
        {
            var points = coords.ToList();
            if (points.Count == 0) { Say(Ui.T("没有可定位的点位，请检查任务靶眼或更新主机插件。"),true); return; }
            Map.FitMarkers(points);
        }
    }
    async void ShowAirport(Airfield a)
    {
        SetTool("选择");
        Airports.SelectedItem = a;
        InstrumentTitle.Text = Ui.T("机场资料");
        RangeControls.Visibility = Visibility.Collapsed;
        var details=AirportRadio.Describe(a,Map.Scene==null?null:Map.InstrumentCamera.Surface,live);
        InstrumentText.Show(details,true);
        InstrumentBox.Visibility = Visibility.Visible;
        LayersPanel.Visibility=Visibility.Collapsed;
        PaneLayout();
        ((ScrollViewer)InstrumentText.Parent).ScrollToHome();
        if(live||doc.Mission.Weather is not {} weather||Map.Atlas is not {} atlas)return;
        var mission=doc.Mission;
        try
        {
            var height=await Task.Run(()=>FlightWeather.RunwayAltitude(atlas,a,default));
            if(!live&&ReferenceEquals(doc.Mission,mission)&&ReferenceEquals(Airports.SelectedItem,a)&&InstrumentTitle.Text==Ui.T("机场资料"))
                InstrumentText.Show(weather.Describe(mission.Print,height)+"\n\n"+details,true);
        }
        catch(Exception ex){Say(Ui.T("机场气象资料读取失败  ")+ex.Message,true);}
    }
    void InstrumentMode(string s)
    {
        if (Map.Tool != s) Map.ResetMeasures();
        Map.Tool = s;
        Accent(RangeBtn,Map.Measuring);
        InstrumentBox.Visibility = Map.Measuring ? Visibility.Visible : Visibility.Collapsed;
        if (!Map.Measuring) return;
        InstrumentTitle.Text = Ui.T("测距   /   真方位");
        RangeControls.Visibility = Visibility.Visible;
        Accent(RangeFree,s=="测距"); Accent(RangeBlue,s=="蓝靶眼"); Accent(RangeRed,s=="红靶眼");
        RefreshMeasures();
    }
    void RefreshMeasures()
    {
        if (!Map.Measuring) return;
        string text = Map.MeasurementText();
        if (InstrumentText.Text != text) InstrumentText.Show(text,false);
    }
}
