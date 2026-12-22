using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace SaveDrop;

// Only the GVAS layouts observed in the two games. Unknown layouts fail before any writes.
static class EmbarkSave
{
    private const string Prefix = "GameplayOption.";
    private static readonly HashSet<string> Options = new("""
        Controls.MouseSensitivity Controls.MouseZoomSensitivity Controls.MouseScopedZoomSensitivity
        Controls.Mouse.FocalLengthSensitivityScaling Controls.Mouse.Smoothing Controls.InvertY
        Controls.AutoSprint Controls.AutoSprintTriggerDelay Controls.AutoSprintThreshold
        Accessibility.SensitivityXAxis Accessibility.SensitivityYAxis Accessibility.ZoomSensitivity
        Accessibility.ScopedZoomSensitivity Accessibility.InvertXAxis Accessibility.InvertYAxis
        Accessibility.ColorblindMode Accessibility.FontSize.PC Accessibility.InvertFlashColor
        Accessibility.InvertedFlashbang Audio.MasterVolume Audio.MusicVolume Audio.SFXVolume
        Audio.DialogueVolume Audio.NightMode Audio.Subtitles Audio.SubtitlesSize Audio.SubtitlesOpacity
        Audio.VoiceChat.Volume Audio.VoiceChat.Enabled Audio.VoiceChat.Mode Audio.VoiceChat.Channel
        Audio.VoiceChat.ProximityVoipVolume Audio.VoiceChat.ProximityVoipMode Audio.VoiceChat.NoiseSuppression
        Audio.VoiceChat.AutoGainControl.Enabled Audio.MuteWhenInBackGround Audio.DialogueInWorldVolume
        Audio.MusicInGame Audio.OutputMode Audio.DynamicCommentary Gameplay.HUDEnabled
        Gameplay.HUDVisibilityMode Gameplay.HUDEdgePosition Gameplay.DamageNumbersEnabled
        Gameplay.ShowReloadProgress Gameplay.ShowDamageDirection Gameplay.ShowInputHints EnableHints
        Gameplay.ShowPickupInputHints Gameplay.PlayerMarkerTagSize Gameplay.TrackingVerbosity
        Gameplay.DistinctFriendColor Gameplay.UseEnemySquadColors Display.HudScale
        Display.WorldIconScale Display.HudAspectRatio Display.UIAspectRatio
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static readonly string[] Groups =
        ["Crosshair.", "Accessibility.Crosshair.", "Sights.", "Gameplay.Interface.", "Gameplay.TextChat.", "Audio.Music."];

    private static bool IsGraphics(string key) =>
        key is "Camera.FOV" or "Graphics.FieldOfView" or "Gameplay.Interface.LungeFieldOfView";

    public static bool Allowed(string key, string value) =>
        (Options.Contains(key) || IsGraphics(key) || Groups.Any(group => key.StartsWith(group, StringComparison.Ordinal)))
        && !key.Contains("Gamepad", StringComparison.OrdinalIgnoreCase)
        && !key.Contains("Controller", StringComparison.OrdinalIgnoreCase)
        && Regex.IsMatch(key, @"\A[A-Za-z0-9._]{1,140}\z")
        && Regex.IsMatch(value, @"\A[A-Za-z0-9._:+-]{1,120}\z");

    public static void Check(bool valid)
    {
        if (!valid)
            throw new InvalidDataException("Формат настроек не поддерживается или файл повреждён.");
    }

    internal static string ReadString(BinaryReader reader)
    {
        int length = reader.ReadInt32();
        if (length == 0) return "";
        Check(length is > -32768 and < 65536);
        int size = length < 0 ? -2 * length : length;
        byte[] bytes = reader.ReadBytes(size);
        Check(bytes.Length == size && bytes[^1] == 0);
        if (length < 0)
        {
            Check(bytes[^2] == 0);
            return Encoding.Unicode.GetString(bytes, 0, size - 2);
        }
        return Encoding.Latin1.GetString(bytes, 0, size - 1);
    }

    private static int Header(BinaryReader r, Game game, string className)
    {
        Check(r.ReadUInt32() == 0x53415647 && r.ReadInt32() == 3); // GVAS
        r.BaseStream.Position = 12;
        int packageVersion = r.ReadInt32();
        r.BaseStream.Position = 26;
        Check(ReadString(r).StartsWith(game.Branch, StringComparison.Ordinal) && r.ReadInt32() == 3);
        int versions = r.ReadInt32();
        Check(versions is >= 0 and <= 1024);
        r.BaseStream.Position += versions * 20L;
        Check(ReadString(r) == className);
        return packageVersion;
    }

    internal static void Tag(BinaryReader r, string name, string type, int children = 0)
    {
        Check(ReadString(r) == name && ReadString(r) == type && r.ReadInt32() == children);
    }

    // THE FINALS 11.03 stores size and array index before the child types.
    // New tags store the type tree first, then the payload size.
    private static (int Offset, int Size) OptionTag(BinaryReader r, bool legacy,
        string type, params string[] children)
    {
        Check(ReadString(r) == type);
        int offset, size;
        if (legacy)
        {
            offset = (int)r.BaseStream.Position;
            size = r.ReadInt32();
            Check(r.ReadInt32() == 0);
            foreach (string child in children) Check(ReadString(r) == child);
        }
        else
        {
            Check(r.ReadInt32() == children.Length);
            foreach (string child in children) Check(ReadString(r) == child && r.ReadInt32() == 0);
            offset = (int)r.BaseStream.Position;
            size = r.ReadInt32();
        }
        Check(r.ReadByte() == 0 && size >= 0 && size <= r.BaseStream.Length - r.BaseStream.Position);
        return (offset, size);
    }

    // Only the value bytes and MapProperty size change. Keep the local header,
    // unrelated entries (including gamepad), order and AdditionalData byte for byte.
    public static byte[] OptionsFile(Game game, byte[] input, Dictionary<string, string> values,
                                     bool importing, bool keepGraphics = false) =>
        OptionsFile(game, input, values, importing, keepGraphics, out _);

    public static byte[] OptionsFile(Game game, byte[] input, Dictionary<string, string> values,
                                     bool importing, bool keepGraphics, out int skipped)
    {
        using var r = new BinaryReader(new MemoryStream(input));
        try { return ProcessOptions(r, game, input, values, importing, keepGraphics, out skipped); }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            // Report the byte offset without logging the file or any player values.
            ex.Data["OptionsCode"] = $"SAV-{input.Length}-{r.BaseStream.Position}";
            throw;
        }
    }

    private static byte[] ProcessOptions(BinaryReader r, Game game, byte[] input,
        Dictionary<string, string> values, bool importing, bool keepGraphics, out int skipped)
    {
        int packageVersion = Header(r, game, "/Script/EmbarkOptionSystem.EmbarkOptionSaveGameV1");
        bool legacy = game.Id == "finals" && packageVersion == 1009;
        if (!legacy) Check(r.ReadByte() == 0);
        Check(ReadString(r) == "Version" && OptionTag(r, legacy, "IntProperty").Size == 4 && r.ReadInt32() == 8);
        Check(ReadString(r) == "Properties");
        var (sizeOffset, size) = OptionTag(r, legacy, "MapProperty", "NameProperty", "StrProperty");
        long mapEnd = r.BaseStream.Position + size;
        Check(size > 8 && r.ReadInt32() == 0);
        int count = r.ReadInt32();
        Check(count is > 0 and <= 4096);

        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output);
        int copied = 0;
        var seen = new HashSet<string>();
        for (int i = 0; i < count; i++)
        {
            string name = ReadString(r);
            Check(name.StartsWith(Prefix, StringComparison.Ordinal) && seen.Add(name));
            string key = name[Prefix.Length..];
            int start = (int)r.BaseStream.Position;
            string current = ReadString(r);
            if (!importing)
            {
                if (Allowed(key, current)) values.Add(key, current);
            }
            else if ((!keepGraphics || !IsGraphics(key)) && values.TryGetValue(key, out var next) && current != next)
            {
                Check(Allowed(key, next));
                writer.Write(input, copied, start - copied);
                writer.Write(next.Length + 1);
                writer.Write(Encoding.ASCII.GetBytes(next));
                writer.Write((byte)0);
                copied = (int)r.BaseStream.Position;
            }
        }
        Check(r.BaseStream.Position == mapEnd);
        // Some profiles end directly after Properties. Never synthesize or copy
        // AdditionalData from the source PC, and still require an intact terminator.
        string field = ReadString(r);
        if (field == "AdditionalData")
        {
            int extraSize = OptionTag(r, legacy, "ArrayProperty", "ByteProperty").Size;
            Check(extraSize >= 4 && r.ReadInt32() == extraSize - 4);
            r.BaseStream.Position += extraSize - 4;
            field = ReadString(r);
        }
        Check(field == "None" && r.ReadInt32() == 0 && r.BaseStream.Position == input.Length);
        skipped = 0;
        if (importing)
        {
            Check(seen.Contains(Prefix + game.SensitivityKey) && seen.Contains(Prefix + "Audio.MasterVolume"));
            skipped = values.Keys.Count(k => !(keepGraphics && IsGraphics(k)) && !seen.Contains(Prefix + k));
        }
        if (copied == 0) return input;
        writer.Write(input, copied, input.Length - copied);
        output.Position = sizeOffset;
        writer.Write(checked(size + (int)output.Length - input.Length));
        return output.ToArray();
    }

    private static string Name(BinaryReader r, string field)
    {
        Tag(r, field, "NameProperty");
        int length = r.ReadInt32();
        Check(r.ReadByte() == 0);
        long start = r.BaseStream.Position;
        string name = ReadString(r);
        Check(r.BaseStream.Position == start + length && name.Length is > 0 and <= 1024 && !name.Any(char.IsControl));
        return name;
    }

    private static bool ReadKey(BinaryReader r, string action)
    {
        Tag(r, "Key", "StructProperty", 1);
        Check(ReadString(r) == "Key" && r.ReadInt32() == 1);
        Check(ReadString(r) == "/Script/InputCore" && r.ReadInt32() == 0);
        int size = r.ReadInt32();
        Check(r.ReadByte() == 0);
        long start = r.BaseStream.Position;
        string key = Name(r, "KeyName");
        Check(ReadString(r) == "None" && r.BaseStream.Position == start + size);
        return Regex.IsMatch(action + " " + key,
            "Gamepad|Controller|Xbox|DualShock|DualSense|Joystick|SteamDeck|PlayStation|SwitchPro|PS[45]_|PSMove|SteamInput",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static bool ReadAxis(BinaryReader r, string field)
    {
        Tag(r, field, "StructProperty", 1);
        Check(ReadString(r) == "InputAxisKeyMapping" && r.ReadInt32() == 1);
        Check(ReadString(r) == "/Script/Engine" && r.ReadInt32() == 0);
        int size = r.ReadInt32();
        Check(r.ReadByte() == 0);
        long start = r.BaseStream.Position;
        string axis = Name(r, "AxisName");
        Tag(r, "Scale", "FloatProperty");
        Check(r.ReadInt32() == 4 && r.ReadByte() == 0 && float.IsFinite(r.ReadSingle()));
        bool pad = ReadKey(r, axis);
        Check(ReadString(r) == "None" && r.BaseStream.Position == start + size);
        return pad;
    }

    // Retain every validated mapping verbatim, including duplicates, removals and modifiers.
    private sealed record MappingArray(byte[] TagBytes, List<byte[]> Keyboard, List<byte[]> Gamepad);
    private sealed record Bindings(byte[] HeaderBytes, Dictionary<string, MappingArray> Arrays, byte[] End);

    private static MappingArray ReadMappings(BinaryReader r, byte[] data, int tagStart, bool axes)
    {
        Check(ReadString(r) == "ArrayProperty" && r.ReadInt32() == 1);
        if (axes)
        {
            Check(ReadString(r) == "StructProperty" && r.ReadInt32() == 2);
            Check(ReadString(r) == "InputAxisKeyMappingOverride" && r.ReadInt32() == 1);
            Check(ReadString(r) == "/Script/Angelscript" && r.ReadInt32() == 0);
            Check(Guid.TryParseExact(ReadString(r), "D", out _) && r.ReadInt32() == 0);
        }
        else
        {
            Check(ReadString(r) == "StructProperty" && r.ReadInt32() == 1);
            Check(ReadString(r) == "InputActionKeyMapping" && r.ReadInt32() == 1);
            Check(ReadString(r) == "/Script/Engine" && r.ReadInt32() == 0);
        }
        var mappings = new MappingArray(data[tagStart..(int)r.BaseStream.Position], [], []);
        int size = r.ReadInt32();
        Check(r.ReadByte() == 0);
        long start = r.BaseStream.Position;
        int count = r.ReadInt32();
        Check(count is >= 0 and <= 1024);
        for (int i = 0; i < count; i++)
        {
            int offset = (int)r.BaseStream.Position;
            bool pad;
            if (axes)
            {
                pad = ReadAxis(r, "Original");
                pad |= ReadAxis(r, "Override");
            }
            else
            {
                string action = Name(r, "ActionName");
                var flags = new HashSet<string>();
                while (true)
                {
                    long pos = r.BaseStream.Position;
                    string field = ReadString(r);
                    if (field == "Key") { r.BaseStream.Position = pos; break; }
                    Check((field is "bShift" or "bCtrl" or "bAlt" or "bCmd") && flags.Add(field));
                    Check(ReadString(r) == "BoolProperty" && r.ReadInt32() == 0 &&
                          r.ReadInt32() == 0 && r.ReadByte() is 0 or 0x10);
                }
                pad = ReadKey(r, action);
            }
            Check(ReadString(r) == "None");
            (pad ? mappings.Gamepad : mappings.Keyboard).Add(data[offset..(int)r.BaseStream.Position]);
        }
        Check(r.BaseStream.Position == start + size);
        return mappings;
    }

    private static Bindings ReadBindings(Game game, byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        Header(r, game, "/Script/Angelscript.EmbarkSaveGameClientKeyBindingsV2");
        Check(r.ReadByte() == 0);
        var header = data[..(int)r.BaseStream.Position];
        var arrays = new Dictionary<string, MappingArray>();
        while (true)
        {
            int offset = (int)r.BaseStream.Position;
            string field = ReadString(r);
            if (field == "None")
            {
                Check(r.ReadInt32() == 0 && r.BaseStream.Position == data.Length);
                return new(header, arrays, data[offset..]);
            }
            Check((field is "OverrideBindings" or "InputAxisOverrides") && !arrays.ContainsKey(field));
            arrays.Add(field, ReadMappings(r, data, offset, field == "InputAxisOverrides"));
        }
    }

    public static void ValidateKeys(Game game, byte[] data, bool local = false)
    {
        var file = ReadBindings(game, data);
        if (!local) Check(file.Arrays.Values.All(a => a.Gamepad.Count == 0));
    }

    // Export has no destination. On import only the destination contributes gamepad entries.
    public static byte[] KeyboardAndMouse(Game game, byte[] source, byte[]? destination = null)
    {
        var incoming = ReadBindings(game, source);
        var local = destination == null ? null : ReadBindings(game, destination);
        var template = local ?? incoming;
        using var stream = new MemoryStream();
        using var w = new BinaryWriter(stream);
        w.Write(template.HeaderBytes);
        foreach (var name in template.Arrays.Keys.Union(incoming.Arrays.Keys))
        {
            var input = incoming.Arrays.GetValueOrDefault(name);
            var current = local?.Arrays.GetValueOrDefault(name);
            if (input == null && current!.Gamepad.Count == 0) continue;
            var records = (input?.Keyboard ?? []).Concat(current?.Gamepad ?? []).ToArray();
            Check(records.Length <= 1024);
            w.Write((current ?? input!).TagBytes);
            w.Write(4 + records.Sum(record => record.Length));
            w.Write((byte)0);
            w.Write(records.Length);
            foreach (var record in records) w.Write(record);
        }
        w.Write(template.End);
        return stream.ToArray();
    }
}
