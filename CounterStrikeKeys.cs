using System.Text.RegularExpressions;
using static SaveDrop.EmbarkSave;

namespace SaveDrop;

// В слоте CS2 хранятся отклонения от стандартной раскладки. Пустой config допустим.
// Значение bind выполняется как консольная команда, поэтому разрешены только известные действия.
static class CounterStrikeKeys
{
    private static readonly Regex Button = new(@"\A(?:[a-z0-9]|[.,/'\[\]\\=\x60;-]|F(?:[1-9]|1[0-9]|2[0-4])|scancode[0-9]{1,3}|MOUSE[1-5]|MWHEELUP|MWHEELDOWN|KP_(?:[0-9]|PLUS|MINUS|MULTIPLY|DIVIDE|ENTER|DECIMAL|DEL|INS|SLASH|HOME|END|PGUP|PGDN|(?:UP|DOWN|LEFT|RIGHT)ARROW)|[LR]?(?:SHIFT|ALT|CTRL|WIN)|TAB|SPACE|CAPSLOCK|ESCAPE|ENTER|INS|DEL|BACKSPACE|END|HOME|PGUP|PGDN|PAUSE|NUMLOCK|SCROLLLOCK|SEMICOLON|(?:UP|DOWN|LEFT|RIGHT)ARROW)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HashSet<string> Actions = new(StringComparer.OrdinalIgnoreCase)
    {
        "<unbound>", "+forward", "+back", "+left", "+right", "+moveleft", "+moveright", "+turnleft",
        "+turnright", "+sprint", "+speed", "+jump", "+duck", "+use", "+reload", "+attack", "+attack2",
        "+lookatweapon", "+showscores", "+score", "+voicerecord", "+radialradio", "+radialradio2",
        "+radialradio3", "+spray_menu", "+cl_show_team_equipment", "+quickinv", "+zoom",
        "drop", "invnext", "invprev", "lastinv", "switchhands", "switchhandsleft", "switchhandsright",
        "invnextgun", "invnextnongrenade", "player_ping", "radio", "radio1", "radio2", "radio3",
        "messagemode", "messagemode2", "teammenu", "buymenu", "autobuy", "rebuy",
        "toggleconsole", "togglemenu", "cancelselect", "escape", "callvote", "vote option1", "vote option2",
        "slot0", "slot1", "slot2", "slot3", "slot4", "slot5", "slot6", "slot7", "slot8", "slot9",
        "slot10", "slot11", "slot12", "slot13", "slot14", "slot15", "slot16", "slot17", "slot18", "slot19"
    };
    // Скобки внутри строки (например, в команде чата) не закрывают секцию.
    private static readonly Regex File = new("""\A\s*"config"\s*\{(?:\s*"bindings"\s*\{(?<body>(?>[^{}"]+|"(?:\\.|[^"\\])*")*)\})?\s*\}\s*\z""");
    private static readonly Regex Binding = new("""^\s*"((?:\\.|[^"\\])+)"\s*"((?:\\.|[^"\\])*)"\s*$""");

    public static void Validate(Dictionary<string, string> fields)
    {
        if (fields.Count == 0) return;
        Check(fields.Count <= 513 && fields.GetValueOrDefault("layout") is "full" or "merge");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, action) in fields)
            if (key != "layout")
                Check(Button.IsMatch(key) && seen.Add(key) && Actions.Contains(action));
    }

    public static byte[] Process(byte[] input, Dictionary<string, string> fields, bool importing, out int applied)
    {
        applied = 0;
        var source = new SettingsText(input);
        string text = source.Text;
        var match = File.Match(text);
        Check(match.Success);
        var body = match.Groups["body"];
        string nl = text.Contains("\r\n") ? "\r\n" : "\n";
        string[] lines = body.Value.Replace("\r\n", "\n").Split('\n');
        var editable = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal)) continue;
            var pair = Binding.Match(line);
            Check(pair.Success);
            string key = pair.Groups[1].Value.Replace(@"\\", @"\"), action = pair.Groups[2].Value;
            if (!Button.IsMatch(key)) continue;
            if (reserved.Contains(key)) continue;
            if (editable.Remove(key) || !Actions.Contains(action))
            {
                local.Remove(key);
                reserved.Add(key);
                continue;
            }
            editable.Add(key, i);
            local.Add(key, action);
        }

        if (!importing)
        {
            fields.Add("layout", reserved.Count == 0 ? "full" : "merge");
            foreach (var pair in local) fields.Add(pair.Key, pair.Value);
            return input;
        }
        Validate(fields);
        if (fields.Count == 0) return input;
        var pending = new Dictionary<string, string>(fields, StringComparer.OrdinalIgnoreCase);
        pending.Remove("layout");
        foreach (string key in reserved) pending.Remove(key);
        applied = pending.Count + 1;
        string Line(string key, string action) => "\t\t\"" + key.Replace(@"\", @"\\") + "\"\t\t\"" + action + "\"";
        bool changed = false;
        foreach (var (key, row) in editable)
        {
            if (pending.Remove(key, out string? next))
            {
                if (next == local[key]) continue;
                lines[row] = Line(key, next);
            }
            else if (fields["layout"] == "full") lines[row] = "";
            else continue;
            changed = true;
        }
        if (!changed && pending.Count == 0) return input;
        var entries = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Concat(pending.Select(p => Line(p.Key, p.Value)));
        string updated = nl + string.Join(nl, entries) + nl + "\t";
        string result = body.Success ? text[..body.Index] + updated + text[(body.Index + body.Length)..]
            : "\"config\"" + nl + "{" + nl + "\t\"bindings\"" + nl + "\t{" + updated + "}" + nl + "}" + nl;
        return source.Encode(result);
    }
}
