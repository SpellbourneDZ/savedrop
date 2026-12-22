using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SaveDrop;

record SettingFile(string Label, string RelativePath, string Kind = "embark");
record Game(string Id, string Name, string Folder, string Branch, string? Cover, SettingFile[] Files,
            string[] Processes, string SensitivityKey, string SteamId)
{
    public bool Embark => Branch.Length > 0;
    public bool Supported => Files.Length > 0;
    public string? Poster
    {
        get
        {
            string? art = Supported ? Id : Name.Equals("007 First Light", StringComparison.OrdinalIgnoreCase) ? "007-first-light" : null;
            return art == null ? Cover : $"pack://application:,,,/SaveDrop;component/Assets/Covers/{art}.jpg";
        }
    }
}

record FileResult(SettingFile Setting, string FullPath, string? Problem, DateTime Modified = default, bool Missing = false)
{
    public bool Found => Problem is null;
    public bool CanCreateKeys => Missing && Setting.Kind == "csKeys";
}

partial record GameResult(Game Game, string Directory, FileResult[] Files)
{
    public bool Selected { get; set; }
    public bool Available { get; init; }
    public string? Preview { get; init; }
    public string? Profile { get; init; }
    public string? ProfileLabel { get; init; }
    public DateTime Modified { get; init; }
    public GameResult[] Choices { get; init; } = [];
    public bool NeedsChoice => Choices.Length > 1 && ProfileLabel == null;
    public override string ToString() => Game.Name;
    public bool Installed { get; init; }
    public int Count => Files.Count(f => f.Found);
    public FileResult Keys => Files[0];
    public FileResult Options => Files[1];
    public FileResult Graphics => Files[2];
    public string Status => !Game.Supported ? "Перенос пока недоступен"
        : NeedsChoice ? $"Выберите профиль · {Choices.Length}"
        : !Available ? Count == 0 ? "Запустите игру и закройте её" : $"Найдено {Count} из {Files.Length} файлов"
        : ProfileLabel != null ? ProfileLabel
        : Preview != null ? "В копии"
        : Installed ? "Установлена" : "Настройки найдены";
    public string Summary => Preview ?? (Game.Embark ? "Клавиши и мышь · Чувствительность, прицел, звук, интерфейс и графика" : Game.Supported
        ? string.Join("\u00a0· ", Files.Where(f => f.Found || Count == 0).Select(f => f.Setting.Label).Distinct())
        : "Обнаружена в библиотеке игр");
    // Старые резервные копии Embark остаются совместимыми. Имена профилей не попадают в ZIP.
    public string BackupPath(FileResult file)
    {
        if (Game.Embark) return Path.Combine(Game.Folder, file.Setting.RelativePath);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Profile ?? "")));
        return Path.Combine("settings", Game.Id, key, file.Setting.Kind);
    }
}

static class GameSearch
{
    private static readonly SettingFile[] EmbarkFiles =
    [
        new("Клавиатура и мышь", @"SaveGames\EmbarkSaveGameClientKeyBindings.sav"),
        new("Чувствительность, прицел, звук и интерфейс", @"SaveGames\EmbarkOptionSaveGame.sav"),
        new("Графика", @"Config\WindowsClient\GameUserSettings.ini")
    ];

    private static Game Entry(string id, string name, string folder, string steamId, string[] processes,
                              SettingFile[] files, string branch = "", string sensitivity = "") =>
        new(id, name, folder, branch, GameLibrary.Cover(steamId), files, processes, sensitivity, steamId);

    public static readonly Game[] Games =
    [
        Entry("finals", "THE FINALS", @"Discovery\Saved", "2073850", ["Discovery", "TheFinals", "THE FINALS"],
              EmbarkFiles, "discovery_", "Controls.MouseSensitivity"),
        Entry("raiders", "ARC Raiders", @"PioneerGame\Saved", "1808500", ["PioneerGame", "Pioneer", "ArcRaiders", "ARC Raiders"],
              EmbarkFiles, "pioneer_", "Accessibility.SensitivityXAxis"),
        Entry("apex", "Apex Legends", @"Respawn\Apex", "1172470", ["r5apex", "r5apex_dx12"],
              [new("Клавиши и мышь", @"local\settings.cfg", "apex"),
               new("Прицел, звук и интерфейс", @"profile\profile.cfg", "apexProfile"),
               new("Графика", @"local\videoconfig.txt", "apexVideo")]),
        Entry("valorant", "VALORANT", @"VALORANT\Saved\Config", "", ["VALORANT", "VALORANT-Win64-Shipping"],
              [new("Чувствительность, прицел, карта и звук", @"Windows\RiotUserSettings.ini", "riot"),
               new("Клавиши и мышь", @"WindowsClient\BackupKeybinds.json", "riotKeys"),
               new("Графика", @"WindowsClient\GameUserSettings.ini", "valorantVideo")]),
        Entry("pubg", "PUBG: BATTLEGROUNDS", @"TslGame\Saved\Config\WindowsNoEditor", "578080", ["TslGame"],
              [new("Клавиши, мышь, прицел, звук и графика", "GameUserSettings.ini", "pubg")]),
        Entry("cs2", "Counter-Strike 2", "userdata", "730", ["cs2"],
              [new("Чувствительность и прицел", "cs2_user_convars_0_slot0.vcfg", "csUser"),
               new("Клавиши и мышь", "cs2_user_keys_0_slot0.vcfg", "csKeys"),
               new("Радар и звук", "cs2_machine_convars.vcfg", "csMachine"),
               new("Графика", "cs2_video.txt", "csVideo")]),
        Entry("bf6", "Battlefield 6", @"Battlefield 6\settings\steam", "2807960", ["bf6", "bf6mp"],
              [new("Мышь, звук и графика", "PROFSAVE_profile", "bf"),
               new("Мышь, звук и графика", "PROFSAVEbf6mp_profile", "bfmp")]),
        Entry("bf2042", "Battlefield 2042", @"Battlefield 2042\settings", "1517290", ["BF2042"],
              [new("Мышь, звук и графика", "PROFSAVE_profile", "bf")]),
        Entry("poe2", "Path of Exile 2", @"My Games\Path of Exile 2", "2694490",
              ["PathOfExile", "PathOfExileSteam", "PathOfExile2", "PathOfExile2Steam"],
              [new("Клавиши, звук и графика", "poe2_production_Config.ini", "poe")]),
        Entry("minecraft", "Minecraft: Java Edition", ".minecraft", "", ["javaw", "java"],
              [new("Клавиши, мышь, звук и графика", "options.txt", "mc")]),
        Entry("marvel", "Marvel Rivals", @"Marvel\Saved\Config\Windows", "2767030", ["Marvel", "MarvelRivals"],
              [new("Качество звука и графика", "GameUserSettings.ini", "marvel")]),
        Entry("fortnite", "Fortnite", @"FortniteGame\Saved", "", ["FortniteClient", "FortniteLauncher"],
              [new("Звук, интерфейс и графика", @"Config\WindowsClient\GameUserSettings.ini", "fort"),
               new("Клавиши, мышь и чувствительность", @"ClientSettings.Sav", "fortMouse")])
    ];

    private static string Root(Game game) => game.Id switch
    {
        "apex" => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games"),
        "cs2" => GameLibrary.Steam,
        "bf6" or "bf2042" or "poe2" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        "minecraft" => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        _ => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
    };

    // Возвращаем все профили для восстановления. На экране они объединены в одну карточку.
    public static IEnumerable<GameResult> Scan()
    {
        foreach (var game in Games)
        {
            string root = Root(game);
            if (!Path.IsPathFullyQualified(root)) continue;
            string directory = Path.Combine(root, game.Folder);
            var locations = game.Id switch
            {
                "cs2" => Profiles(directory, @"^\d{1,12}$", @"730\local\cfg", game.Files[0].RelativePath),
                "valorant" => Profiles(directory, @"^[0-9a-fA-F-]{36}(-[A-Za-z0-9]+)?$", "", game.Files[0].RelativePath),
                "fortnite" => Profiles(Path.Combine(directory, "Cloud"), @"^[a-zA-Z0-9_-]{8,80}$", "", "ClientSettings.Sav"),
                _ => []
            };
            if (locations.Length == 0) locations = [directory];
            foreach (string folder in locations)
            {
                bool profiled = folder != directory;
                string home = game.Id == "fortnite" ? directory : folder;
                var files = game.Files.Select(setting =>
                {
                    if (setting.Kind == "fortMouse" && profiled)
                        setting = setting with { RelativePath = Path.GetRelativePath(home, Path.Combine(folder, setting.RelativePath)) };
                    return Inspect(home, setting);
                }).ToArray();
                var main = game.Id == "bf6" && files[0].Missing ? files[1] : files[0];
                var ready = game.Embark ? files.All(f => f.Found) : main.Found;
                string? profile = profiled ? Path.GetRelativePath(directory, folder).Split(Path.DirectorySeparatorChar)
                    [game.Id == "fortnite" ? 1 : 0] : null;
                yield return new(game, home, files)
                {
                    Available = ready, Profile = profile,
                    Modified = game.Id == "fortnite" && profiled ? files[1].Modified : main.Modified
                };
            }
        }
    }

    private static string[] Profiles(string root, string pattern, string suffix, string required) =>
        GameLibrary.Folders(root).Where(d => Regex.IsMatch(Path.GetFileName(d), pattern))
            .Select(d => Path.Combine(d, suffix)).Where(d => File.Exists(Path.Combine(d, required))).ToArray();

    private static FileResult Inspect(string directory, SettingFile setting)
    {
        string path = Path.Combine(directory, setting.RelativePath);
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return new(setting, path, "Файл не найден", Missing: true);
            Transfer.CheckPath(path);
            return new(setting, path, info.Length switch
            {
                0 => "Пустой файл",
                > 2097152 => "Слишком большой файл",
                _ => null
            }, info.LastWriteTime);
        }
        catch (UnauthorizedAccessException) { return new(setting, path, "Нет доступа"); }
        catch (IOException) { return new(setting, path, "Не удалось проверить файл"); }
    }
}
