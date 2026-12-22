using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static SaveDrop.EmbarkSave;

namespace SaveDrop;

// BackupKeybinds.json содержит отклонения от стандартных назначений.
// Имена и состав профилей агентов остаются на целевом ПК.
static class ValorantKeys
{
    private static readonly string[] Modifiers = ["shift", "ctrl", "alt", "cmd"];
    private static readonly Regex ActionId = new(@"\Aaction/[A-Za-z0-9_]{1,70}/[01]\z");
    private static readonly Regex AxisId = new(@"\Aaxis/[A-Za-z0-9_]{1,70}/[01]/-?1\z");
    private static readonly Regex ActionValue = new(@"\A([A-Za-z0-9_]+)/[01]{4}/(None|Tap|Hold|Toggle|DoubleTap)\z");
    private static readonly Regex Pad = new("gamepad|controller|joystick|dpad|xbox|dualshock|dualsense", RegexOptions.IgnoreCase);

    private static bool Valid(string id, string value)
    {
        if (Pad.IsMatch(id)) return false;
        if (AxisId.IsMatch(id)) return PortableSettings.UnrealButton.IsMatch(value);
        var match = ActionValue.Match(value);
        return ActionId.IsMatch(id) && match.Success && PortableSettings.UnrealButton.IsMatch(match.Groups[1].Value);
    }

    public static void Validate(Dictionary<string, string> fields)
    {
        if (fields.Count == 0) return;
        Check(fields.Count <= 1025 && fields.TryGetValue("layout", out var version) &&
              Regex.IsMatch(version, @"\A[0-9]{1,5}/(full|merge)\z"));
        foreach (var (id, value) in fields)
            if (id != "layout") Check(Valid(id, value));
    }

    private static string? Text(JsonObject item, string key) =>
        item[key] is JsonValue v && v.TryGetValue<string>(out string? text) ? text : null;

    private static string? Id(JsonObject item, bool axis)
    {
        if (item["bindIndex"] is not JsonValue v || !v.TryGetValue<int>(out int slot) || slot is not (0 or 1) ||
            Text(item, "characterName") is not (null or "None")) return null;
        string? name = Text(item, "name");
        if (name == null || !Regex.IsMatch(name, @"\A[A-Za-z0-9_]{1,70}\z")) return null;
        if (!axis) return $"action/{name}/{slot}";
        if (item["scale"] is not JsonValue scale || !scale.TryGetValue<double>(out var n) || n is not (1 or -1)) return null;
        return $"axis/{name}/{slot}/{(n < 0 ? "-1" : "1")}";
    }

    private static string? Value(JsonObject item, bool axis)
    {
        string? key = Text(item, "key");
        if (axis) return key;
        if (item.Count != 9 || Text(item, "characterName") != "None") return null;
        string bits = "";
        foreach (string flag in Modifiers)
        {
            if (item[flag] is not JsonValue v || !v.TryGetValue<bool>(out bool enabled)) return null;
            bits += enabled ? '1' : '0';
        }
        return $"{key}/{bits}/{Text(item, "tapHoldType")}";
    }

    private static void SetAction(JsonObject item, string value)
    {
        var parts = value.Split('/');
        item["key"] = parts[0];
        for (int i = 0; i < Modifiers.Length; i++) item[Modifiers[i]] = parts[1][i] == '1';
        item["tapHoldType"] = parts[2];
    }

    public static byte[] Process(byte[] input, Dictionary<string, string> fields, bool importing, out int applied)
    {
        applied = 0;
        bool bom = input.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        var root = JsonNode.Parse(input.AsSpan(bom ? 3 : 0), documentOptions: new JsonDocumentOptions
            { AllowDuplicateProperties = false, MaxDepth = 32 }) as JsonObject ?? throw new InvalidDataException();
        if (root["settingsVersion"] is not JsonValue v || !v.TryGetValue<int>(out int version) ||
            version is < 0 or > 99999) throw new InvalidDataException();
        JsonArray? List(string key) => !root.ContainsKey(key) ? null :
            root[key] as JsonArray ?? throw new InvalidDataException();
        var actions = List("actionMappings");
        var axes = List("axisMappings");
        Check((actions != null || axes != null) && (actions?.Count ?? 0) + (axes?.Count ?? 0) <= 2048);

        var pending = new Dictionary<string, string>(fields);
        if (importing)
        {
            Validate(fields);
            if (!pending.Remove("layout", out var layout) || !layout.StartsWith(version + "/", StringComparison.Ordinal))
                return input;
            applied++;
        }
        bool complete = actions != null, changed = false;
        foreach (bool axis in new[] { false, true })
        {
            var list = axis ? axes : actions;
            if (list == null) continue;
            // Не выбираем произвольно одно из нескольких назначений на один слот.
            var duplicates = list.OfType<JsonObject>().Select(row => Id(row, axis))
                .Where(id => id != null).GroupBy(id => id).Where(g => g.Count() > 1)
                .Select(g => g.Key).ToHashSet();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i] is not JsonObject row) throw new InvalidDataException();
                string? id = Id(row, axis);
                string? old = Value(row, axis);
                if (id == null || duplicates.Contains(id) || old == null || !Valid(id, old))
                {
                    if (id != null) pending.Remove(id);
                    if (!axis) complete = false;
                    continue;
                }
                if (!importing) { fields.Add(id, old); continue; }
                if (pending.Remove(id, out string? next))
                {
                    applied++;
                    if (next == old) continue;
                    if (axis) row["key"] = next;
                    else SetAction(row, next);
                    changed = true;
                }
                else if (!axis && fields["layout"] == version + "/full")
                {
                    list.RemoveAt(i);
                    changed = true;
                }
            }
        }
        if (!importing) fields.Add("layout", version + (complete ? "/full" : "/merge"));
        foreach (var (id, value) in pending)
        {
            if (actions == null || !ActionId.IsMatch(id)) continue;
            var parts = id.Split('/');
            var row = new JsonObject { ["name"] = parts[1], ["characterName"] = "None", ["bindIndex"] = int.Parse(parts[2]) };
            SetAction(row, value);
            actions.Add(row);
            applied++;
            changed = true;
        }
        if (!changed) return input;
        byte[] output = JsonSerializer.SerializeToUtf8Bytes(root, new JsonSerializerOptions
            { WriteIndented = true, IndentCharacter = '\t', IndentSize = 1, NewLine = "\r\n" });
        return bom ? [.. Encoding.UTF8.Preamble, .. output] : output;
    }
}
