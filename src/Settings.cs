using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VoK.ReactionTimer;

internal enum HudDisplayMode { CompactPill, RadialDonut }

internal sealed class Settings
{
    public double WarningSeconds { get; set; } = 2;
    public bool SoundOnExpiry { get; set; }
    public int RespikeAlertSeconds { get; set; } = 5;
    public int FontSizePixels { get; set; } = 28;
    public bool HudEnabled { get; set; } = true;
    public double HudX { get; set; } = .5;
    public double HudY { get; set; } = .72;
    public bool SuppressAlertsInTown { get; set; } = true;
    public bool ShowDepletionBar { get; set; } = true;
    public UiTheme Theme { get; set; } = UiTheme.EberronGold;
    public HudDisplayMode HudMode { get; set; } = HudDisplayMode.CompactPill;
    public double HudOpacity { get; set; } = 0.90;
    public bool ShowSpellPointsBar { get; set; } = true;
    public bool QuickRespikeEnabled { get; set; }
    public int QuickRespikeBar { get; set; }
    public int QuickRespikeSlot { get; set; }
    public Dictionary<int, Reaction> EffectMappings { get; set; } = new();
    public bool AutoHideWhenNotAlchemist { get; set; } = true;
    public int QuickRespikeSpellDid { get; set; } = 0;
    public int CrimsoniteBar { get; set; } = 0;
    public int CrimsoniteSlot { get; set; } = 0;
    public int CrimsoniteSpellDid { get; set; } = 0;
    public int GildleafBar { get; set; } = 0;
    public int GildleafSlot { get; set; } = 0;
    public int GildleafSpellDid { get; set; } = 0;
    public int CeruleiteBar { get; set; } = 0;
    public int CeruleiteSlot { get; set; } = 0;
    public int CeruleiteSpellDid { get; set; } = 0;
    public string QuickRespikeHotkey { get; set; } = "";

    public Settings Copy() => new()
    {
        WarningSeconds = WarningSeconds,
        SoundOnExpiry = SoundOnExpiry,
        RespikeAlertSeconds = RespikeAlertSeconds,
        FontSizePixels = FontSizePixels,
        HudEnabled = HudEnabled,
        HudX = HudX,
        HudY = HudY,
        SuppressAlertsInTown = SuppressAlertsInTown,
        ShowDepletionBar = ShowDepletionBar,
        Theme = Theme,
        HudMode = HudMode,
        HudOpacity = HudOpacity,
        ShowSpellPointsBar = ShowSpellPointsBar,
        QuickRespikeEnabled = QuickRespikeEnabled,
        QuickRespikeBar = QuickRespikeBar,
        QuickRespikeSlot = QuickRespikeSlot,
        EffectMappings = new(EffectMappings),
        AutoHideWhenNotAlchemist = AutoHideWhenNotAlchemist,
        QuickRespikeSpellDid = QuickRespikeSpellDid,
        CrimsoniteBar = CrimsoniteBar,
        CrimsoniteSlot = CrimsoniteSlot,
        CrimsoniteSpellDid = CrimsoniteSpellDid,
        GildleafBar = GildleafBar,
        GildleafSlot = GildleafSlot,
        GildleafSpellDid = GildleafSpellDid,
        CeruleiteBar = CeruleiteBar,
        CeruleiteSlot = CeruleiteSlot,
        CeruleiteSpellDid = CeruleiteSpellDid,
        QuickRespikeHotkey = QuickRespikeHotkey
    };

    public void Validate()
    {
        if (!double.IsFinite(WarningSeconds)) WarningSeconds = 2;
        WarningSeconds = Math.Clamp(WarningSeconds, 0, 10);
        FontSizePixels = Math.Clamp(FontSizePixels, 10, 160);
        RespikeAlertSeconds = Math.Clamp(RespikeAlertSeconds, 0, 60);
        HudX = double.IsFinite(HudX) ? Math.Clamp(HudX, 0, 1) : .5;
        HudY = double.IsFinite(HudY) ? Math.Clamp(HudY, 0, 1) : .72;
        if (!Enum.IsDefined(Theme)) Theme = UiTheme.EberronGold;
        if (!Enum.IsDefined(HudMode)) HudMode = HudDisplayMode.CompactPill;
        HudOpacity = double.IsFinite(HudOpacity) ? Math.Clamp(HudOpacity, 0.25, 1.0) : 0.90;
        QuickRespikeBar = Math.Clamp(QuickRespikeBar, 0, 20);
        QuickRespikeSlot = Math.Clamp(QuickRespikeSlot, 0, 10);
        QuickRespikeSpellDid = Math.Max(0, QuickRespikeSpellDid);
        CrimsoniteBar = Math.Clamp(CrimsoniteBar, 0, 20);
        CrimsoniteSlot = Math.Clamp(CrimsoniteSlot, 0, 10);
        CrimsoniteSpellDid = Math.Max(0, CrimsoniteSpellDid);
        GildleafBar = Math.Clamp(GildleafBar, 0, 20);
        GildleafSlot = Math.Clamp(GildleafSlot, 0, 10);
        GildleafSpellDid = Math.Max(0, GildleafSpellDid);
        CeruleiteBar = Math.Clamp(CeruleiteBar, 0, 20);
        CeruleiteSlot = Math.Clamp(CeruleiteSlot, 0, 10);
        CeruleiteSpellDid = Math.Max(0, CeruleiteSpellDid);
        QuickRespikeHotkey = HotkeyChord.Normalize(QuickRespikeHotkey);
        EffectMappings ??= new();
        foreach (var value in EffectMappings.Values)
            if (!Enum.IsDefined(value)) throw new InvalidDataException("Invalid reaction mapping");
    }
}

internal sealed class SettingsStore
{
    private static readonly HashSet<string> WindowsReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Action<string>? _warn;

    public string DirectoryPath { get; }
    public string ConfigPath => Path.Combine(DirectoryPath, "reaction-timer.json");
    public string CharactersDirectoryPath => Path.Combine(DirectoryPath, "characters");

    public SettingsStore(string directory) : this(directory, null) { }

    public SettingsStore(string directory, Action<string>? warn)
    {
        DirectoryPath = directory;
        _warn = warn;
        Directory.CreateDirectory(directory);
    }

    public static string BuildCharacterKey(string? server, string? characterName)
    {
        string safeChar = SanitizeKeyPart(characterName);
        if (string.IsNullOrEmpty(safeChar)) return "";
        string safeServer = SanitizeKeyPart(server);
        if (string.IsNullOrEmpty(safeServer)) safeServer = "default";
        return $"{safeServer}_{safeChar}";
    }

    public string CharacterConfigPath(string? server, string? characterName)
    {
        string key = BuildCharacterKey(server, characterName);
        return string.IsNullOrEmpty(key) ? ConfigPath : Path.Combine(CharactersDirectoryPath, key + ".json");
    }

    public Settings Load() => LoadFromPath(ConfigPath, static () => new Settings(), saveIfMissing: true);

    public void Save(Settings settings) => WriteAtomic(ConfigPath, settings);

    public Settings LoadForCharacter(string? server, string? characterName)
    {
        string key = BuildCharacterKey(server, characterName);
        if (string.IsNullOrEmpty(key)) return Load();

        Settings shared = Load();
        string charPath = Path.Combine(CharactersDirectoryPath, key + ".json");
        if (!File.Exists(charPath))
        {
            Settings seeded = shared.Copy();
            seeded.Validate();
            WriteAtomic(charPath, seeded);
            return seeded;
        }

        Settings profile = LoadFromPath(charPath, () => shared.Copy(), saveIfMissing: false);
        profile.Theme = shared.Theme;
        return profile;
    }

    public void SaveForCharacter(string? server, string? characterName, Settings settings)
    {
        string key = BuildCharacterKey(server, characterName);
        if (string.IsNullOrEmpty(key))
        {
            Save(settings);
            return;
        }

        settings.Validate();
        string charPath = Path.Combine(CharactersDirectoryPath, key + ".json");
        WriteAtomic(charPath, settings);

        if (File.Exists(ConfigPath))
        {
            Settings shared = Load();
            if (shared.Theme != settings.Theme)
            {
                shared.Theme = settings.Theme;
                WriteAtomic(ConfigPath, shared);
            }
        }
        else
        {
            var shared = new Settings { Theme = settings.Theme };
            WriteAtomic(ConfigPath, shared);
        }
    }

    private Settings LoadFromPath(string path, Func<Settings> fallbackFactory, bool saveIfMissing)
    {
        if (!File.Exists(path))
        {
            Settings defaults = fallbackFactory();
            defaults.Validate();
            if (saveIfMissing) WriteAtomic(path, defaults);
            return defaults;
        }

        try
        {
            string raw = File.ReadAllText(path);
            Settings settings = JsonSerializer.Deserialize<Settings>(raw, Json) ?? new Settings();
            settings.Validate();
            return settings;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            string corruptPath = QuarantineCorrupt(path);
            _warn?.Invoke($"Malformed settings file '{Path.GetFileName(path)}' moved to '{Path.GetFileName(corruptPath)}': {ex.Message}");
            Settings defaults = fallbackFactory();
            defaults.Validate();
            return defaults;
        }
    }

    private static void WriteAtomic(string path, Settings settings)
    {
        settings.Validate();
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        string temporary = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(settings, Json));
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch { }
            throw;
        }
    }

    private static string QuarantineCorrupt(string path)
    {
        string primary = path + ".corrupt";
        if (!File.Exists(primary))
        {
            try
            {
                File.Move(path, primary, overwrite: false);
                return primary;
            }
            catch (IOException)
            {
                // Fall through to PID-qualified corrupt path if primary appeared concurrently.
            }
        }

        string pidPath = $"{path}.{Environment.ProcessId}.corrupt";
        if (!File.Exists(pidPath))
        {
            try
            {
                File.Move(path, pidPath, overwrite: false);
                return pidPath;
            }
            catch (IOException)
            {
                // Fall through to unique fallback below.
            }
        }

        string uniquePath = $"{path}.{Environment.ProcessId}.{Guid.NewGuid():N}.corrupt";
        File.Move(path, uniquePath, overwrite: false);
        return uniquePath;
    }

    private static string SanitizeKeyPart(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var sb = new StringBuilder(Math.Min(value.Length, 64));
        bool lastUnderscore = false;
        foreach (char c in value.Trim())
        {
            if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-')
            {
                sb.Append(c);
                lastUnderscore = false;
            }
            else if (sb.Length > 0 && !lastUnderscore)
            {
                sb.Append('_');
                lastUnderscore = true;
            }
            if (sb.Length >= 64) break;
        }

        string result = sb.ToString().Trim('_');
        if (string.IsNullOrEmpty(result)) return "";
        if (WindowsReservedNames.Contains(result)) result = "_" + result;
        return result;
    }
}

internal static class QuickRespikeResolver
{
    public static bool HasValidHotbar(int bar, int slot) => bar is >= 1 and <= 20 && slot is >= 1 and <= 10;

    public static bool HasTarget((PrimerColor Primer, int Bar, int Slot, int SpellDid, string Source) resolved) =>
        HasValidHotbar(resolved.Bar, resolved.Slot) || resolved.SpellDid > 0;

    public static (PrimerColor Primer, int Bar, int Slot, int SpellDid, string Source) Resolve(
        Settings? settings, Reaction baseStance)
    {
        if (settings is null || !settings.QuickRespikeEnabled)
            return (PrimerColor.None, 0, 0, 0, "disabled");

        PrimerColor opposing = ReactionMatcher.RequiredPrimerColorFor(baseStance);
        if (opposing != PrimerColor.None)
        {
            (int pBar, int pSlot, int pDid) = opposing switch
            {
                PrimerColor.Crimsonite => (settings.CrimsoniteBar, settings.CrimsoniteSlot, settings.CrimsoniteSpellDid),
                PrimerColor.Gildleaf => (settings.GildleafBar, settings.GildleafSlot, settings.GildleafSpellDid),
                PrimerColor.Ceruleite => (settings.CeruleiteBar, settings.CeruleiteSlot, settings.CeruleiteSpellDid),
                _ => (0, 0, 0)
            };

            bool hasHotbar = HasValidHotbar(pBar, pSlot);
            bool hasSpell = pDid > 0;
            if (hasHotbar || hasSpell)
            {
                return (
                    opposing,
                    hasHotbar ? pBar : 0,
                    hasHotbar ? pSlot : 0,
                    hasSpell ? pDid : 0,
                    $"primer:{opposing}");
            }
        }

        bool genericHotbar = HasValidHotbar(settings.QuickRespikeBar, settings.QuickRespikeSlot);
        bool genericSpell = settings.QuickRespikeSpellDid > 0;
        if (genericHotbar || genericSpell)
        {
            return (
                PrimerColor.None,
                genericHotbar ? settings.QuickRespikeBar : 0,
                genericHotbar ? settings.QuickRespikeSlot : 0,
                genericSpell ? settings.QuickRespikeSpellDid : 0,
                "generic");
        }

        return (PrimerColor.None, 0, 0, 0, "unconfigured");
    }
}

internal readonly record struct HotkeyChord(bool Ctrl, bool Alt, bool Shift, string Key)
{
    public bool IsEmpty => string.IsNullOrEmpty(Key);
    public int VirtualKey => IsEmpty ? 0 : VirtualKeyFor(Key);

    public static string Normalize(string? text) =>
        TryParse(text, out var chord) ? chord.ToString() : "";

    public static bool TryParse(string? text, out HotkeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        string trimmed = text.Trim();
        if (trimmed.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("off", StringComparison.OrdinalIgnoreCase))
            return false;

        string[] parts = trimmed.Split('+');
        bool ctrl = false, alt = false, shift = false;
        string? primaryKey = null;

        foreach (string rawPart in parts)
        {
            string token = rawPart.Trim();
            if (token.Length == 0) return false;

            if (token.Equals("ctrl", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("control", StringComparison.OrdinalIgnoreCase))
            {
                if (ctrl) return false;
                ctrl = true;
                continue;
            }
            if (token.Equals("alt", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("menu", StringComparison.OrdinalIgnoreCase))
            {
                if (alt) return false;
                alt = true;
                continue;
            }
            if (token.Equals("shift", StringComparison.OrdinalIgnoreCase))
            {
                if (shift) return false;
                shift = true;
                continue;
            }

            if (primaryKey is not null) return false;
            if (!TryNormalizeKey(token, out string canonical)) return false;
            primaryKey = canonical;
        }

        if (primaryKey is null) return false;
        chord = new HotkeyChord(ctrl, alt, shift, primaryKey);
        return true;
    }

    public bool Matches(bool ctrl, bool alt, bool shift, string? key)
    {
        if (IsEmpty || string.IsNullOrWhiteSpace(key)) return false;
        if (!TryNormalizeKey(key.Trim(), out string canonical)) return false;
        return Ctrl == ctrl && Alt == alt && Shift == shift &&
               string.Equals(Key, canonical, StringComparison.Ordinal);
    }

    public bool MatchesVirtualKey(bool ctrl, bool alt, bool shift, int virtualKey) =>
        !IsEmpty && VirtualKey > 0 &&
        Ctrl == ctrl && Alt == alt && Shift == shift &&
        VirtualKey == virtualKey;

    public override string ToString()
    {
        if (IsEmpty) return "";
        var sb = new StringBuilder(16);
        if (Ctrl) sb.Append("Ctrl+");
        if (Alt) sb.Append("Alt+");
        if (Shift) sb.Append("Shift+");
        sb.Append(Key);
        return sb.ToString();
    }

    private static bool TryNormalizeKey(string token, out string canonical)
    {
        canonical = "";
        if (token.Length == 1)
        {
            char c = char.ToUpperInvariant(token[0]);
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'))
            {
                canonical = c.ToString();
                return true;
            }
            switch (token[0])
            {
                case '~':
                case '`':
                    canonical = "Tilde";
                    return true;
                case '-':
                    canonical = "Minus";
                    return true;
                case '=':
                    canonical = "Equals";
                    return true;
                default:
                    return false;
            }
        }

        if ((token[0] == 'F' || token[0] == 'f') &&
            int.TryParse(token.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int fNum) &&
            fNum is >= 1 and <= 24)
        {
            canonical = "F" + fNum.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (token.StartsWith("numpad", StringComparison.OrdinalIgnoreCase) && token.Length == 7 &&
            token[6] is >= '0' and <= '9')
        {
            canonical = "Num" + token[6];
            return true;
        }

        if (token.StartsWith("num", StringComparison.OrdinalIgnoreCase) && token.Length == 4 &&
            token[3] is >= '0' and <= '9')
        {
            canonical = "Num" + token[3];
            return true;
        }

        switch (token.ToUpperInvariant())
        {
            case "SPACE": canonical = "Space"; return true;
            case "TAB": canonical = "Tab"; return true;
            case "ENTER":
            case "RETURN": canonical = "Enter"; return true;
            case "BACKSPACE":
            case "BACK": canonical = "Backspace"; return true;
            case "INSERT":
            case "INS": canonical = "Insert"; return true;
            case "DELETE":
            case "DEL": canonical = "Delete"; return true;
            case "HOME": canonical = "Home"; return true;
            case "END": canonical = "End"; return true;
            case "PAGEUP":
            case "PGUP": canonical = "PageUp"; return true;
            case "PAGEDOWN":
            case "PGDN": canonical = "PageDown"; return true;
            case "UP": canonical = "Up"; return true;
            case "DOWN": canonical = "Down"; return true;
            case "LEFT": canonical = "Left"; return true;
            case "RIGHT": canonical = "Right"; return true;
            case "TILDE":
            case "OEM3": canonical = "Tilde"; return true;
            case "MINUS": canonical = "Minus"; return true;
            case "EQUALS": canonical = "Equals"; return true;
            default: return false;
        }
    }

    private static int VirtualKeyFor(string canonical)
    {
        if (canonical.Length == 1)
        {
            char c = canonical[0];
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) return c;
        }
        if (canonical.Length >= 2 && canonical[0] == 'F' &&
            int.TryParse(canonical.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int fNum) &&
            fNum is >= 1 and <= 24)
            return 0x70 + (fNum - 1);
        if (canonical.Length == 4 && canonical.StartsWith("Num", StringComparison.Ordinal) &&
            canonical[3] is >= '0' and <= '9')
            return 0x60 + (canonical[3] - '0');
        return canonical switch
        {
            "Space" => 0x20,
            "Tab" => 0x09,
            "Enter" => 0x0D,
            "Backspace" => 0x08,
            "Insert" => 0x2D,
            "Delete" => 0x2E,
            "Home" => 0x24,
            "End" => 0x23,
            "PageUp" => 0x21,
            "PageDown" => 0x22,
            "Up" => 0x26,
            "Down" => 0x28,
            "Left" => 0x25,
            "Right" => 0x27,
            "Tilde" => 0xC0,
            "Minus" => 0xBD,
            "Equals" => 0xBB,
            _ => 0
        };
    }
}

internal static class SettingsInput
{
    public static bool TryFontSize(string text, out int value) =>
        int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value) && value >= 10 && value <= 160;
}
