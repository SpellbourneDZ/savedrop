using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace SaveDrop;

// ClientSettings.Sav: только четыре проверенных FloatProperty, без замены профиля и раскладки.
static class FortniteMouse
{
    public static byte[] Process(byte[] input, Func<string, string, string> field)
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
            EmbarkSave.Check(start >= 0 && start + pattern.Length + 4 <= size && data.AsSpan().LastIndexOf(pattern) == start);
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
        if (!changed) return input;
        using var buffer = new MemoryStream();
        buffer.Write(input, 0, 16);
        using (var z = new ZLibStream(buffer, CompressionLevel.SmallestSize, true)) z.Write(data);
        return buffer.ToArray();
    }
}
