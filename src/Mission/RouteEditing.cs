using System.Windows.Input;
using System.Windows.Controls.Primitives;
using static Director.WorkspaceWidgets;

namespace Director;

public sealed partial class MapPane
{
    internal readonly List<(Point mark,Point anchor)> DraftPins=[];
    internal Action<int>? EditPin;
    internal int ReplacePin=-1;
    internal int DraftHit(Point p)
    {
        if(!Live || Directing || Tool is not ("选择" or "取点") || ReplacePin>=0 || Draft.Count!=DraftPins.Count)return -1;
        // Number bubbles can be moved away from the physical waypoint by the label layout.
        for(int i=DraftPins.Count-1;i>=0;i--) if((DraftPins[i].mark-p).Length<=16)return i;
        for(int i=DraftPins.Count-1;i>=0;i--) if((DraftPins[i].anchor-p).Length<=10)return i;
        return -1;
    }
}
public partial class Main
{
    Button? pickRoute;
    void ToggleRoutePick()
    {
        if(sending)return;
        SetTool(Map.Tool=="取点"?"选择":"取点");
    }
    void EditDraftPin(int i)
    {
        if(sending || panel!=2 || commandPage!=0 || Map.Current is not {} g || i<0 || i>=Map.Draft.Count)return;
        var point=Map.Draft[i];
        var session=server.Current?.Session;
        bool Valid()=>!sending && live && session==server.Current?.Session && Map.Current?.Native==g.Native &&
            Map.Draft.Count>i && Map.Draft[i]==point;
        var menu=new ContextMenu {Placement=PlacementMode.MousePoint,PlacementTarget=Map};
        void Item(string title,Action action)
        {
            var item=new MenuItem{Header=title,Padding=new(10,7,16,7)};
            item.Click+=(_,_)=>{if(Valid())action();};
            menu.Items.Add(item);
        }
        Item(Ui.F($"移动航点  {i:00}"),()=>MoveRoutePin(i));
        Item(Ui.T("修改经纬度"),()=>{
            var lat=Input(point.Lat.ToString("F7"));var lon=Input(point.Lon.ToString("F7"));
            var form=new StackPanel{Margin=new(18)};
            var w=Dialog(Ui.F($"修改航点  {i:00}"),form,438,235);
            form.Children.Add(Equal(Caption(Ui.T("纬度 °"),lat),Caption(Ui.T("经度 °"),lon)));
            form.Children.Add(Btn(Ui.T("应用修改"),()=>{
                if(!Valid()){w.Close();return;}
                try { Map.Draft[i]=new(Num(lat,-85,85),Num(lon,-180,180)); DraftLabel();Map.Overlay();w.Close(); }
                catch(Exception e){ MessageBox.Show(w,e.Message); }
            },true));
            w.ShowDialog();
        });
        Item(Ui.F($"删除航点  {i:00}"),()=>RemoveRoutePin(i));
        menu.IsOpen=true;
    }
    void MoveRoutePin(int i)
    {
        SetTool("取点");Map.ReplacePin=i;Map.Overlay();
        Say(Ui.F($"点击新位置替换航点 {i:00}，随后可继续取点。"));
    }
    void RemoveRoutePin(int i)
    {
        Map.ReplacePin=-1;
        if(i>=0 && i<Map.Draft.Count) Map.Draft.RemoveAt(i);
        DraftLabel();Map.Overlay();
    }
}
