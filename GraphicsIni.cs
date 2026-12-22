using System.IO;
using System.Text;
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

    public static byte[] Process(byte[] input, Dictionary<string, string> values, bool importing)
    {
        // Latin1 round-trips the original bytes, including non-ASCII comments.
        string text = Encoding.Latin1.GetString(input);
        string section = "";
        var seen = new HashSet<string>();
        var output = new StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            string trimmed = line.Trim().TrimStart('\xEF','\xBB','\xBF');
            if (trimmed.StartsWith('[')) section = trimmed;
            int equals = line.IndexOf('=');
            string key = equals > 0 ? line[..equals].Trim() : "";
            if (Sections.TryGetValue(section, out var keys) && keys.Contains(key))
            {
                EmbarkSave.Check(seen.Add(key));
                string current = line[(equals + 1)..].Trim();
                if (!importing && Allowed(key, current)) values.Add(key, current);
                if (importing && values.TryGetValue(key, out string? next) && next != current)
                {
                    output.Append(line.AsSpan(0, equals + 1)).Append(next);
                    if (line.EndsWith('\r')) output.Append('\r');
                    output.Append('\n');
                    continue;
                }
            }
            output.Append(line).Append('\n');
        }
        foreach (var key in new[] { "ResolutionSizeX", "ResolutionSizeY" })
            EmbarkSave.Check(seen.Contains(key) && values.ContainsKey(key));

        output.Length--;
        return importing ? Encoding.Latin1.GetBytes(output.ToString()) : input;
    }
}
