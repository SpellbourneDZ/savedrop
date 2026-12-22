using System.IO;

namespace SaveDrop;

record SettingFile(string Label, string Icon, string RelativePath);
record Game(string Id, string Name, string Folder, string Branch, string? Cover, SettingFile[] Files,
            string[] Processes, string SensitivityKey);

record FileResult(SettingFile Setting, string FullPath, string? Problem)
{
    public bool Found => Problem is null;
    public string Caption => Found ? Path.GetFileName(FullPath) : Problem!;
}

record GameResult(Game Game, string Directory, FileResult[] Files)
{
    public bool Selected { get; set; }
    public bool Available { get; init; }
    public bool FromArchive { get; init; }
    public string? Preview { get; init; }
    public int Count => Files.Count(f => f.Found);
    public FileResult Keys => Files[0];
    public FileResult Options => Files[1];
    public FileResult Graphics => Files[2];
    public string Status => FromArchive ? (Available ? "В архиве" : "Нет настроек на ПК")
        : Count == 0 ? "Нет файлов"
        : Count < Files.Length ? $"Найдено {Count} из {Files.Length}"
        : Count == 1 ? "1 файл" : Count < 5 ? $"{Count} файла" : $"{Count} файлов";
}

static class GameSearch
{
    private static readonly SettingFile[] EmbarkFiles =
    [
        new("Клавиатура и мышь", "\uE765", @"SaveGames\EmbarkSaveGameClientKeyBindings.sav"),
        new("Чувствительность, прицел, звук и интерфейс", "\uE9E9", @"SaveGames\EmbarkOptionSaveGame.sav"),
        new("Графика и экран", "\uE7F4", @"Config\WindowsClient\GameUserSettings.ini")
    ];

    public static readonly Game[] Games =
    [
        new("finals", "THE FINALS", @"Discovery\Saved", "discovery_", LocalCover("2073850"), EmbarkFiles,
            ["Discovery", "TheFinals", "THE FINALS"], "Controls.MouseSensitivity"),
        new("raiders", "ARC Raiders", @"PioneerGame\Saved", "pioneer_", LocalCover("1808500"), EmbarkFiles,
            ["PioneerGame", "Pioneer", "ArcRaiders", "ARC Raiders"], "Accessibility.SensitivityXAxis")
    ];

    // Steam artwork is optional and is never bundled in the portable release.
    private static string? LocalCover(string appId)
    {
        try
        {
            if (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)
                is not string path || !Path.IsPathFullyQualified(path) || path[1] != ':') return null;
            string folder = Path.Combine(path, "appcache", "librarycache", appId);
            return Directory.EnumerateDirectories(folder).Prepend(folder)
                .Select(p => Path.Combine(p, "library_header.jpg")).FirstOrDefault(File.Exists);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException)
        { return null; }
    }

    public static IEnumerable<GameResult> Scan()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var game in Games)
        {
            string directory = Path.Combine(local, game.Folder);
            var files = game.Files.Select(setting => Inspect(directory, setting)).ToArray();
            bool available = files.All(f => f.Found);
            yield return new(game, directory, files) { Available = available, Selected = available };
        }
    }

    private static FileResult Inspect(string directory, SettingFile setting)
    {
        string path = Path.Combine(directory, setting.RelativePath);
        // Check metadata only. Never open a game file for editing.
        try
        {
            return new(setting, path, new FileInfo(path).Length > 0 ? null : "Пустой файл");
        }
        catch (FileNotFoundException) { return new(setting, path, "Файл не найден"); }
        catch (DirectoryNotFoundException) { return new(setting, path, "Файл не найден"); }
        catch (UnauthorizedAccessException) { return new(setting, path, "Нет доступа"); }
        catch (IOException) { return new(setting, path, "Не удалось проверить файл"); }
    }
}
