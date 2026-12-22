using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace SaveDrop;

record SavedFile(string Path, string RelativePath, byte[]? Data);

record LocalBackup(string Folder, DateTime Created, GameResult[] Games, SavedFile[] Files, bool Legacy)
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                              "GameSync", "Backups");

    private const string Restored = "restored";
    private const string NoCopy = "Пока нечего восстанавливать. SaveDrop сохранит исходные файлы перед первым изменением настроек на этом ПК.";

    // Ignore interrupted attempts. A restored import must not expose an older player's copy.
    private static DirectoryInfo Latest(string root)
    {
        DirectoryInfo? latest;
        try
        {
            latest = new DirectoryInfo(root).EnumerateDirectories()
                .Where(d => d.Name.Length is 48 or 51 && d.Name[^33] == '-' &&
                            Guid.TryParseExact(d.Name[^32..], "N", out _))
                .MaxBy(d => d.CreationTimeUtc);
        }
        catch (DirectoryNotFoundException) { throw new TransferException(NoCopy); }
        if (latest == null) throw new TransferException(NoCopy);
        Transfer.CheckPath(latest.FullName);
        if (File.Exists(Path.Combine(latest.FullName, Restored)))
            throw new TransferException("Последний импорт уже отменён. Прежние настройки восстановлены.");
        return latest;
    }

    public static LocalBackup Load(string root, IEnumerable<GameResult> catalog)
    {
        var dir = Latest(root);
        bool legacy = dir.Name.Length == 48; // 0.2 and 0.3 used whole seconds and no manifest.
        if (!DateTime.TryParseExact(dir.Name[..^33], legacy ? "yyyyMMdd-HHmmss" : "yyyyMMdd-HHmmssfff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var created))
            throw new TransferException("Не удалось определить дату резервной копии. Проверьте папку резервных копий.");
        try
        {
            Dictionary<string, string?>? hashes = null;
            if (!legacy)
            {
                string manifest = Path.Combine(dir.FullName, "files.json");
                Transfer.CheckPath(manifest);
                hashes = JsonSerializer.Deserialize<Dictionary<string, string?>>(Transfer.Read(manifest),
                    new JsonSerializerOptions { AllowDuplicateProperties = false }) ?? throw new InvalidDataException();
            }

            var games = new List<GameResult>();
            var files = new List<SavedFile>();
            foreach (var game in catalog)
            {
                int before = files.Count;
                foreach (var file in game.Files)
                {
                    // Neither an archive nor a manifest can supply destination paths.
                    if (legacy && !game.Game.Embark) continue;
                    string relative = game.BackupPath(file);
                    string original = Path.Combine(dir.FullName, relative);
                    string? hash = null;
                    if (hashes != null && !hashes.Remove(relative, out hash)) continue;
                    bool absent = File.Exists(original + ".absent");
                    if (legacy && !absent && !File.Exists(original)) continue;
                    byte[]? data = null;
                    if (absent)
                    {
                        Transfer.CheckPath(original + ".absent");
                        EmbarkSave.Check((game.Game.Embark && file == game.Keys || file.Setting.Kind == "csKeys") &&
                                         !File.Exists(original) && hash == null &&
                                         new FileInfo(original + ".absent").Length == 0);
                    }
                    else
                    {
                        Transfer.CheckPath(original);
                        // Новые игры могут хранить в том же файле сведения о профиле.
                        // Целый файл нужен только для отката под текущей учётной записью Windows.
                        data = game.Game.Embark ? Transfer.Read(original) :
                            ProtectedData.Unprotect(Transfer.Read(original, 2097152 + 4096),
                                System.Text.Encoding.UTF8.GetBytes(relative), DataProtectionScope.CurrentUser);
                        EmbarkSave.Check(data.Length is > 0 and <= 2097152);
                        EmbarkSave.Check(legacy || hash == Convert.ToHexString(SHA256.HashData(data)));
                        if (!game.Game.Embark)
                            new PortableSettings(new GameCopy(game.Game.Id, [], new(), new())).Process(file.Setting, data);
                        else if (file == game.Keys) EmbarkSave.ValidateKeys(game.Game, data, local: true);
                        else if (file == game.Options) EmbarkSave.OptionsFile(game.Game, data, new(), importing: false);
                        else GraphicsIni.Process(data, new(), importing: false);
                    }
                    files.Add(new(Path.Combine(game.Directory, file.Setting.RelativePath), relative, data));
                }
                if (before != files.Count) games.Add(game);
            }
            EmbarkSave.Check(files.Count > 0 && hashes is not { Count: > 0 });
            return new(dir.FullName, created, games.ToArray(), files.ToArray(), legacy);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or EndOfStreamException
                                   or FileNotFoundException or DirectoryNotFoundException)
        {
            throw new TransferException($"Резервная копия неполная или повреждена. Файлы игр не изменены. Проверьте папку\n{dir.FullName}", ex);
        }
    }

    public void EnsureCurrent()
    {
        if (Latest(Path.GetDirectoryName(Folder)!).FullName != Folder)
            throw new TransferException("Появилась новая резервная копия. Откройте восстановление ещё раз.");
    }

    public void MarkRestored()
    {
        EnsureCurrent();
        using var marker = File.Open(Path.Combine(Folder, Restored), FileMode.CreateNew, FileAccess.Write);
    }
}
