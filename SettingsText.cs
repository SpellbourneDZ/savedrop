using System.IO;
using System.Text;
using static SaveDrop.EmbarkSave;

namespace SaveDrop;

// Не перекодируем незнакомые строки. Без метки UTF-16 читаем байты один к одному,
// в том числе UTF-8 и локальные кодировки старых игр.
sealed class SettingsText
{
    private readonly Encoding encoding;
    private readonly byte[] preamble;
    public string Text { get; }

    public SettingsText(byte[] input)
    {
        encoding = input.AsSpan().StartsWith(Encoding.Unicode.Preamble) ? new UnicodeEncoding(false, true, true)
            : input.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble) ? new UnicodeEncoding(true, true, true)
            : Encoding.Latin1;
        preamble = input.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.GetPreamble() : encoding.GetPreamble();
        try { Text = encoding.GetString(input.AsSpan(preamble.Length)); }
        catch (DecoderFallbackException e) { throw new InvalidDataException("Неверная кодировка файла.", e); }
        Check(!Text.Contains('\0'));
    }

    public byte[] Encode(string text)
    {
        var data = encoding.GetBytes(text);
        return preamble.Length == 0 ? data : [.. preamble, .. data];
    }
}
