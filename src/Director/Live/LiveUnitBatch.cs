using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using static Director.Ink;

namespace Director;

// The renderer receives the same projected DIP positions as hit testing
// and labels, and only immutable (frozen) 90 px icon images. Never hand it
// a snapshot, mutable WPF transform or a full-screen raster.
internal readonly record struct TrailSegment(Point From,Point To,Color Color,bool Stem,bool Selected,bool First);
internal sealed record UnitFrame(int W,int H,Size View,UnitGlyph[] Icons,TrailSegment[] Lines):OverlayFrame(W,H);

internal sealed partial class LiveUnitBatch
{
    readonly Action redraw;
    // Keep a matching fallback at this precise position in WPF's display
    // list. A camera change moves existing nodes, without recreating icons.
    readonly DrawingGroup root=new(),fallback=new();
    readonly DrawingGroup trails=new();
    readonly ImageDrawing sprite=new();
    readonly DrawingGroup gpu=new() {Opacity=0};
    TrailSegment[] previousLines=[],fallbackLines=[];
    readonly List<UnitGlyph> icons=[];
    readonly List<TrailSegment> lines=[];
    readonly HashSet<BitmapSource> images=[];
    readonly List<UnitGlyph> previous=[];
    UnitFrame? pending;
    bool overflow;

    internal LiveUnitBatch(Action redraw)
    {
        this.redraw=redraw;
        fallback.Children.Add(trails);
        root.Children.Add(fallback);
        gpu.Children.Add(sprite);
        root.Children.Add(gpu);
    }
    internal void Begin()
    {
        icons.Clear();
        lines.Clear();
        images.Clear();
        overflow=false;
    }

    internal void Segment(Point a,Point b,Color color,bool stem,bool selected,bool first=false)
    {
        if(lines.Count>=65536){overflow=true;return;}
        lines.Add(new(a,b,color,stem,selected,first));
    }

    // A stationary overlay redraw needs neither new path geometry nor a new
    // worker snapshot. A changed pose still has a correct immediate fallback.
    internal bool FinishTrails()
    {
        if(overflow)return false;
        if(CollectionsMarshal.AsSpan(lines).SequenceEqual(previousLines))return true;
        previousLines=lines.ToArray();
        return true;
    }

    void DrawFallbackTrails(TrailSegment[] pathLines)
    {
        if(ReferenceEquals(fallbackLines,pathLines))return;
        fallbackLines=pathLines;
        using var ink=trails.Open();
        int i=0;
        while(i<pathLines.Length)
        {
            var first=pathLines[i];
            var track=new StreamGeometry();
            var stems=new StreamGeometry();
            using(var path=track.Open())
            using(var feet=stems.Open())
            {
                path.BeginFigure(first.From,false,false);
                do
                {
                    var segment=pathLines[i++];
                    if(segment.Stem)
                    {
                        feet.BeginFigure(segment.From,false,false);
                        feet.LineTo(segment.To,true,false);
                    }
                    else path.LineTo(segment.To,true,true);
                } while(i<pathLines.Length && !pathLines[i].First);
            }
            var color=new SolidColorBrush(first.Color);
            color.Freeze();
            PaintTrail(ink,track,stems,color,first.Selected,true);
        }
    }

    internal static void PaintTrail(DrawingContext dc,StreamGeometry track,StreamGeometry stems,
        Brush color,bool selected,bool depth)
    {
        track.Freeze(); stems.Freeze();
        if(depth)
        {
            dc.PushOpacity(.74);
            dc.DrawGeometry(null,new Pen(B("#ADFFFFFF"),2.3),stems);
            dc.DrawGeometry(null,new Pen(color,1.25),stems);
            dc.Pop();
        }
        dc.DrawGeometry(null,new Pen(B("#98FFFFFF"),3.5),track);
        dc.DrawGeometry(null,new Pen(color,selected?2.3:1.75),track);
    }

    internal void Symbol(Point p,UnitSymbol icon,double heading,string color,bool selected,double scale)
    {
        var glyph=SymbolPainter.Glyph(p,icon,heading,B(color).Color,selected,scale);
        icons.Add(glyph);
        images.Add(glyph.Image);
    }

    void DrawFallbackIcon(int index,UnitGlyph glyph)
    {
        var p=glyph.At;
        if(index==previous.Count)
        {
            fallback.Children.Add(new DrawingGroup {Transform=new TranslateTransform()});
            previous.Add(default);
        }
        var node=(DrawingGroup)fallback.Children[index+1];
        if((previous[index] with { At=p })!=glyph)
        {
            using var context=node.Open();
            SymbolPainter.DrawGlyph(context,glyph with {At=default},B(glyph.Color.ToString()));
        }
        var offset=(TranslateTransform)node.Transform;
        offset.X=p.X;offset.Y=p.Y;
        previous[index]=glyph;
    }

    void DrawFallback()=>DrawFallback(CollectionsMarshal.AsSpan(icons),previousLines);

    void DrawFallback(ReadOnlySpan<UnitGlyph> symbols,TrailSegment[] history)
    {
        RenderCounters.Count("units.fallbackDraw");
        DrawFallbackTrails(history);
        for(int i=0;i<symbols.Length;i++)DrawFallbackIcon(i,symbols[i]);
        while(previous.Count>symbols.Length)
        {
            fallback.Children.RemoveAt(previous.Count);
            previous.RemoveAt(previous.Count-1);
        }
    }

    bool CanSubmit=>icons.Count+lines.Count>0 && images.Count<=UnitRenderer.AtlasLimit && icons.Count<=4096;

    UnitFrame? NewFrame(Size view,DpiScale dpi)
    {
        int w=(int)Math.Round(view.Width*dpi.DpiScaleX),h=(int)Math.Round(view.Height*dpi.DpiScaleY);
        if(pending is {} current && current.Width==w && current.Height==h && current.View==view &&
           CollectionsMarshal.AsSpan(icons).SequenceEqual(current.Icons) && ReferenceEquals(previousLines,current.Lines))
            return null;
        return new(w,h,view,icons.ToArray(),previousLines);
    }

    internal OverlayMailbox.Job? Pair(OverlayMailbox slot,Size view,DpiScale dpi)
    {
        if(!CanSubmit || NewFrame(view,dpi) is not {} frame)return null;
        return slot.Pair(frame,source=>Accept(frame,source));
    }

    void Accept(UnitFrame frame,ImageSource? source)
    {
        if(source==null)
        {
            if(!ReferenceEquals(pending,frame))return;
            pending=null;
            // A newer pose can be waiting on the terrain lock. Reconstruct
            // the last accepted pose, not the in-flight symbol list.
            if(gpu.Opacity!=0)
            {
                DrawFallback(frame.Icons,frame.Lines);
                ShowFallback();
            }
            sprite.ImageSource=null;
            redraw();
            return;
        }
        pending=frame;
        if(sprite.ImageSource!=source)sprite.ImageSource=source;
        if(sprite.Rect.Size!=frame.View)sprite.Rect=new Rect(frame.View);
        gpu.Opacity=1;
        fallback.Opacity=0;
        RenderCounters.Add("units.icons",frame.Icons.Length);
        RenderCounters.Add("units.lines",frame.Lines.Length);
    }

    internal void Present(ChartSurface surface,DrawingContext dc,Size view,DpiScale dpi)
    {
        if(!CanSubmit)
        {
            Reset(surface);
            DrawFallback();
            dc.DrawDrawing(fallback);
            return;
        }
        if(NewFrame(view,dpi) is {} frame)
        {
            DrawFallback();
            pending=frame;
            ShowFallback();
            if(!surface.UnitOverlay.Submit(frame,source=>Accept(frame,source)))pending=null;
        }
        else if(gpu.Opacity==1)RenderCounters.Count("units.ready");
        dc.DrawDrawing(root);
    }

    void ShowFallback()
    {
        gpu.Opacity=0;
        fallback.Opacity=1;
    }

    internal void Reset(ChartSurface surface)
    {
        pending=null;
        ShowFallback();
        sprite.ImageSource=null;
        surface.UnitOverlay.Reset();
    }
}
