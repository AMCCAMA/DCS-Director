using static System.Math;

namespace Director;

internal static partial class RangeRenderer
{
    // Canonical geometry order, shared-site wire suppression and opacity rules
    // for both the WPF bitmap and the direct GPU output.
    sealed class PaintPlan
    {
        internal const int Band=48;
        internal readonly RangeView View;
        internal readonly int Width,Height,Cut,Shaded,Shade,Tint,Shadow,Period;
        internal readonly (RangePath Body,int color)[][] Fills;
        internal readonly (Envelope Paint,bool Draft,Shell mesh,double extent)[] Layers;
        readonly bool[] sharedGrid;
        readonly bool planShadow;

        internal PaintPlan(RangeRequest request,Dictionary<RangeKey,RangeShape> shapes)
        {
            var view=View=request.View;
            Width=(int)Ceiling(view.Width*view.Dpi);
            Height=(int)Ceiling(view.Height*view.Dpi);
            var layers=Layers=request.Items.Select(i=>(i.Paint,i.Draft,mesh:shapes[i.Key].Mesh,extent:i.Key.Radius/view.Area.Width)).ToArray();
            sharedGrid=new bool[layers.Length];
            if(view.Depth && !view.Dense)
            {
                for(int i=1;i<layers.Length;i++)
                {
                    var k=request.Items[i].Key;
                    double span=Min(1500,k.Radius*.025);
                    for(int j=0;j<i;j++)
                    {
                        var a=request.Items[j].Key;
                        if(sharedGrid[j] || a.Radius!=k.Radius || layers[i].Paint!=layers[j].Paint ||
                            layers[i].Draft!=layers[j].Draft)continue;
                        if(Abs(view.Area.X(k.At)-view.Area.X(a.At))<=span &&
                           Abs(view.Area.Y(k.At)-view.Area.Y(a.At))<=span && Abs(k.Altitude-a.Altitude)<span)
                        {sharedGrid[i]=true;break;}
                    }
                }
            }
            Cut=layers.Count(x=>x.mesh.CutEdges>0);
            Shaded=request.Paint==null?0:layers.Count(x=>x.mesh.Depth!=null || !x.mesh.Shadow.IsEmpty());
            if(request.Paint is {} mask)
            {
                Shade=InkPixel(mask.Color,mask.Alpha*3.4);
                Tint=InkPixel(mask.Color,mask.Alpha*.5);
                Shadow=InkPixel(mask.Color,mask.Alpha);
                planShadow=!view.MergedShadows && !view.Depth;
            }
            Period=Max(4,(int)Round(14*view.Dpi));
            Fills=layers.GroupBy(x=>x.Paint).Select(team=>team.OrderByDescending(x=>x.extent).Select(x=>
            {
                // Close to or inside a large volume keep the map legible.
                // The slider is an upper bound even for fully overlapping sites.
                double strength=view.Depth?Clamp(.30/x.extent,.19,1):1;
                double opacity=Min(x.Paint.Opacity,Max(.12,x.Paint.Opacity*strength));
                return (x.mesh.Body,color:InkPixel(x.Paint.Color,opacity));
            }).ToArray()).ToArray();
        }

        internal bool Accumulate(byte[] depth,CancellationToken token)
        {
            int jobs=(Height+Band-1)/Band;
            Array.Clear(depth,0,Width*Height);
            return SceneWorkers.ForRows(0,jobs,SceneWorkers.Options(token,jobs,45),job=>
            {
                int y=job*Band;
                foreach(var layer in Layers)layer.mesh.Depth?.Accumulate(depth,Width,y,Min(y+Band,Height));
            });
        }

        // The optional sink records sparse integer ink, preserving the exact
        // original double-precision coverage and ordered overdraw at crossings.
        internal void Lines(int[] pixels,int top,int end,Action<int,int>? record=null)
        {
            for(int i=0;i<Layers.Length;i++)
            {
                var (paint,draft,mesh,extent)=Layers[i];
                int edge=InkPixel(paint.Color,paint.Opacity*(View.Dense?2.5:7));
                if(planShadow)
                {
                    mesh.Shadow.Fill(pixels,top,end,Tint);
                    mesh.ShadowLines.StrokeLines(pixels,Width,top,end,Shade,1.35,true);
                }
                int wire=InkPixel(paint.Color,Min(1,paint.Opacity*7)*(extent>=.8?.55:.72));
                if(!sharedGrid[i])mesh.Grid.StrokeLines(pixels,Width,top,end,draft?edge:wire,draft?1.7:1.2,draft,record);
                mesh.Boundary.StrokeLines(pixels,Width,top,end,edge,View.Dense?1.15:draft?1.7:2,draft,record);
            }
        }
    }
}
