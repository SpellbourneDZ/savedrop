using Microsoft.Win32;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SaveDrop;

// Локальные манифесты нужны только для отображения. Они не задают пути для записи настроек.
static class GameLibrary
{
    internal static readonly string Steam = SteamFolder();

    private static bool Inaccessible(Exception e) => e is IOException or UnauthorizedAccessException
        or ArgumentException or System.Security.SecurityException;

    private static bool Local(string? path) => path is { Length: > 2 } && path[1] == ':' && Path.IsPathFullyQualified(path);

    private static string SteamFolder()
    {
        try
        {
            var path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string
                ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
            if (Local(path)) return Path.GetFullPath(path!);
        }
        catch (Exception e) when (Inaccessible(e)) { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
    }

    private static string[] Paths(string path, string? mask)
    {
        try
        {
            if (Local(path) && Directory.Exists(path))
                return mask == null ? Directory.GetDirectories(path) : Directory.GetFiles(path, mask);
        }
        catch (Exception e) when (Inaccessible(e)) { }
        return [];
    }

    internal static string[] Folders(string path) => Paths(path, null);

    internal static string? Cover(string appId)
    {
        if (appId.Length == 0) return null;
        string folder = Path.Combine(Steam, "appcache", "librarycache", appId);
        return Folders(folder).Prepend(folder).SelectMany(p => new[] {
                Path.Combine(p, "library_capsule.jpg"), Path.Combine(p, "library_600x900.jpg") })
            .FirstOrDefault(File.Exists);
    }

    private static string Read(string path)
    {
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: > 0 and <= 2097152 }) return File.ReadAllText(path);
        }
        catch (Exception e) when (Inaccessible(e)) { }
        return "";
    }

    private static IEnumerable<(string Id, string Name)> SteamApps()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Steam };
        string libraries = Read(Path.Combine(Steam, "steamapps", "libraryfolders.vdf"));
        foreach (Match m in Regex.Matches(libraries, "(?im)^\\s*\"path\"\\s+\"([^\"\\r\\n]+)\""))
        {
            string path = m.Groups[1].Value.Replace(@"\\", @"\");
            if (Local(path)) roots.Add(path);
        }
        foreach (string root in roots)
        foreach (var manifest in Paths(Path.Combine(root, "steamapps"), "appmanifest_*.acf"))
        {
            string data = Read(manifest);
            string Field(string key) => Regex.Match(data, $"(?im)^\\s*\"{key}\"\\s+\"([^\"\\r\\n]+)\"").Groups[1].Value;
            string id = Field("appid"), name = Field("name"), dir = Field("installdir");
            if (!Regex.IsMatch(id, @"^[0-9]{1,10}$") || name.Length is 0 or > 100 ||
                !int.TryParse(Field("StateFlags"), out int flags) || (flags & 4) == 0 ||
                id is "228980" or "431960" || Regex.IsMatch(name, @"(?i)dedicated server|redistributable|steamvr|proton |soundtrack|sdk tools") ||
                dir.Length == 0 || dir is "." or ".." || dir.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                !Directory.Exists(Path.Combine(root, "steamapps", "common", dir))) continue;
            yield return (id, name);
        }
    }

    private static IEnumerable<(string Id, string Name)> EpicApps()
    {
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                   @"Epic\EpicGamesLauncher\Data\Manifests");
        foreach (string file in Paths(path, "*.item"))
        {
            string name;
            try
            {
                using var doc = JsonDocument.Parse(Read(file));
                var item = doc.RootElement;
                if (item.ValueKind != JsonValueKind.Object) continue;
                string Get(string field) => item.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String
                    ? value.GetString()! : "";
                name = Get("DisplayName");
                string root = Get("InstallLocation");
                if (name.Length is 0 or > 100 || !Local(root) || !Directory.Exists(root) ||
                    Get("LaunchExecutable").Length == 0 || Get("MainGameAppName") is { Length: > 0 } parent && parent != Get("AppName") ||
                    item.TryGetProperty("bIsIncompleteInstall", out var incomplete) && incomplete.ValueKind == JsonValueKind.True ||
                    Regex.IsMatch(name, @"(?i)Unreal Engine|prerequisite|Epic Online Services|Fortnite Editor")) continue;
            }
            catch (JsonException) { continue; }
            yield return ("", name);
        }
    }

    // У некоторых игр (включая VALORANT) свой лаунчер. Из списка программ
    // Windows показываем только известные игры с существующей папкой установки.
    private static HashSet<string> InstalledGames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        const string uninstall = @"Microsoft\Windows\CurrentVersion\Uninstall";
        foreach (var (hive, key) in new[] {
            (Registry.CurrentUser, @"SOFTWARE\" + uninstall),
            (Registry.LocalMachine, @"SOFTWARE\" + uninstall),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\" + uninstall) })
        {
            try
            {
                using var list = hive.OpenSubKey(key);
                if (list == null) continue;
                foreach (string entry in list.GetSubKeyNames())
                {
                    try
                    {
                        using var item = list.OpenSubKey(entry);
                        if (item?.GetValue("DisplayName") is not string title) continue;
                        title = title.Replace("™", "").Replace("®", "").Trim();
                        if (GameSearch.Games.Any(g => g.Name.Equals(title, StringComparison.OrdinalIgnoreCase)) &&
                            item.GetValue("InstallLocation") is string location && Local(location) && Directory.Exists(location))
                            names.Add(title);
                    }
                    catch (Exception e) when (Inaccessible(e)) { }
                }
            }
            catch (Exception e) when (Inaccessible(e)) { }
        }
        return names;
    }

    public static IEnumerable<GameResult> Discover(IEnumerable<GameResult> profiles)
    {
        var apps = SteamApps().Concat(EpicApps()).DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var installedNames = InstalledGames();
        bool Match(Game game, (string Id, string Name) app) => game.SteamId.Length > 0 && game.SteamId == app.Id ||
            game.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            bool installed = installedNames.Contains(profile.Game.Name) || apps.Any(a => Match(profile.Game, a));
            if (installed || profile.Count > 0 || profile.Files.Any(f => File.Exists(f.FullPath)))
                yield return profile with { Installed = installed };
        }
        foreach (var app in apps.Where(a => !GameSearch.Games.Any(g => Match(g, a))))
        {
            var game = new Game("library:" + app.Name, app.Name, "", "", Cover(app.Id), [], [], "", app.Id);
            yield return new(game, "", []) { Installed = true };
        }
    }
}
