namespace Director;

internal sealed record InFlightWeapon(int Id,string Kind,string Side,string Model,Geo At,double Height,
    double MetresPerSecond,Geo Direction,double Climb);
internal sealed record WeaponFrame(string Session,double Time,Dictionary<int,InFlightWeapon> Items)
{
    internal static WeaponFrame? Parse(string raw,string session)
    {
        var lines=raw.Split('\n');
        var header=lines[0].TrimEnd('\r').Split('\t');
        if(header.Length!=2 || header[0]!=session)return null;
        if(header[1]=="-")return new(session,0,[]);
        static bool Number(string s,out double x) => double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out x) && double.IsFinite(x);
        if(!Number(header[1],out var time) || time<0)return null;
        var frame=new WeaponFrame(session,time,[]);
        foreach(var line in lines.Skip(1))
        {
            var a=line.TrimEnd('\r').Split('\t');
            if(a.Length!=12 || a[0]!="W" || !int.TryParse(a[1],out int id) || id<1 ||
                a[2] is not ("missile" or "rocket" or "bomb") || !Number(a[5],out var lat) || !Number(a[6],out var lon) ||
                !Number(a[7],out var height) || !Number(a[8],out var speed) || speed<0 ||
                !Number(a[9],out var y) || !Number(a[10],out var x) || !Number(a[11],out var climb)) continue;
            var point=new Geo(lat,lon);
            var ahead=new Geo(y,x);
            if(point.Valid && ahead.Valid)frame.Items[id]=new(id,a[2],a[3],a[4],point,height,speed,ahead,climb);
        }
        return frame;
    }
}

public sealed partial class Server
{
    DateTime weaponStamp;
    WeaponFrame? weaponFrame;
    internal WeaponFrame? ReadWeapons()
    {
        if(Current is not {WeaponFeed:true} state)return weaponFrame=null;
        if(link != null) return link.Weapons;
        if(weaponFrame?.Session!=state.Session)weaponFrame=null;
        // The hook publishes through an atomic rename. Retain the previous sample
        // during the brief gap, but never keep showing a stalled feed as live.
        try
        {
            var file=FileAt("weapons");
            var stamp=File.GetLastWriteTimeUtc(file);
            if(stamp.Year>=2000 && (weaponFrame==null || stamp!=weaponStamp))
            {
                var raw=ReadShared(file);
                var next=WeaponFrame.Parse(raw,state.Session);
                if(next!=null)
                {
                    localWeapons=raw;
                    Sharing?.Weapons(raw);
                    weaponStamp=stamp;
                    weaponFrame=next;
                }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
        if(!state.Paused && weaponFrame?.Items.Count>0 && (DateTime.UtcNow-weaponStamp).TotalSeconds>2)
            weaponFrame=new(state.Session,0,[]);
        return weaponFrame;
    }
}
