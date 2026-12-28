using System.Windows.Automation;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    // Live values always use metres and km/h, including incomplete edits stored as text.
    // Only typing changes the backing value. Toggling a unit must never feed the
    // rounded display text back into a command or rebuild the rest of the panel.
    sealed class FlightInputs
    {
        public bool Feet { get; private set; }
        public bool Knots { get; private set; }
        public StackPanel Switches { get; } = new() { Orientation=Orientation.Horizontal };
        public event Action? HeightChanged;
        event Action? SpeedChanged;

        public FlightInputs(bool feet,bool knots,bool showHeight,Action<bool,bool> apply)
        {
            Feet=feet; Knots=knots;
            void Switch(string title,string hint,bool altitude)
            {
                var toggle=new CheckBox{Content=title,IsChecked=altitude?Feet:Knots,ToolTip=hint};
                toggle.Click+=(_,_)=>{
                    if(altitude)Feet=toggle.IsChecked==true;
                    else Knots=toggle.IsChecked==true;
                    apply(Feet,Knots);
                    if(altitude)HeightChanged?.Invoke();
                    else SpeedChanged?.Invoke();
                };
                Switches.Children.Add(toggle);
            }
            if(showHeight)Switch(Ui.T("英尺 ft"),Ui.T("勾选使用英尺，取消使用米。自动换算已有高度。"),true);
            Switch(Ui.T("节 kt"),Ui.T("勾选使用节，取消使用千米/小时。自动换算已有速度。"),false);
        }

        public void Sync(bool feet,bool knots)
        {
            Feet=feet; Knots=knots;
            ((CheckBox)Switches.Children[0]).IsChecked=feet;
            ((CheckBox)Switches.Children[1]).IsChecked=knots;
            HeightChanged?.Invoke(); SpeedChanged?.Invoke();
        }
        public UIElement SpeedField(string title,string value,Action<string> store)=>Field(title,value,store,false);
        public UIElement HeightField(string title,string value,Action<string> store)=>Field(title,value,store,true);
        UIElement Field(string title,string value,Action<string> store,bool altitude)
        {
            var box=Input("");
            var caption=Caption("",box);
            var label=(TextBlock)caption.Children[0];
            bool rendering=false;
            double Factor()=>altitude ? (Feet ? .3048 : 1) : (Knots ? 1.852 : 1);
            void Render()
            {
                label.Text=title+" "+(altitude ? (Feet?"ft":"m") : (Knots?"kt":"km/h"));
                AutomationProperties.SetName(box,label.Text);
                rendering=true;
                try
                {
                    box.Text=TryValue(value,out var n) ? (n/Factor()).ToString("0.####",CultureInfo.InvariantCulture) : value;
                    // Undo history from a different unit would silently change the physical value.
                    box.IsUndoEnabled=false;
                    box.IsUndoEnabled=true;
                }
                finally { rendering=false; }
            }
            box.TextChanged+=(_,_)=>{
                if(rendering)return;
                var raw=box.Text.Trim();
                value=TryValue(raw,out var n) ? (n*Factor()).ToString("R",CultureInfo.InvariantCulture) : raw;
                store(value);
            };
            if(altitude)HeightChanged+=Render;else SpeedChanged+=Render;
            Render();
            return caption;
        }
        static bool TryValue(string text,out double n)=>
            double.TryParse(text,NumberStyles.Float,CultureInfo.InvariantCulture,out n) && double.IsFinite(n);
        public static double Validate(string text,double min,double max,bool imperial,bool altitude)
        {
            var scale=imperial ? (altitude ? .3048 : 1.852) : 1d;
            var name=altitude ? (imperial?Ui.T("高度 ft"):Ui.T("高度 m")) : (imperial?Ui.T("速度 kt"):Ui.T("速度 km/h"));
            if(!TryValue(text,out var n) || n<min || n>max)
                throw new IOException(Ui.F($"{name} 范围为 {Math.Ceiling(min/scale*10000)/10000:0.####} 至 {Math.Floor(max/scale*10000)/10000:0.####}"));
            return n;
        }
    }

    FlightInputs LiveInputs(bool flying=true)=>new(Map.Feet,Map.Knots,flying,(feet,knots)=>{
        Map.Feet=feet;
        Map.Knots=knots;
        UpdateTelemetry();
        ShowCurrentRoute();
        Map.Overlay();
    });

}
