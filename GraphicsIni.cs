using System.IO;
using System.Text.RegularExpressions;

namespace SaveDrop;

static class GraphicsIni
{
    private static readonly Dictionary<string, HashSet<string>> Sections = new()
    {
        ["[ScalabilityGroups]"] = Keys("""
            sg.ReflectionQuality sg.PostProcessQuality sg.GlobalIlluminationQuality sg.ResolutionQuality
            sg.LandscapeQuality sg.ViewDistanceQuality sg.ShadingQuality sg.TextureQuality sg.FoliageQuality
            sg.EffectsQuality sg.AntiAliasingQuality sg.ShadowQuality
            """),
        ["[/Script/EmbarkUserSettings.EmbarkGameUserSettings]"] = Keys("""
            bUseHDRDisplayOutput bMotionBlurModeSelectedByUser RTXGIResolutionQuality LastConfirmedFullscreenMode
            LastUserConfirmedResolutionSizeY LastUserConfirmedResolutionSizeX bUseVSync bAntiLag2Enabled
            WindowedResolutionSizeY ResolutionSizeY bIdleEnergySavingEnabled bResolutionScalingMethodSelectedByUser
            bInactiveWindowEnergySavingEnabled DLSSModel LastUserConfirmedDesiredScreenWidth SecondaryResolutionScalePercentage
            DesiredScreenHeight ResolutionScaleMode LastUserConfirmedDesiredScreenHeight FSR2Mode FullscreenMode NvReflexMode
            LensDistortionEnabled FSRMode ReflexLatewarpMode RTXGIQuality XeSSMode ResolutionScalingMethod ResolutionSizeX
            DLSSMode MotionBlurScale MotionBlurMode PerformanceOverlayMode bUseDynamicResolution DLSSFrameGenerationMode
            PreferredFullscreenMode FrameRateLimit WindowedResolutionSizeX DesiredScreenWidth FSRFrameGenerationMode HDRDisplayOutputNits
            """),
        ["[/Script/Engine.GameUserSettings]"] = Keys("bUseDesiredScreenHeight"),
        ["[D3DRHIPreference]"] = Keys("bUseD3D12InGame")
    };

    private static HashSet<string> Keys(string names) =>
        new(names.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static bool Allowed(string key, string value) =>
        Sections.Values.Any(keys => keys.Contains(key)) && Regex.IsMatch(value, @"\A[A-Za-z0-9._+-]{1,64}\z");

    public static byte[] Process(byte[] input, Dictionary<string, string> values, bool importing) =>
        Process(input, values, importing, out _);

    public static byte[] Process(byte[] input, Dictionary<string, string> values, bool importing, out int skipped)
    {
        var text = new SettingsText(input);
        string[] lines = text.Text.Split('\n');
        string section = "";
        var rows = new Dictionary<string, int>();
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim();
            if (line.StartsWith('[')) section = line;
            int equals = line.IndexOf('=');
            if (equals <= 0 || !Sections.TryGetValue(section, out var keys)) continue;
            string key = line[..equals].Trim();
            if (!keys.Contains(key)) continue;
            // При дублях или неизвестном формате оставляем все строки параметра на месте.
            if (!rows.TryAdd(key, i) || !Allowed(key, line[(equals + 1)..].Trim())) rows[key] = -1;
        }
        foreach (var key in new[] { "ResolutionSizeX", "ResolutionSizeY" })
            EmbarkSave.Check(rows.GetValueOrDefault(key, -1) >= 0 && (!importing || values.ContainsKey(key)));

        skipped = importing ? values.Count : 0;
        bool changed = false;
        foreach (var (key, index) in rows)
        {
            if (index < 0) continue;
            string line = lines[index];
            int start = line.IndexOf('=') + 1;
            string current = line[start..].Trim();
            if (!importing) values.Add(key, current);
            else if (values.TryGetValue(key, out string? next))
            {
                skipped--;
                if (current == next) continue;
                start = line.IndexOf(current, start, StringComparison.Ordinal);
                lines[index] = line[..start] + next + line[(start + current.Length)..];
                changed = true;
            }
        }
        return changed ? text.Encode(string.Join('\n', lines)) : input;
    }
}
