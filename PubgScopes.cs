using System.Text.RegularExpressions;
using static SaveDrop.EmbarkSave;

namespace SaveDrop;

// У прицела есть два связанных числа: значение ползунка и рассчитанная игрой чувствительность.
// В ZIP они передаются вместе, независимо от варианта INI и порядка прицелов.
static class PubgScopes
{
    internal const string Prefix = "pubg/scope/";
    private const string Scope = @"Scoping(?:Magnified)?|Scope(?:2|3|4|6|8|15)X";
    private const string Slider = @"(?:[0-9]{1,2}(?:\.[0-9]{1,12})?|100(?:\.0{1,12})?)";
    private const string Converted = @"(?:0(?:\.[0-9]{1,12})?|1(?:\.0{1,12})?)";
    private static readonly Regex Name = new(@"\A(?:" + Scope + @")\z");
    private static readonly Regex Pair = new(@"\A" + Slider + "," + Converted + @"\z");
    private static readonly Regex Mouse = new(@"\(\s*Mouse\s*,\s*\(\s*Array\s*=\s*");
    private static readonly Regex Map = new(@"(?:^|[,(])\s*SensitiveMap\s*=\s*");
    private static readonly Regex OldList = new(@"(?:^|[,(])\s*MouseSensitiveList\s*=\s*");
    private static readonly Regex Entry = new("""\(\s*(?<type>(?:Mouse)?)SensitiveName\s*=\s*"(?<name>[A-Za-z0-9_]+)"\s*,\s*\k<type>Sensitivity\s*=\s*(?<slider>[\d.]+)\s*,\s*LastConverted\k<type>Sensitivity\s*=\s*(?<converted>[\d.]+)\s*\)""");

    internal static void Validate(Dictionary<string, string> options)
    {
        foreach (var (key, value) in options)
            if (key.StartsWith(Prefix, StringComparison.Ordinal))
                Check(Name.IsMatch(key[Prefix.Length..]) && Pair.IsMatch(value));
    }

    private static int End(string text, int start)
    {
        if (start >= text.Length || text[start] != '(') return start;
        int depth = 0;
        for (int i = start; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            if (text[i] == ')' && --depth == 0) return i + 1;
        }
        throw new System.IO.InvalidDataException();
    }

    private static string Append(string list, string entry) =>
        list.Length == 0 || list[1..^1].Trim().Length == 0 ? "(" + entry + ")" : list[..^1] + "," + entry + ")";

    public static string Process(string text, Dictionary<string, string> options, bool importing, out int applied)
    {
        applied = 0;
        var pending = options.Where(p => p.Key.StartsWith(Prefix, StringComparison.Ordinal))
            .ToDictionary(p => p.Key[Prefix.Length..], p => p.Value);
        if (importing && pending.Count == 0) return text;

        var map = Map.Match(text);
        var legacy = OldList.Match(text);
        if (!map.Success && !legacy.Success) return text;
        int mapStart = map.Index + map.Length;
        int mapEnd = map.Success ? End(text, mapStart) : mapStart;
        var mouse = Mouse.Match(text, mapStart, mapEnd - mapStart);
        int oldStart = legacy.Index + legacy.Length;
        bool old = !mouse.Success && legacy.Success && (!map.Success || End(text, oldStart) > oldStart + 2);
        int start = old ? oldStart : mouse.Success ? mouse.Index + mouse.Length : mapStart;
        int end = End(text, start);
        string list = old || mouse.Success ? text[start..end] : "";
        string type = old ? "Mouse" : "";
        // Перезапись только одной из нескольких записей прицела неоднозначна.
        var counts = Entry.Matches(list).CountBy(m => m.Groups["name"].Value, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(StringComparer.OrdinalIgnoreCase);
        int matched = 0;
        string updated = Entry.Replace(list, m =>
        {
            string name = m.Groups["name"].Value;
            if (!Name.IsMatch(name) || m.Groups["type"].Value != type) return m.Value;
            var slider = m.Groups["slider"];
            var converted = m.Groups["converted"];
            string pair = slider.Value + "," + converted.Value;
            if (counts[name] != 1 || !Pair.IsMatch(pair)) return m.Value;
            if (!importing) { options.TryAdd(Prefix + name, pair); return m.Value; }
            if (!pending.Remove(name, out string? next)) return m.Value;
            matched++;
            if (pair == next) return m.Value;
            var values = next.Split(',');
            return m.Value[..(slider.Index - m.Index)] + values[0] +
                m.Value[(slider.Index + slider.Length - m.Index)..(converted.Index - m.Index)] +
                values[1] + m.Value[(converted.Index + converted.Length - m.Index)..];
        });
        if (!importing) return text;
        applied = matched;
        foreach (var (name, pair) in pending)
        {
            // Не создаём дубль поверх записи другой версии, которую не удалось прочитать.
            if (list.Contains("\"" + name + "\"", StringComparison.OrdinalIgnoreCase)) continue;
            var values = pair.Split(',');
            updated = Append(updated, $"({type}SensitiveName=\"{name}\",{type}Sensitivity={values[0]},LastConverted{type}Sensitivity={values[1]})");
            applied++;
        }
        if (list == updated) return text;
        if (!old && !mouse.Success)
            updated = Append(text[mapStart..mapEnd], "(Mouse, (Array=" + updated + "))");
        return text[..start] + updated + text[end..];
    }
}
