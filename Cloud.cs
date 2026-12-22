using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace SaveDrop;

static class Cloud
{
    private const int Limit = 65536;
    // GSC2 | 16-byte salt | 12-byte nonce | 16-byte authentication tag | encrypted ZIP
    private const int HeaderSize = 48;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("https://gamesync-api.layero.app/"),
        Timeout = TimeSpan.FromSeconds(55),
        MaxResponseContentBufferSize = Limit
    };

    public static string? CodeProblem(string input)
    {
        string code = input.Trim();
        if (code.Length == 0) return "Введите код от 8 до 64 символов.";
        if (code.Any(char.IsControl)) return "Уберите переносы строк и табуляцию.";
        try { code = code.Normalize(); }
        catch (ArgumentException) { return "В коде есть недопустимый символ."; }
        if (code.Length < 8) return $"Код слишком короткий. Минимум 8 (введено {code.Length}).";
        if (code.Length > 64) return $"Код слишком длинный. Максимум 64 (введено {code.Length}).";
        return null;
    }

    private static string PersonalCode(string input) => CodeProblem(input) is string problem
        ? throw new TransferException(problem) : input.Trim().Normalize();

    private static byte[] Derive(string code, ReadOnlySpan<byte> salt) =>
        Rfc2898DeriveBytes.Pbkdf2(code, salt, 600_000, HashAlgorithmName.SHA256, 32);

    private static HttpRequestMessage Request(HttpMethod method, string code)
    {
        // The bearer token locates a copy but is not its decryption key.
        var request = new HttpRequestMessage(method, "v2/copies");
        string token = Convert.ToHexStringLower(Derive(code, "GameSync/access/v2"u8));
        request.Headers.Authorization = new("Bearer", token);
        return request;
    }

    public static async Task<bool> Upload(byte[] zip, string input, bool replace = false)
    {
        string code = PersonalCode(input);
        if (zip.Length > Limit - HeaderSize)
            throw new TransferException("Копия слишком большая для облака. Сохраните её в ZIP.");

        using var request = await Task.Run(() =>
        {
            var packet = new byte[zip.Length + HeaderSize];
            "GSC2"u8.CopyTo(packet);
            RandomNumberGenerator.Fill(packet.AsSpan(4, 28));
            using var aes = new AesGcm(Derive(code, packet.AsSpan(4, 16)), 16);
            aes.Encrypt(packet.AsSpan(20, 12), zip, packet.AsSpan(HeaderSize), packet.AsSpan(32, 16), "GSC2"u8);
            var put = Request(HttpMethod.Put, code);
            if (replace) put.Headers.IfMatch.Add(System.Net.Http.Headers.EntityTagHeaderValue.Any);
            put.Content = new ByteArrayContent(packet);
            return put;
        });
        using var response = await Client.SendAsync(request);
        if (!replace && response.StatusCode == HttpStatusCode.Conflict) return false;
        Check(response, replace ? HttpStatusCode.OK : HttpStatusCode.Created);
        return true;
    }

    public static async Task<SettingsZip> Download(string input)
    {
        string code = PersonalCode(input);
        using var request = await Task.Run(() => Request(HttpMethod.Get, code));
        using var response = await Client.SendAsync(request);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            // Generated codes from 0.3.0 and 0.4.0 remain readable.
            string old = code.ToUpperInvariant().Replace("-", "").Replace(" ", "");
            if (old.Length == 16 && old.All("23456789ABCDEFGHJKLMNPQRSTUVWXYZ".Contains))
            {
                var oldKey = SHA256.HashData(Encoding.ASCII.GetBytes("GameSync/v1/" + old));
                string id = Convert.ToHexStringLower(SHA256.HashData(oldKey));
                using var legacy = await Client.GetAsync("v1/copies/" + id);
                Check(legacy, HttpStatusCode.OK);
                return Decrypt(await legacy.Content.ReadAsByteArrayAsync(), oldKey, 32);
            }
        }
        Check(response, HttpStatusCode.OK);
        var packet = await response.Content.ReadAsByteArrayAsync();
        if (packet.Length <= HeaderSize) throw new TransferException("Облако вернуло неполную копию. Повторите попытку.");
        return await Task.Run(() => Decrypt(packet, Derive(code, packet.AsSpan(4, 16)), HeaderSize));
    }

    private static SettingsZip Decrypt(byte[] packet, byte[] key, int header)
    {
        ReadOnlySpan<byte> magic = header == 32 ? "GSC1"u8 : "GSC2"u8;
        if (packet.Length <= header || !packet.AsSpan(0, 4).SequenceEqual(magic))
            throw new TransferException("Сервис не вернул копию SaveDrop. Попробуйте ещё раз.");
        var zip = new byte[packet.Length - header];
        using var aes = new AesGcm(key, 16);
        try
        {
            aes.Decrypt(packet.AsSpan(header - 28, 12), packet.AsSpan(header), packet.AsSpan(header - 16, 16), zip, magic);
        }
        catch (AuthenticationTagMismatchException)
        {
            throw new TransferException("Не удалось проверить целостность копии. Проверьте код.");
        }
        using var stream = new MemoryStream(zip);
        return SettingsZip.Open(stream);
    }

    private static void Check(HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode != expected)
            throw new TransferException(response.StatusCode switch
            {
                HttpStatusCode.NotFound when response.RequestMessage?.Method == HttpMethod.Get =>
                    "Копия не найдена. Проверьте код, регистр букв и раскладку клавиатуры.",
                HttpStatusCode.Conflict => "Копия изменилась во время сохранения. Повторите попытку.",
                HttpStatusCode.TooManyRequests => "Слишком много запросов. Повторите позже или используйте ZIP.",
                _ => "Облако временно недоступно. Повторите попытку или используйте ZIP."
            });
    }
}
