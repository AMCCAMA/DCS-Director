using System.Resources;
using System.Windows.Media.Imaging;
using static Director.Ink;

namespace Director;

// The review atlas is baked into the executable. Loading a mission never requires the
// originating DCS installation, a browser, or access to the server's model files.
internal sealed record UnitSymbol(string Model, string Kind, string Picture, string Source)
{
    public bool Top => Kind == "air";
    public bool Fixed => Kind == "static";
}

internal static class UnitSymbols
{
    static readonly ResourceManager Art = new("Director.UnitArt", typeof(UnitSymbols).Assembly);
    static readonly Dictionary<string,UnitSymbol> Models = new(StringComparer.Ordinal);
    static readonly Dictionary<string,UnitSymbol?> Aliases = new(StringComparer.OrdinalIgnoreCase);
    internal static IEnumerable<UnitSymbol> All => Models.Values;

    static UnitSymbols()
    {
        using var input = typeof(UnitSymbols).Assembly.GetManifestResourceStream("Director.UnitArt.tsv");
        if (input == null) return;
        using var reader = new StreamReader(input);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t');
            var item = new UnitSymbol(fields[0],fields[1],"p"+fields[2],fields[3]);
            Models.Add(item.Model,item);
            AddAlias(item.Model,item);
            AddAlias(fields[4],item);
            AddAlias(fields[5],item);
        }
        // Some DCS identifiers predate the current editor names. Never use a
        // substring match: e.g. Tanker must not select a tank or a tank wagon.
        void Alias(string alias,string model)
        {
            if (Models.TryGetValue(model, out var item)) Aliases[Key(alias)] = item;
        }
        Alias("F-16C","F-16C_50");
        Alias("F-16CM Block 50","F-16C_50");
        Alias("F/A-18C Hornet","FA-18C_hornet");
        Alias("F/A-18C Lot 20","FA-18C_hornet");
        Alias("F-15EX","F15EX");
        Alias("Su-35S-AG","Su-35S");
        Alias("AH-64D Block II","AH-64D_BLK_II");
        Alias("A-10C II","A-10C_2");
        Alias("E-2D","E-2C");
        Alias("M1A2","M-1 Abrams");
        Alias("M978","M978 HEMTT Tanker");
        Alias("Arleigh Burke","USS_Arleigh_Burke_IIa");
        Alias("FA-18C","F/A-18C");
    }

    static string Key(string value) => new(value.Where(char.IsLetterOrDigit).ToArray());
    static void AddAlias(string value,UnitSymbol item)
    {
        string key = Key(value);
        if (key.Length < 2) return;
        if (Aliases.TryGetValue(key,out var previous) && previous?.Picture != item.Picture)
            Aliases[key] = null;
        else Aliases[key] = item;
    }

    internal static UnitSymbol? Find(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        if (Models.TryGetValue(model,out var item)) return item;
        return Aliases.GetValueOrDefault(Key(model));
    }

    internal static UnitSymbol Resolve(string kind,string model,string tags = "")
    {
        if (Find(model) is { } item) return item;
        // Unknown mods retain a category symbol. The actual ID remains visible in
        // the lists; no fabricated database entry or server-side type is created.
        bool Has(string tag) => tags.Contains(tag,StringComparison.OrdinalIgnoreCase);
        var fallback = kind switch
        {
            "air" or "plane" when Has("AWACS") => "E-3A",
            "air" or "plane" when Has("Tankers") => "KC-135",
            "air" or "plane" when Has("UAV") => "MQ-9 Reaper",
            "air" or "plane" when Has("Transport") => "@transport",
            "air" or "plane" => "F-16C_50",
            "helo" or "helicopter" => "Bell 206",
            "ship" when Has("Submarine") => "KILO",
            "ship" => "PERRY",
            "static" => "@static",
            _ when Has("Infantry") => "Soldier M4",
            _ when Has("Tanks") => "T-72B",
            _ when Has("SAM SR") || Has("SAM TR") || Has("EWR") => "Hawk sr",
            _ when Has("SAM LL") => "SA-11 Buk LN 9A310M1",
            _ when Has("IFV") || Has("APC") => "BTR-80",
            _ when Has("Artillery") => "M-109",
            _ => "M 818"
        };
        return Models.TryGetValue(fallback, out var generic) ? generic : CategorySymbols.Resolve(kind);
    }

    // Keep only hot images. WPF visuals retain their own references until a
    // redraw, and maps on another dispatcher use a separate bounded cache.
    [ThreadStatic] static Dictionary<string,BitmapSource>? profiles;
    [ThreadStatic] static Dictionary<(string, Color, bool),BitmapSource>? symbols;

    internal static BitmapSource Profile(UnitSymbol item)
    {
        var cache = profiles ??= new();
        if (cache.TryGetValue(item.Picture,out var image)) return image;
        if (item.Source == CategorySymbols.Source) image = CategorySymbols.Draw(item.Kind);
        else
        {
            var bytes = (byte[])Art.GetObject(item.Picture,CultureInfo.InvariantCulture)!;
            using var stream = new MemoryStream(bytes,false);
            var frame = BitmapFrame.Create(stream,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
            image = new FormatConvertedBitmap(frame,PixelFormats.Bgra32,null,0);
        }
        image.Freeze();
        if (cache.Count >= 128) cache.Remove(cache.Keys.First());
        return cache[item.Picture] = image;
    }

    internal static BitmapSource Tint(UnitSymbol item, Color color, bool rim)
    {
        var cache = symbols ??= new();
        var key = (item.Picture,color,rim);
        if (cache.TryGetValue(key,out var image)) return image;

        // Two samples per axis, with slight coverage gain for narrow rotor blades,
        // gun barrels and masts. Expand the white outline behind the actual alpha.
        var source = Profile(item);
        const int width=80, padding=5, span=width+2*padding;
        var raw = System.Buffers.ArrayPool<byte>.Shared.Rent(width*width*16);
        var result = new byte[span*span*4];
        try
        {
            source.CopyPixels(raw,width*8,0);
            for(int y=0;y<width;y++) for(int x=0;x<width;x++)
            {
                int a=(y*width*2+x)*8, b=a+width*8;
                int alpha=raw[a+3]+raw[a+7]+raw[b+3]+raw[b+7];
                if(alpha==0) continue;
                int i=((y+padding)*span+x+padding)*4;
                double shade=.69+.0021*(raw[a+1]*raw[a+3]+raw[a+5]*raw[a+7]+raw[b+1]*raw[b+3]+raw[b+5]*raw[b+7])/alpha;
                result[i]=(byte)Math.Min(255,color.B*shade);
                result[i+1]=(byte)Math.Min(255,color.G*shade);
                result[i+2]=(byte)Math.Min(255,color.R*shade);
                result[i+3]=(byte)Math.Min(255,(alpha+1)/3);
            }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(raw); }
        if(rim) AddRim(result,span);
        image=BitmapSource.Create(span,span,96,96,PixelFormats.Bgra32,null,result,span*4);
        image.Freeze();
        if(cache.Count>=768)cache.Remove(cache.Keys.First());
        return cache[key]=image;
    }

    static void AddRim(byte[] pixels,int stride)
    {
        var edge = new byte[stride*stride];
        for(int p=0;p<edge.Length;p++)
        {
            int i=p*4+3;
            if(pixels[i]==0 || (pixels[i-4]==255 && pixels[i+4]==255 && pixels[i-stride*4]==255 && pixels[i+stride*4]==255))continue;
            for(int y=-3;y<=3;y++)for(int x=-3;x<=3;x++)
            {
                if(x*x+y*y>10)continue;
                int j=p+y*stride+x;
                edge[j]=Math.Max(edge[j],pixels[i]);
            }
        }
        for(int p=0;p<edge.Length;p++)
        {
            if(edge[p]==0)continue;
            int i=p*4, a=pixels[i+3], white=(255-a)*edge[p]/255;
            if(white==0)continue;
            for(int c=i;c<i+3;c++)pixels[c]=(byte)((pixels[c]*a+white*255)/(a+white));
            pixels[i+3]=(byte)(a+white);
        }
    }

    internal static Image Thumbnail(string kind,string model,double size,string? tint=null,string tags="")
    {
        var unit=Resolve(kind,model,tags);
        var image=new Image
        {
            Source=tint==null ? Profile(unit) : Tint(unit,B(tint).Color,false),
            Width=size,Height=size,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(0,0,8,0),ToolTip=model
        };
        RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
        return image;
    }

    internal static FrameworkElement Row(string kind,string model,string text,string? tint=null)
    {
        var row=new DockPanel { LastChildFill=true,ToolTip=text };
        row.Children.Add(Thumbnail(kind,model,30,tint));
        row.Children.Add(new TextBlock{ Text=text, VerticalAlignment=VerticalAlignment.Center,TextTrimming=TextTrimming.CharacterEllipsis });
        return row;
    }
}


public sealed class UnitImageConverter : System.Windows.Data.IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture) => value switch
    {
        UnitType u => UnitSymbols.Profile(UnitSymbols.Resolve(u.Kind,u.Model,u.Attributes)),
        Unit u => UnitSymbols.Profile(UnitSymbols.Resolve("static",u.Type)),
        _ => DependencyProperty.UnsetValue
    };
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture) => throw new NotSupportedException();
}
