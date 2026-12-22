using System.Windows;

namespace SaveDrop;

public static class StatusBadge
{
    public const double Height = 18;
    private const double Radius = 36;

    // Figma caps both axes together. WPF otherwise stretches short badges horizontally.
    public static CornerRadius Corners { get; } = new(Math.Min(Radius, Height / 2));
}

record SettingRow(string Icon, string Label);

partial record GameResult
{
    internal static string Plural(int count, string one, string few, string many) =>
        count % 100 is >= 11 and <= 14 ? many : (count % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many };

    public string Title => Game.Id switch
    {
        "pubg" => "PUBG: Battlegrounds",
        "poe2" => "Path Of Exile 2",
        _ => Game.Name
    };

    public string Badge => !Available ? "Недоступна"
        : NeedsChoice ? $"{Choices.Length} {Plural(Choices.Length, "профиль", "профиля", "профилей")}"
        : ProfileLabel ?? (Preview != null ? "В копии" : Installed ? "Установлена" : "Есть настройки");

    public string? UnavailableReason => Available ? null : Preview ?? Status;
    public bool HasProfiles => Choices.Length > 1;
    public HashSet<string>? ArchiveKinds { get; init; }

    // Only list categories supported by the files present on this profile.
    public IEnumerable<SettingRow> Settings
    {
        get
        {
            var kinds = ArchiveKinds ?? Files.Where(f => f.Found)
                .Select(f => f.Setting.Kind).ToHashSet();
            bool Has(params string[] values) => values.Any(kinds.Contains);
            if (Has("embark", "apex", "fortMouse", "pubg", "riotKeys", "csKeys", "poe", "mc"))
                yield return new("keyboard", "Клавиатура");
            if (Has("embark", "apex", "fortMouse", "pubg", "riot", "riotKeys", "csUser", "csKeys", "bf", "bfmp", "mc"))
                yield return new("mouse", "Мышь");
            if (Has("embark", "apexProfile", "pubg", "riot", "csUser"))
                yield return new("crosshair", "Прицел");
            if (Has("embark", "apex", "apexProfile", "fort", "pubg", "riot", "csMachine", "bf", "bfmp", "poe", "mc", "marvel"))
                yield return new("headphones", "Звук");
            if (Has("riot")) yield return new("map", "Карта");
            if (Has("csMachine")) yield return new("radar", "Радар");
            if (Has("embark", "apexProfile", "apexVideo", "fort", "pubg", "valorantVideo", "csVideo", "bf", "bfmp", "poe", "mc", "marvel"))
                yield return new("monitor", "Графика и интерфейс");
        }
    }
}
