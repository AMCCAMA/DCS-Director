using System.Text;
namespace Director;

// Keep the source text for unedited Lua values, including key types, comments,
// resource references and script strings. Only mission synchronization tracks spans.
internal sealed class LuaSource(int start)
{
    internal readonly record struct Field(string Key,int Start,int From,int To,int End,object? Original,bool Implicit);
    internal readonly List<Field> Fields=[];
    public int Start=>start;
    public int End;

    static string Quote(string text)
    {
        var s=new StringBuilder("\"");
        foreach(char ch in text)
        {
            if(ch is '"' or '\\')s.Append('\\').Append(ch);
            else if(ch<' ' || ch==127)s.Append('\\').Append(((int)ch).ToString("D3",CultureInfo.InvariantCulture));
            else s.Append(ch);
        }
        return s.Append('"').ToString();
    }
    static string Key(string k)=>int.TryParse(k,NumberStyles.None,CultureInfo.InvariantCulture,out _)?k:Quote(k);
    static bool Same(object? a,object? b)=>a is Table t && b is Table u
        ? t.Count==u.Count && t.All(p=>u.TryGetValue(p.Key,out var v)&&Same(p.Value,v))
        : Equals(a,b);

    public static string Rewrite(string text,Table root)
    {
        var s=new StringBuilder(text.Length);
        void Copy(int a,int b)=>s.Append(text,a,b-a);
        void Add(string key,object? value)
        {
            s.Append('[').Append(Key(key)).Append("] = ");
            Write(value);
            s.Append(", ");
        }
        void Write(object? value)
        {
            switch(value)
            {
                case Table t: WriteTable(t); break;
                case string v: s.Append(Quote(v));break;
                case double n when double.IsFinite(n):s.Append(n.ToString("R",CultureInfo.InvariantCulture));break;
                case bool flag:s.Append(flag?"true":"false");break;
                case null:s.Append("nil");break;
                default:throw new InvalidDataException(Ui.T("不支持的任务字段"));
            }
        }
        void WriteTable(Table t)
        {
            if(t.Source is not {} source)
            {
                s.Append("{ ");
                foreach(var pair in t)Add(pair.Key,pair.Value);
                s.Append('}');
                return;
            }
            int at=source.Start+1;
            s.Append('{');
            var fields=source.Fields;
            bool removed=fields.Any(f=>!t.ContainsKey(f.Key));
            if(removed || fields.Count!=t.Count)
            {
                var existing=fields.Select(f=>f.Key).ToHashSet();
                foreach(var pair in t)if(!existing.Contains(pair.Key))Add(pair.Key,pair.Value);
            }
            foreach(var field in fields)
            {
                if(!t.TryGetValue(field.Key,out var current))
                {
                    Copy(at,field.Start);at=field.End;continue;
                }
                if(removed && field.Implicit)
                {
                    Copy(at,field.Start);s.Append('[').Append(Key(field.Key)).Append("] = ");at=field.Start;
                }
                if(current is not Table && Equals(current,field.Original))continue;
                Copy(at,field.From);
                Write(current);
                at=field.To;
            }
            Copy(at,source.End);
        }
        Copy(0,root.Source!.Start);
        Write(root);
        Copy(root.Source.End,text.Length);
        string result=s.ToString();
        if(!Same(root,new LuaData(result).Read("mission")))
            throw new InvalidDataException(Ui.T("任务表回读校验失败，已取消写入"));
        return result;
    }
}
