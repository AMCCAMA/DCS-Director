using static System.Math;

namespace Director;

// One set of dimensions for the panels, the toolbar and the space left for
// map labels. Transient overlays never change the user's open/closed choices.
internal sealed class WorkspaceLayout
{
    internal readonly record struct Mode(bool Live,bool Waiting,bool CanControl,bool Profile,bool Floating,bool English);
    Mode mode;
    double width;
    internal bool RosterOpen { get; set; }=true;
    internal bool InspectorOpen { get; set; }=true;
    internal bool? LocatorOpen { get; set; }
    internal bool Compact { get; private set; }
    internal bool Short { get; private set; }

    internal void Arrange(Size size,Mode next)
    {
        mode=next;
        width=size.Width;
        Short=size.Height<828;
        bool compact=width<1280;
        if(Compact!=compact)RosterOpen=!compact;
        Compact=compact;
    }

    internal void SelectGroup()
    {
        if(Compact)RosterOpen=false;
    }

    internal bool Roster=>!mode.Profile && !mode.Waiting && RosterOpen;
    internal bool RevealRoster=>!Roster && !mode.Waiting && !mode.Profile;
    internal bool Inspector=>!mode.Profile && !mode.Floating && InspectorOpen;
    internal bool Right=>Inspector || mode.Floating;
    internal bool RevealInspector=>!Right && !mode.Profile;
    internal bool Drawer=>Compact && Roster && Right && width-LeftWidth-RightWidth<455;
    internal bool Locator=>LocatorOpen??!Short;
    internal bool MemberPicker=>!mode.Live && (!Short || !Locator);
    internal double LeftWidth=>Compact?275:Clamp(width*.20,288,340);
    internal double RightWidth=>Clamp(width*.276,384,445);
    internal double RouteHeight=>Short?103:174;

    internal bool DenseHeader=>width<(mode.English?1500:1400);
    internal bool Wordmark=>width>=(mode.English?1400:1250) || width>=1160 && !mode.Live;
    internal bool SessionTime=>width>=(mode.English?1320:1200) || !mode.Live;
    internal bool Theatre=>width>=(mode.English?1250:1160) || !mode.Live;
    internal bool ShortSettingsHint=>width<1152;
    internal bool Actions=>!mode.Waiting;
    internal double ActionWidth=>mode.Live ? (mode.CanControl ? (DenseHeader?358:445) : 250) : (Compact?326:438);
    internal double BadgeWidth=>Max(120,width*.5-290);
    internal double CoordinateWidth=>Compact && Right ? Max(180,width-RightWidth-490) : Clamp((width-550)/2-30,280,425);
    internal bool SmallScale=>CoordinateWidth<365 && !Drawer && !mode.Profile;
    internal bool Playback=>!mode.Live && !mode.Profile && !mode.Floating && !Drawer;
    internal double SkyMenuWidth=>Drawer?Clamp(width-LeftWidth-RightWidth-94,240,335):335;

    internal Thickness BottomMargin=>Compact?new(13,0,Right?RightWidth+20:13,10):new(18,0,18,Short?10:14);
    internal Thickness Margin=>Compact?new(13,76,13,Short?83:98):new(18,Short?76:88,18,Short?83:98);
    internal Thickness RightMargin=>Compact && Right?new(0,0,0,Short?-70:-80):new(0);
    internal Thickness Insets=>new(Roster?LeftWidth+36:22,86,Right?RightWidth+46:70,Playback?166:96);
}
