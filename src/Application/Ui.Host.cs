using System.Text.RegularExpressions;

namespace Director;

internal static partial class Ui
{
    // Existing hooks return localized status fields, sometimes with a group name.
    // Never translate an entire snapshot or a spawn receipt used for identity.
    internal static string HostText(string value)
    {
        if (!English || value.Length == 0) return value;
        if (EnglishText.TryGetValue(value, out var text)) return text;
        if (value.StartsWith("已向 ", StringComparison.Ordinal))
        {
            int end = value.LastIndexOf(" 发送消息 · ", StringComparison.Ordinal);
            return end > 3 && end + " 发送消息 · ".Length < value.Length - 2 && value.EndsWith(" 秒", StringComparison.Ordinal)
                ? $"Sent to {value[3..end]} · {value[(end + " 发送消息 · ".Length)..^2]} sec" : value;
        }
        if (value.StartsWith("已开始照射 ", StringComparison.Ordinal) || value.StartsWith("已停止照射 ", StringComparison.Ordinal))
            return T(value[.."已开始照射 ".Length]) + value["已开始照射 ".Length..];
        if (value.StartsWith("第 ", StringComparison.Ordinal))
            return Regex.Replace(value, "^第 ([0-9]+) 个目标已离场或已失活，请重新选择$", "Target $1 is gone or inactive. Select again.");
        if (value.StartsWith("挂点 ", StringComparison.Ordinal))
            return Regex.Replace(value, "^挂点 ([0-9]+) 与 ([0-9]+) 搭配不合法$", "Stations $1 and $2 are incompatible");
        if (value.StartsWith("超过最大内油 ", StringComparison.Ordinal))
            return "Maximum fuel exceeded " + value["超过最大内油 ".Length..];
        if (value.StartsWith("已触发 ", StringComparison.Ordinal))
            return Regex.Replace(value, "^已触发 ([0-9]+) 处爆炸 · 威力 1500$", "Detonated $1 targets · Power 1500");
        if (value.StartsWith("已投放烟柱 · ", StringComparison.Ordinal))
            return Regex.Replace(value, "^已投放烟柱 · ([0-9]+) 秒$", "Smoke deployed · $1 sec");
        if (!value.Contains(" · ", StringComparison.Ordinal)) return value;
        return string.Join(" · ", value.Split(" · ").Select(status =>
        {
            if (status.StartsWith("编组已开火 ", StringComparison.Ordinal))
                return Regex.Replace(status, "^编组已开火 ([0-9]+) 次$", "Shots fired $1");
            return T(status);
        }));
    }
}
