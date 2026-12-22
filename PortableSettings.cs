using System.Text.RegularExpressions;

namespace SaveDrop;

// Один и тот же разбор при сохранении и применении. Из архива берём только значение
// существующего поля. Название, расположение и синтаксис строки задаёт локальный файл.
sealed class PortableSettings(GameCopy copy, bool importing = false, bool keepGraphics = false)
{
    private static readonly Regex Number = new(@"\A(?:-?[0-9]{1,9}(?:\.[0-9]{1,20})?|true|false)\z", RegexOptions.IgnoreCase);
    private static readonly Regex Key = new(@"\A[A-Za-z][A-Za-z0-9_]{0,47}\z");
    internal static readonly Regex UnrealButton = new(@"\A(?:
        [A-Z]|F(?:[1-9]|1[0-9]|2[0-4])|None|Invalid|
        (?:Left|Right|Middle)MouseButton|ThumbMouseButton2?|MouseScroll(?:Up|Down)|
        (?:NumPad)?(?:Zero|One|Two|Three|Four|Five|Six|Seven|Eight|Nine)|
        (?:Left|Right)(?:Shift|Control|Alt|Command)|Up|Down|Left|Right|BackSpace|Tab|Enter|Pause|
        CapsLock|Escape|SpaceBar|PageUp|PageDown|End|Home|Insert|Delete|Multiply|Add|Subtract|
        Decimal|Divide|NumLock|ScrollLock|Semicolon|Equals|Comma|Hyphen|Period|Slash|Tilde|
        LeftBracket|Backslash|RightBracket|Apostrophe|Quote|Asterix|Ampersand|Caret|Dollar|
        Exclamation|Colon|Accent|E_AccentAigu|E_AccentGrave|C_Cedille|Section)\z", RegexOptions.IgnorePatternWhitespace);
    private static readonly Regex Color = new(@"\A\((?:[RGBA]=\d{1,3},){3}[RGBA]=\d{1,3}\)\z");
    private static readonly Regex ApexButton = new(@"\A(?:[a-zA-Z0-9]|[.,/\\'\[\]=-]|\x60|SEMICOLON|F(?:[1-9]|1[0-9]|2[0-4])|KP_[A-Z0-9_]{1,14}|MOUSE[1-9]|MWHEELUP|MWHEELDOWN|[LR]?(?:SHIFT|ALT|CTRL|WIN)|TAB|SPACE|CAPSLOCK|ESCAPE|ENTER|INS|DEL|BACKSPACE|END|HOME|PGUP|PGDN|PAUSE|NUMLOCK|SCROLLLOCK|(?:UP|DOWN|LEFT|RIGHT)ARROW)\z");
    private static readonly Regex PubgButton = new(@"\A(?:Key=[A-Za-z0-9_]{1,48}(?:,b(?:Alt|Ctrl|Shift|Cmd)=True){0,4})?\z");
    private static readonly Regex PoeButton = new(@"\A\d{1,4}(?: \d{1,3}){0,3}\z");
    private static readonly Regex MinecraftButton = new(@"\Akey\.(?:keyboard|mouse)\.[a-z0-9.]{1,40}\z");
    private static readonly Regex Mode = new(@"\A(?:Toggle|Hold|DoubleTap|On|Off|Adaptive|Both)\z");
    private static readonly Regex Rgb = new(@"\A(?:\d{1,3} \d{1,3} \d{1,3})?\z");
    private static readonly Regex Cfg = new("""^([a-zA-Z0-9_]+)\s+"([^"]*)"\s*$""");
    private static readonly Regex Valve = new("""^\s*"([a-zA-Z0-9_.]+)"\s+"([^"]*)"\s*$""");
    private static readonly Regex Bind = new("""^bind(_held)?_US_standard\s+"([^"]+)"\s+"([A-Za-z0-9_+]{1,72}|\+use; \+use_long|ping_specific_type ENEMY|use_consumable (?:HEALTH_(?:LARGE|SMALL)|SHIELD_(?:LARGE|SMALL)|PHOENIX_KIT))"\s+([01])\s*$""");
    private static readonly Regex Controller = new("gamepad|controller|joystick|dpad|xbox|dualshock|dualsense", RegexOptions.IgnoreCase);
    private static readonly Regex PubgKeys = new("""\((Action|Axis)Name="([A-Za-z0-9_]{1,80})"(?:,Scale=(-?[\d.]+))?,Keys=\(\(([^()]{0,110})\),\(([^()]{0,110})\)""");
    private static readonly Regex PubgMouse = new(@"(?<=,)(bIsUsingPerScopeMouseSensitivity|MouseVerticalSensitivityMultiplierAdjusted|bInvertMouse)=([\w.-]+)");
    private static readonly Regex Mix = new("""^\(BusName="CB_Slider_([a-zA-Z0-9_]+)",Volume=([\d.]+)\)$""");
    private string kind = "";
    private readonly Dictionary<string, int> occurrences = new();
    private int matches;
    public int Imported { get; private set; }

    private static Dictionary<string, string> Fields(GameCopy data, string kind)
        => data.Options.Where(p => p.Key.StartsWith(kind + "/", StringComparison.Ordinal))
            .ToDictionary(p => p.Key[(kind.Length + 1)..], p => p.Value);

    public static void Validate(Game game, GameCopy data)
    {
        EmbarkSave.Check(data.Bindings is { Length: 0 } && data.Options is { Count: <= 2048 } &&
            data.Graphics is { Count: <= 256 } && data.Options.Count + data.Graphics.Count > 0);
        foreach (var (key, value) in data.Options.Concat(data.Graphics))
            EmbarkSave.Check(key.Length <= 160 && game.Files.Any(f => key.StartsWith(f.Kind + "/", StringComparison.Ordinal))
                && value is { Length: <= 110 } && !value.Any(char.IsControl));
        if (game.Id == "cs2") CounterStrikeKeys.Validate(Fields(data, "csKeys"));
        if (game.Id == "valorant") ValorantKeys.Validate(Fields(data, "riotKeys"));
        if (game.Id == "pubg") PubgScopes.Validate(data.Options);
        if (game.Id == "fortnite")
            foreach (var pair in data.Options.Where(p => p.Key.StartsWith("fortMouse/key/", StringComparison.Ordinal)))
                EmbarkSave.Check(UnrealButton.IsMatch(pair.Value));
    }

    private string Field(string name, string current, bool graphics = false, Regex? format = null)
    {
        format ??= Number;
        if (!format.IsMatch(current) || Controller.IsMatch(name) || Controller.IsMatch(current)) return current;
        string key = kind + "/" + name;
        // Повторные назначения одного действия не должны затирать друг друга.
        int index = occurrences.GetValueOrDefault(key);
        occurrences[key] = index + 1;
        if (index > 0) key += "/" + index;
        var values = graphics ? copy.Graphics : copy.Options;
        matches++;
        if (!importing)
        {
            values.TryAdd(key, current);
            return current;
        }
        if (graphics && keepGraphics || !values.TryGetValue(key, out string? next)) return current;
        EmbarkSave.Check(format.IsMatch(next) && !Controller.IsMatch(next));
        if (format == Number && bool.TryParse(current, out _) != bool.TryParse(next, out _)) return current;
        Imported++;
        return next;
    }

    public byte[] Process(SettingFile file, byte[] input)
    {
        kind = file.Kind;
        matches = 0;
        if (kind == "fortMouse")
        {
            byte[] updated = FortniteSettings.Process(input, (key, value) => Field(key, value),
                (key, value) => Field(key, value, format: UnrealButton));
            EmbarkSave.Check(matches > 0);
            return updated;
        }
        if (kind is "csKeys" or "riotKeys")
        {
            var fields = Fields(copy, kind);
            int count;
            byte[] updated = kind == "csKeys" ? CounterStrikeKeys.Process(input, fields, importing, out count)
                                               : ValorantKeys.Process(input, fields, importing, out count);
            if (!importing)
                foreach (var (key, value) in fields) copy.Options.Add(kind + "/" + key, value);
            Imported += count;
            return updated;
        }
        var text = new SettingsText(input);
        var lines = text.Text.Split('\n');
        string section = "";
        bool changed = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string original = lines[i];
            string line = original.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            if (line[0] == '[') { section = line; continue; }
            string updated = Line(line, section);
            if (line == updated) continue;
            int start = original.IndexOf(line, StringComparison.Ordinal);
            lines[i] = original[..start] + updated + original[(start + line.Length)..];
            changed = true;
        }
        // Игра может записывать только отличия от стандартных настроек.
        // Пустой профиль известного формата не мешает остальным файлам игры.
        EmbarkSave.Check(matches > 0 || (kind switch
        {
            "csUser" or "csMachine" => Regex.IsMatch(text.Text, """\A\s*"config"\s*\{(?:\s*"convars"\s*\{[^{}]*\})?\s*\}\s*\z"""),
            "apex" or "apexProfile" => lines.Any(l => Cfg.IsMatch(l.Trim())),
            "riot" => lines.Any(l => l.Trim() == "[Settings]"),
            "bf" or "bfmp" => lines.Any(l => Regex.IsMatch(l, @"^\s*Gst[A-Za-z]+\.\w+\s+\S+")),
            "valorantVideo" or "fort" => lines.Any(l => l.Trim() == "[ScalabilityGroups]"),
            _ => false
        }));
        return changed ? text.Encode(string.Join('\n', lines)) : input;
    }

    private string Line(string line, string section)
    {
        if (kind is "apex" or "apexProfile" or "csUser" or "csMachine" or "csVideo" or "apexVideo")
        {
            if (kind == "apex" && Bind.Match(line) is { Success: true } bind)
            {
                var g = bind.Groups;
                if (!ApexButton.IsMatch(g[2].Value)) return line;
                // Команда всегда остаётся местной. Код кнопки меняется по действию и слоту.
                string id = "bind" + g[1].Value + "/" + g[3].Value + "/" + g[4].Value;
                return Replace(line, g[2], Field(id, g[2].Value, format: ApexButton));
            }
            var m = (kind is "apex" or "apexProfile" ? Cfg : Valve).Match(line);
            if (!m.Success) return line;
            return Replace(line, m.Groups[2], Scalar(section, m.Groups[1].Value, m.Groups[2].Value));
        }
        int sep = kind is "bf" or "bfmp" ? line.IndexOfAny([' ', '\t']) : line.IndexOf(kind == "mc" ? ':' : '=');
        if (sep < 1) return line;
        int start = sep + 1;
        while (start < line.Length && line[start] is ' ' or '\t') start++;
        string key = line[..sep].Trim(), value = line[start..];
        if (kind == "pubg" && section == "[/Script/TslGame.TslGameUserSettings]" && key is "CustomInputSettins" or "CustomInputSettings")
        {
            string scoped = PubgScopes.Process(value, copy.Options, importing, out int scopes);
            Imported += scopes;
            bool hasScopes = importing ? scopes > 0 : copy.Options.Keys.Any(k => k.StartsWith(PubgScopes.Prefix, StringComparison.Ordinal));
            if (hasScopes) matches++;
            string keys = PubgKeys.Replace(scoped, m =>
            {
                var g = m.Groups;
                if (g[2].Value.Contains("Pad", StringComparison.OrdinalIgnoreCase)) return m.Value;
                string prefix = g[1].Value + "/" + g[2].Value + "/" + g[3].Value;
                string result = m.Value;
                for (int slot = 5; slot >= 4; slot--)
                {
                    string button = Field(prefix + "/" + slot, g[slot].Value, format: PubgButton);
                    result = Replace(result, g[slot], button, m.Index);
                }
                return result;
            });
            return line[..start] + PubgMouse.Replace(keys, m =>
            {
                string option = m.Groups[1].Value;
                if (option == "bIsUsingPerScopeMouseSensitivity" && !hasScopes) return m.Value;
                return option + "=" + Field(option, m.Groups[2].Value);
            });
        }
        if (kind == "fort" && key == "UserMixCurrentValues" &&
            section is "[/Script/FortniteUIAudio.FortAudioUserMixSubsystem]" or "[/Script/FortniteUIAudio.FortAudioUserMixGameUserSettings]"
            && Mix.Match(value) is { Success: true } bus)
        {
            return line[..start] + Replace(value, bus.Groups[2],
                Field(section + "/" + bus.Groups[1].Value, bus.Groups[2].Value));
        }
        return line[..start] + Scalar(section, key, value);
    }

    private static string Replace(string line, Group g, string value, int offset = 0) =>
        line[..(g.Index-offset)] + value + line[(g.Index-offset+g.Length)..];

    private string Scalar(string section, string name, string value)
    {
        bool Is(string pattern) => Regex.IsMatch(name, @"\A(?:" + pattern + @")\z");
        string Option(Regex? format = null) => Field(name, value, false, format);
        string Video() => Field(name, value, true);

        switch (kind)
        {
            case "apex":
                if (Is(@"mouse_(sensitivity|use_per_scope_sensitivity_scalars|zoomed_sensitivity_scalar_[0-9])|m_acceleration|m_clamp_to_window|sound_volume_voice|voice_scale|voice_mixer_volume|ui_layout_mode"))
                    return Option();
                break;
            case "apexProfile":
                if (Is("cl_fovScale|fov_disableAbilityScaling|gamma_adjusted")) return Video();
                if (name == "reticle_color") return Option(Rgb);
                if (Is("sound_volume_(dialogue|music_game|music_lobby|sfx|sfx_observer)|sound_without_focus|m_invert_pitch|colorblind_mode|hud_setting_(minimapRotate|damageTextStyle|damageIndicatorStyle|show[A-Za-z]+|lootPromptStyle|pingAlpha|pingWheelToggle)|player_setting_(autosprint|holdtosprint|stickysprintforward)|damage_indicator_style_pilot|sprint_view_shake_style|laserSightColor|laserSightColorCustomized"))
                    return Option();
                break;
            case "apexVideo":
            case "csVideo":
                if (Is(@"setting\.(defaultres|defaultresheight|fullscreen|nowindowborder|mat_(vsync|vsync_mode|antialias_mode|forceaniso|picmip|mip_linear)|shadow_enable|shadow_maxdynamic|csm_cascade_res|gamma|r_lod_switch_scale|r_decals|msaa_samples|cpu_level|gpu_level|gpu_mem_level|shaderquality|texture_filtering|videocfg_shadow_quality|videocfg_texture_detail|videocfg_particle_detail)"))
                    return Video();
                break;
            case "csUser":
            case "csMachine":
                if (name == "viewmodel_fov") return Video();
                if (Is("sensitivity|sensitivity_y_scale|m_yaw|m_pitch|mouse_inverty|zoom_sensitivity_ratio|cl_crosshair[a-z0-9_]*|cl_fixedcrosshairgap|cl_radar_[a-z0-9_]+|cl_hud_color|hud_scaling|viewmodel_offset_[xyz]|volume|snd_(game|voip|gamevoice)volume"))
                    return Option();
                break;
            case "bf":
            case "bfmp":
                if (Is(@"GstInput\.(MouseRawInput|MouseSensitivity(Vehicle)?|Vertical(Soldier|Vehicle)Mouse(Zoom)?Ratio)|GstAudio\.(Volume(_[a-zA-Z_-]+)?|VOIPVolume)"))
                    return Option();
                if (Is(@"GstRender\.(ResolutionHeight|ResolutionWidth|ResolutionScale|FieldOfViewVertical(Vehicle)?|FieldOfViewScale(ADS|Hip)|FullscreenEnabled|FullscreenMode|VSyncEnabled|MotionBlurEnabled|OverallGraphicsQuality|ShadowQuality|TextureQuality|EffectsQuality|MeshQuality)"))
                    return Video();
                break;
            case "mc":
                if (Is(@"key_key\.[a-zA-Z0-9.]+")) return Option(MinecraftButton);
                if (Is("mouseSensitivity|mouseWheelSensitivity|rawMouseInput|invertYMouse|autoJump|toggleCrouch|toggleSprint|soundCategory_[a-z]+|showSubtitles|chatOpacity|chatScale|guiScale|attackIndicator|bobView"))
                    return Option();
                if (Is("fov|fovEffectScale|fullscreen|renderDistance|simulationDistance|enableVsync|maxFps|graphicsMode|entityDistanceScaling|particles|mipmapLevels"))
                    return Video();
                break;
            case "poe":
                if (section is "[ACTION_KEYS]" or "[WASD_ACTION_KEYS]" &&
                    Is(@"use_bound_skill\d+|use_flask_in_slot[1-5]|use_temporary_skill\d+|attack_in_place|move_(up|down|left|right)|open_[a-z_]+|toggle_[a-z_]+|weapon_swap|use_portal_scroll|dodge_roll|interact"))
                    return Field(section + "/" + name, value, format: PoeButton);
                if (section == "[SOUND]" && Is("master_volume2|music_volume2|[a-z_]+_sound_volume2?|mute_in_background|reverb_enabled2"))
                    return Option();
                if (section == "[DISPLAY]" && Is("resolution_width|resolution_height|fullscreen|borderless_windowed_fullscreen|framerate_limit_enabled|framerate_limit|use_dynamic_resolution|texture_quality|screen_shake_v2"))
                    return Video();
                break;
            case "riot" when section == "[Settings]":
                if (name == "EAresStringSettingName::CrosshairColor") return Option(Color);
                if (name == "EAresStringSettingName::PushToTalkKey")
                    return Option(Key);
                if (Is("EAres(Float|Int|Bool)SettingName::(MouseSensitivity(ADS|Zoomed)?|Crosshair[A-Za-z0-9]+|Minimap[A-Za-z]+|[A-Za-z]+Volume|RawInputBuffer)"))
                    return Option();
                break;
            case "pubg":
            case "fort":
            case "valorantVideo":
            case "marvel":
                if (section == "[ScalabilityGroups]" && Is(@"sg\.[A-Za-z]+Quality")) return Video();
                string expected = kind switch
                {
                    "pubg" => "[/Script/TslGame.TslGameUserSettings]",
                    "fort" => "[/Script/FortniteGame.FortGameUserSettings]",
                    "marvel" => "[/Script/Marvel.MarvelGameUserSettings]",
                    _ => "[/Script/ShooterGame.ShooterGameUserSettings]"
                };
                if (section != expected) break;
                if (Is("ResolutionSize[XY]|LastUserConfirmedResolutionSize[XY]|(LastConfirmed|Preferred)?FullscreenMode|bUseVSync|bUseDynamicResolution|bMotionBlur|FrameRateLimit(Lobby|Background)?|ScreenPercentage|DisplayGamma|DLSSQuality|XeSSQuality|ScreenScale|FpsCameraFov"))
                    return Video();
                if (Is("(LastConfirmed)?AudioQualityLevel|bShowFPS|bDisableMouseAcceleration")) return Option();
                if (kind != "pubg") break;
                if (name is "CustomReticleColor" or "CustomCrosshairColor") return Option(Color);
                if (Is("InputMode(Crouch|Prone|Walk|HoldRotation|HoldBreath|HoldAngled|Peek|Map|ADS|Aim)")) return Option(Mode);
                if (Is(@"(Master|Effect|Emote|UI|BGM)SoundVolume|bIs(Master|Effect|Emote|UI|BGM)SoundMute|Voice(Input|Output)Volume|bToggleSprint|bShowKeyHintWidget|bUseKeyHint|ColorBlindType|WorldMapZoomSpeedLevel|ForwardRunningSensitivity|bIsEnabledHrtfRemoteWeaponSound"))
                    return Option();
                break;
        }
        return value;
    }
}
