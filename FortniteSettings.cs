using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using static SaveDrop.EmbarkSave;

namespace SaveDrop;

static class FortniteSettings
{
    public static byte[] Process(byte[] input, Func<string, string, string> field, Func<string, string, string> button)
    {
        EmbarkSave.Check(input.Length > 16 && input.AsSpan(0, 4).SequenceEqual("ECFD"u8) &&
            BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(8)) == 1);
        int size = BinaryPrimitives.ReadInt32LittleEndian(input.AsSpan(12));
        EmbarkSave.Check(size is > 0 and <= 2097152);
        byte[] data = new byte[size];
        using (var z = new ZLibStream(new MemoryStream(input, 16, input.Length - 16), CompressionMode.Decompress))
        {
            z.ReadExactly(data);
            EmbarkSave.Check(z.ReadByte() == -1);
        }

        bool changed = false;
        foreach (string key in new[] { "MouseSensitivityX", "MouseSensitivityY", "UpgradedMouseSensitivityX", "UpgradedMouseSensitivityY" })
        {
            byte[] pattern = Encoding.ASCII.GetBytes("\0\0\0\0" + key + "\0\u000e\0\0\0FloatProperty\0\0\0\0\0\u0004\0\0\0\0");
            pattern[0] = (byte)(key.Length + 1);
            int start = data.AsSpan().IndexOf(pattern);
            if (start < 0) continue;
            Check(start + pattern.Length + 4 <= size && data.AsSpan().LastIndexOf(pattern) == start);
            var position = data.AsSpan(start + pattern.Length, 4);
            var value = BinaryPrimitives.ReadSingleLittleEndian(position);
            EmbarkSave.Check(float.IsFinite(value));
            string current = value.ToString("R", CultureInfo.InvariantCulture);
            string next = field(key, current);
            if (next == current) continue;
            bool valid = float.TryParse(next, CultureInfo.InvariantCulture, out var n);
            EmbarkSave.Check(valid && n is >= 0 and <= 1);
            BinaryPrimitives.WriteSingleLittleEndian(position, n);
            changed = true;
        }
        var updated = Bindings(data, button);
        if (!changed && updated == data) return input;
        Check(updated.Length <= 2097152);
        using var buffer = new MemoryStream();
        buffer.Write(input, 0, 12);
        buffer.Write(BitConverter.GetBytes(updated.Length));
        using (var z = new ZLibStream(buffer, CompressionLevel.SmallestSize, true)) z.Write(updated);
        return buffer.ToArray();
    }

    // У каждой клавиши свой FString, два вложенных размера, размер массива и размер карты.
    // Меняем только KeyName в UserBindingsPerSubGame. Блок геймпада остаётся за пределами карты.
    private static byte[] Bindings(byte[] data, Func<string, string, string> button)
    {
        ReadOnlySpan<byte> tag = "\u0017\0\0\0UserBindingsPerSubGame\0"u8;
        int start = data.AsSpan().IndexOf(tag);
        if (start < 0) return data;
        Check(data.AsSpan().LastIndexOf(tag) == start);
        using var r = new BinaryReader(new MemoryStream(data));
        r.BaseStream.Position = start;
        int Position() => (int)r.BaseStream.Position;
        void Type(string type, int children = 0) => Check(ReadString(r) == type && r.ReadInt32() == children);
        void EnumType(string name)
        {
            Type(name, 1);
            Type("/Script/FortniteGame");
            Type("ByteProperty");
        }
        int End()
        {
            int size = r.ReadInt32();
            Check(size >= 0 && r.ReadByte() == 0 && size <= data.Length - Position());
            return Position() + size;
        }
        string TextValue()
        {
            int end = End();
            string value = ReadString(r);
            Check(Position() == end);
            return value;
        }
        void EnumValue(string name, string type)
        {
            Tag(r, name, "EnumProperty", 2);
            EnumType(type);
            Check(TextValue().StartsWith(type + "::", StringComparison.Ordinal));
        }
        (int Key, int Name, string Value) ReadButton(string slot)
        {
            Tag(r, slot, "StructProperty", 1);
            Type("Key", 1);
            Type("/Script/InputCore");
            int key = Position(), end = End();
            Tag(r, "KeyName", "NameProperty");
            int name = Position();
            string value = TextValue();
            Check(ReadString(r) == "None" && Position() == end);
            return (key, name, value);
        }
        var edits = new List<(int Start, int Length, string Value)>();
        Tag(r, "UserBindingsPerSubGame", "MapProperty", 2);
        Type("EnumProperty", 2);
        EnumType("ESubGame");
        Type("StructProperty", 1);
        Type("UserActionBindings", 1);
        Type("/Script/FortniteGame");
        int map = Position(), mapEnd = End();
        Check(r.ReadInt32() == 0);
        int games = r.ReadInt32();
        Check(games is >= 0 and <= 16);
        for (int i = 0; i < games; i++)
        {
            string mode = ReadString(r);
            Check(Regex.IsMatch(mode, @"\AESubGame::[a-zA-Z0-9_]{1,32}\z"));
            Tag(r, "UserActionBindings", "ArrayProperty", 1);
            Type("StructProperty", 1);
            Type("FortActionKeyMapping", 1);
            Type("/Script/FortniteGame");
            int array = Position(), arrayEnd = End(), count = r.ReadInt32();
            Check(count is >= 0 and <= 2048);
            for (int j = 0; j < count; j++)
            {
                Tag(r, "ActionName", "NameProperty");
                string action = TextValue();
                EnumValue("ActionGroup", "EFortInputActionGroup");
                EnumValue("SubGameUsedIn", "ESubGame");
                var first = ReadButton("KeyBind1");
                var second = ReadButton("KeyBind2");
                Tag(r, "InputScale", "FloatProperty");
                Check(End() == Position() + 4);
                float scale = r.ReadSingle();
                Tag(r, "bIsAxisMapping", "BoolProperty");
                Check(r.ReadInt32() == 0 && r.ReadByte() is 0 or 16 && ReadString(r) == "None");
                if (!Regex.IsMatch(action, @"\A[A-Za-z0-9_.]{1,90}\z") || scale is not (1 or -1)) continue;
                string id = $"key/{mode[10..]}/{action}/{scale.ToString(CultureInfo.InvariantCulture)}";
                void Update((int Key, int Name, string Value) entry, int slot)
                {
                    string next = button(id + "/" + slot, entry.Value);
                    if (next == entry.Value) return;
                    int old = BitConverter.ToInt32(data, entry.Name);
                    int delta = 5 + next.Length - old;
                    foreach (int offset in new[] { map, array, entry.Key, entry.Name })
                        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(offset), BitConverter.ToInt32(data, offset) + delta);
                    edits.Add((entry.Name + 5, old, next));
                }
                Update(first, 1);
                Update(second, 2);
            }
            Check(Position() == arrayEnd && ReadString(r) == "None");
        }
        Check(Position() == mapEnd);
        if (edits.Count == 0) return data;
        using var output = new MemoryStream();
        int cursor = 0;
        foreach (var edit in edits)
        {
            output.Write(data, cursor, edit.Start - cursor);
            output.Write(BitConverter.GetBytes(edit.Value.Length + 1));
            output.Write(Encoding.ASCII.GetBytes(edit.Value));
            output.WriteByte(0);
            cursor = edit.Start + edit.Length;
        }
        output.Write(data.AsSpan(cursor));
        return output.ToArray();
    }
}
