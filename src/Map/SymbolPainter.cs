using System.Windows.Media.Imaging;
using static Director.Ink;
using static System.Math;
namespace Director;

internal readonly record struct UnitGlyph(Point At,BitmapSource Image,Color Color,double Heading,
    double Width,bool Top,bool Pointer,bool Selected);

internal static class SymbolPainter
{
    internal const string Blue="#075FFF";
    internal static string SideColor(string side) => side switch { "blue"=>Blue, "red"=>"#DC342F", _=>"#957020" };
    static readonly Geometry Bearing = MakeBearing();
    static readonly Pen BearingEdge=MakeBearingEdge();
    static Pen MakeBearingEdge()
    {
        var pen=new Pen(B("#FFFFFF"),1.15){LineJoin=PenLineJoin.Round};
        pen.Freeze();
        return pen;
    }
    static Geometry MakeBearing()
    {
        var shape = Geometry.Parse("M0,-18 L4.5,-12 -0,-13.6 -4.5,-12 Z");
        shape.Freeze();
        return shape;
    }
    internal static double Width(UnitSymbol icon,bool current,double scale)=>
        (icon.Fixed ? 28 : icon.Top ? 37 : 42)*scale*(current ? 1.25 : 1);
    internal static UnitGlyph Glyph(Point p,UnitSymbol icon,double heading,Color tint,bool selected,double scale)
    {
        bool oriented=double.IsFinite(heading);
        return new(p,UnitSymbols.Tint(icon,tint,true),tint,oriented?heading:0,Width(icon,selected,scale),
            icon.Top,oriented && !icon.Top && !icon.Fixed,selected);
    }

    internal static void DrawSymbol(DrawingContext dc, Point p, UnitSymbol icon, double heading, string color,
                                    bool current=false, bool preview=false, double scale=1)
    {
        var brush=B(color);
        DrawGlyph(dc,Glyph(p,icon,heading,brush.Color,current,scale),brush,preview);
    }

    internal static void DrawGlyph(DrawingContext dc,UnitGlyph glyph,Brush brush,bool preview=false)
    {
        var (p,image,_,heading,width,top,pointer,current)=glyph;
        double radius=width*.465;
        if (preview || current)
        {
            var pen=new Pen(current?B(White):brush,1.6) { DashStyle=preview ? DashStyles.Dash : DashStyles.Solid };
            dc.DrawEllipse(B("#50071936"),pen,p,radius,radius);
        }
        // Draw the bitmap in map coordinates. A ground symbol only needs
        // one transform for its heading marker, independent of the bitmap.
        bool rotate=top && heading!=0;
        if(rotate)dc.PushTransform(new RotateTransform(heading,p.X,p.Y));
        dc.DrawImage(image,new Rect(p.X-width*.5,p.Y-width*.5,width,width));
        if(rotate)dc.Pop();
        if(pointer)
        {
            var (sin,cos)=SinCos(heading*Nav.Rad);
            double x=cos*width/33,y=sin*width/33;
            var transform=new MatrixTransform(x,y,-y,x,p.X,p.Y);
            transform.Freeze();
            dc.PushTransform(transform);
            dc.DrawGeometry(brush,BearingEdge,Bearing);
            dc.Pop();
        }
    }
}
