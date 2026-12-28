using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;

// Endpoints, bends and altitude come directly from an RN4 junction path.
// The deck width and edge markings follow the cartographic road class.
internal readonly record struct BridgeDeck(Geo A, double HeightA, Geo B, double HeightB, byte Style)
{
    internal static BridgeDeck Read(byte[] bytes,int end,byte style,(int cm,double e,double n) projection,int offset=0)
    {
        Geo Position(int i) => Nav.Unproject(BitConverter.ToDouble(bytes,offset+i*24+16),BitConverter.ToDouble(bytes,offset+i*24),projection);
        var a=Position(end-1); var b=Position(end);
        double ha=BitConverter.ToDouble(bytes,offset+(end-1)*24+8), hb=BitConverter.ToDouble(bytes,offset+end*24+8);
        if (!a.Valid || !b.Valid || !double.IsFinite(ha+hb) || Abs(ha)>12000 || Abs(hb)>12000)
            throw new InvalidDataException(Ui.T("桥梁坐标或高程无效"));
        return new(a,ha,b,hb,style);
    }
    internal Geo Center => new((A.Lat+B.Lat)/2,(A.Lon+B.Lon)/2);
    internal double Half => Style switch { 1=>1.90, 2=>3.25, 3=>6.25, _=>2.0 };
    internal bool Intersects(View view)
    {
        double edge=view.Width*.5+Half+2;
        double x=view.X(A), y=view.Y(A), u=view.X(B), v=view.Y(B);
        if (Min(x,u)>edge || Max(x,u)<-edge || Min(y,v)>edge || Max(y,v)<-edge) return false;
        double dx=u-x,dy=v-y;
        return Abs(x*dy-y*dx) <= edge*(Abs(dx)+Abs(dy)) && dx*dx+dy*dy>.01;
    }

    // A flat symbol is also needed for 2D reuse of an already cached 3D
    // sheet. Blend inside the deck only; keep river/water classifications.
    internal void Paint(View view, int n, int[] pixels)
    {
        double scale=(n-1)/view.Width;
        double x=n/2+view.X(A)*scale, y=n/2-view.Y(A)*scale;
        double u=n/2+view.X(B)*scale, v=n/2-view.Y(B)*scale;
        double length=Sqrt((u-x)*(u-x)+(v-y)*(v-y));
        if (length<.001) return;
        double dx=(u-x)/length, dy=(v-y)/length;
        double half=Max(Style switch {1=>.45,3=>1.0,_=>.75},(Half+.42)*scale);
        double lip=Max(.7,scale*.65), margin=half+lip+1;
        int x0=Max(0,(int)Floor(Min(x,u)-margin)), x1=Min(n-1,(int)Ceiling(Max(x,u)+margin));
        int y0=Max(0,(int)Floor(Min(y,v)-margin)), y1=Min(n-1,(int)Ceiling(Max(y,v)+margin));
        int baseColor=Style switch {1=>0x757974,2=>0x626a6c,3=>0x535c61,_=>0x83786b};
        int far=Style switch {1=>0xcabfa8,2=>0xdfcda4,3=>0xf0cc92,_=>0x97877b};
        for(int j=y0;j<=y1;j++) for(int i=x0;i<=x1;i++)
        {
            double along=(i-x)*dx+(j-y)*dy;
            double offset=Abs((i-x)*dy-(j-y)*dx);
            double alpha=Min(half-offset,Min(along,length-along)+lip)+.5;
            if (alpha<=0) continue;
            int color=Airfield.Mix(far,baseColor,Clamp((half-1.15)/1.75,0,1));
            if (half>2.1)
            {
                double edge=half-offset;
                color=Airfield.Mix(color,0xd2cbb5,Clamp(.6+.34*scale-Abs(edge-.38*scale),0,1));
                if (Style is 2 or 3)
                    color=Airfield.Mix(color,0xf3d289,Clamp(.5+.09*scale-Abs(offset-(Style==3?.33*scale:0)),0,1));
                if (Style==RoadNetwork.Rail)
                    color=Airfield.Mix(color,0x373b40,Clamp(.5+.07*scale-Abs(offset-.74*scale),0,1));
            }
            int k=j*n+i;
            pixels[k]=Airfield.Mix(pixels[k],color,Min(1,alpha));
        }
    }

    // Build a handful of shared opaque batches once per sheet. The same
    // batches stay attached to the moving and the fully refined terrain.
    internal static Model3DGroup Build(View view,List<BridgeDeck> spans)
    {
        int[] colors=[0x6d767b,0x414a51,0xc6c1ad,0xf1c975,0x8a8071];
        var parts=colors.Select(_=>new MeshGeometry3D()).ToArray();
        foreach(var s in spans)
        {
            var a=new Point3D(view.X(s.A),view.Y(s.A),s.HeightA+.12);
            var b=new Point3D(view.X(s.B),view.Y(s.B),s.HeightB+.12);
            var tangent=new Vector3D(b.X-a.X,b.Y-a.Y,0);
            tangent.Normalize();
            var across=new Vector3D(-tangent.Y,tangent.X,0);
            a-=tangent*.65; b+=tangent*.65;
            double h=s.Half, edge=h+.42;
            void Band(int part,double u,double z,double v,double w)
            {
                var m=parts[part];
                var p=across*u+new Vector3D(0,0,z); var q=across*v+new Vector3D(0,0,w);
                int k=m.Positions.Count;
                m.Positions.Add(a+p); m.Positions.Add(b+p); m.Positions.Add(b+q); m.Positions.Add(a+q);
                var idx=m.TriangleIndices;
                idx.Add(k); idx.Add(k+1); idx.Add(k+2); idx.Add(k); idx.Add(k+2); idx.Add(k+3);
            }
            Band(s.Style==RoadNetwork.Rail?4:0,-h,0,h,0);
            Band(1,-edge,-1,-edge,.21); Band(1,edge,.21,edge,-1);
            Band(2,-edge,.21,-h,.21); Band(2,h,.21,edge,.21);
            Band(1,-h,.21,-h,0); Band(1,h,0,h,.21);
            if(s.Style==2) Band(3,-.085,.035,.085,.035);
            if(s.Style is 3 or RoadNetwork.Rail)
            {
                double d=s.Style==3?.33:.74;
                int color=s.Style==3?3:1;
                Band(color,-d-.075,.035,-d+.075,.035); Band(color,d-.075,.035,d+.075,.035);
            }
        }
        var group=new Model3DGroup();
        for(int i=0;i<parts.Length;i++)
        {
            if(parts[i].Positions.Count==0) continue;
            int c=colors[i];
            var material=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb((byte)(c>>16),(byte)(c>>8),(byte)c)));
            group.Children.Add(new GeometryModel3D(parts[i],material){BackMaterial=material});
        }
        group.Freeze();
        return group;
    }
}
