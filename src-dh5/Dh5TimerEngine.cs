using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using VoK.Sdk;
using VoK.Sdk.Ddo;
using VoK.Sdk.Ddo.Enums;
using VoK.Sdk.Events;
using VoK.Sdk.Properties;

namespace VoK.ReactionTimer;

internal sealed record EffectInfo(int Did, string Name, double? Duration, double LastSeen);
internal sealed record EffectMessage(int Kind, int Id = 0, int Did = 0, double? Duration = null,
    double Remaining = 0, bool Paused = false, double ReceivedAt = 0);

internal sealed record Dh5HudSnapshot(
    TimerView View,
    int? SpellPointsCurrent,
    int? SpellPointsMax,
    ulong? CharacterId,
    bool InTown,
    int SettingsRevision,
    int? AlchemistLevel = null,
    Reaction EngineStance = Reaction.Any,
    PrimerColor MostRecentPrimer = PrimerColor.None,
    Reaction? PredictedNextSpike = null,
    string? CharacterName = null);

internal sealed record DetectedPrimerSlot(
    PrimerColor Color,
    int Bar,
    int Slot,
    int SpellDid,
    string SpellName,
    string Source);

internal sealed record PrimerScanResult(
    DetectedPrimerSlot? Crimsonite,
    DetectedPrimerSlot? Gildleaf,
    DetectedPrimerSlot? Ceruleite,
    int HotbarSlotsScanned,
    int SpellbookSpellsScanned)
{
    public int FoundCount =>
        (Crimsonite is not null ? 1 : 0) +
        (Gildleaf is not null ? 1 : 0) +
        (Ceruleite is not null ? 1 : 0);
}

internal sealed class Dh5TimerEngine : IDisposable
{
    private const uint MbIconExclamation = 0x00000030u;
    private const int SaveDebounceMs = 250;
    private const uint ActionSpellModifier2FlagsPropertyId = 0x1000A810u;
    private const uint SpellModifier2TypesPropertyId = 0x1000A815u;
    private const uint SpellMasterPropertyId = 0x100011CBu;
    private const uint UsageUsableActionPropertyId = 0x10001AE9u;
    private const uint ActionNamePropertyId = 0x10001A56u;

    private static readonly uint[] AlchemistHydrationPropertyIds =
    {
        AlchemistPropertyIds.CharacterAlchemistLevelPropertyId,
        AlchemistPropertyIds.CharacterIsAlchemistGreenPropertyId,
        AlchemistPropertyIds.CharacterIsAlchemistPurplePropertyId,
        AlchemistPropertyIds.CharacterIsAlchemistOrangePropertyId,
        AlchemistPropertyIds.CharacterMostRecentSpellColorPropertyId,
        AlchemistPropertyIds.AlchemistBlueCountPropertyId,
        AlchemistPropertyIds.AlchemistRedCountPropertyId,
        AlchemistPropertyIds.AlchemistYellowCountPropertyId
    };

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MessageBeep(uint uType);

    private sealed record PendingSave(Settings Settings, string? Server, string? CharacterName, string CharacterKey);

    private readonly IDdoGameDataProvider _data;
    private readonly IDdoEventProvider _eventsProvider;
    private readonly SettingsStore _store;
    private Settings _settings;
    private Settings _publishedSettings;
    private readonly TimerState _state = new();
    private readonly object _gate = new();
    private readonly object _diskLock = new();
    private readonly object _logLock = new();
    private readonly ConcurrentDictionary<string, double> _lastCategoryLog = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<EffectMessage> _events = new();
    private readonly Dictionary<int, (string Name, double RetryAt)> _names = new();
    private readonly Dictionary<int, EffectInfo> _effects = new();
    private EffectInfo[] _publishedEffects = Array.Empty<EffectInfo>();
    private readonly System.Threading.Timer _timer;
    private readonly System.Threading.Timer _saveTimer;
    private PendingSave? _pendingSave;
    private volatile bool _disposed;
    private int _tickRunning;
    private int _hotkeyHeld;
    private double _nextScan;
    private ulong? _character;
    private bool _inTown;
    private int? _spCurrent;
    private int? _spMax;
    private int? _alchemistLevel;
    private Reaction _engineStance = Reaction.Any;
    private PrimerColor _mostRecentPrimer = PrimerColor.None;
    private Reaction? _predictedNextSpike;
    private string? _characterName;
    private string? _activeServer;
    private string? _activeCharacterName;
    private string _activeCharacterKey = "";
    private ulong _activeProfileCharacterId;
    private long _lastSoundAlarm = -1;
    private int _settingsRevision;
    private bool _chatRegistered;
    private long _frameSteps;
    private Dh5HudSnapshot _snapshot;

    internal static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    internal string Folder => _store.DirectoryPath;
    internal int SettingsRevision => Volatile.Read(ref _settingsRevision);
    internal long FrameSteps => Volatile.Read(ref _frameSteps);
    internal bool ChatCommandRegistered => _chatRegistered;
    internal string ActiveCharacterKey => Volatile.Read(ref _activeCharacterKey);
    internal volatile bool HotkeyCaptureActive;

    public Dh5TimerEngine(IDdoGameDataProvider data, IDdoEventProvider eventsProvider, string folder)
    {
        _data = data;
        _eventsProvider = eventsProvider;
        _store = new SettingsStore(folder, msg => LogRateLimited("settings-store", msg));
        try { _settings = _store.Load(); }
        catch (Exception e) { _settings = new(); LogRateLimited("settings-load", e); }
        _publishedSettings = _settings.Copy();
        _state.SetTownState(false, _settings.SuppressAlertsInTown);
        _snapshot = new(
            new TimerView(TimerMode.Waiting, Reaction.Any, null, 12, false, 0, "Waiting for effect data"),
            null, null, null, false, 0);

        eventsProvider.OnEffectExpress.AddHandler(e => Enqueue(e.EffectId.HasValue
            ? new(1, e.EffectId.Value, e.EffectDid, e.Duration, ReceivedAt: Now) : new(5)));
        eventsProvider.OnEffectSuppress.AddHandler(id => Enqueue(new(2, id)));
        eventsProvider.OnEffectUpdateDuration.AddHandler(e => Enqueue(new(3, e.EffectId,
            Duration: e.OriginalDuration, Remaining: e.RemainingSeconds, Paused: e.IsPaused, ReceivedAt: Now)));
        eventsProvider.OnLogin.AddHandler(_ => Enqueue(new(4)));
        eventsProvider.OnLogout.AddHandler(() => Enqueue(new(6)));

        try
        {
            eventsProvider.KeyDown?.AddHandler(HandleKeyDownAsync);
            eventsProvider.KeyUp?.AddHandler(HandleKeyUpAsync);
        }
        catch (Exception e)
        {
            LogRateLimited("hotkey-register", e);
        }

        try
        {
            _chatRegistered = eventsProvider.OnChatCommand.AddHandler("alch", HandleChatCommandAsync);
        }
        catch (Exception e)
        {
            LogRateLimited("chat-register", e);
        }

        _saveTimer = new System.Threading.Timer(_ => FlushPendingSave(), null, Timeout.Infinite, Timeout.Infinite);
        _timer = new System.Threading.Timer(_ => _ = TickAsync(), null, 0, 100);
        Log($"Started DH5 v{typeof(Dh5Plugin).Assembly.GetName().Version}; in-frame ImGui HUD; VoK.Sdk 5.3.0.0.");
    }

    internal void NoteFrameStep() => Interlocked.Increment(ref _frameSteps);

    private Task Enqueue(EffectMessage message)
    {
        if (!_disposed && _events.Count < 2048) _events.Enqueue(message);
        return Task.CompletedTask;
    }

    // Lock-free, allocation-free read of the immutable published settings snapshot.
    internal Settings ReadSettingsSnapshot() => Volatile.Read(ref _publishedSettings);

    // Lock-free copy for callers that plan to mutate and pass back to SaveSettings().
    internal Settings GetSettings() => ReadSettingsSnapshot().Copy();

    internal void SaveSettings(Settings settings)
    {
        Settings published = settings.Copy();
        published.Validate();

        lock (_gate)
        {
            if (_disposed) return;
            bool mappingsChanged = _settings.EffectMappings.Count != published.EffectMappings.Count ||
                _settings.EffectMappings.Any(x => !published.EffectMappings.TryGetValue(x.Key, out var r) || r != x.Value);
            bool hotkeyChanged = !string.Equals(_settings.QuickRespikeHotkey, published.QuickRespikeHotkey, StringComparison.Ordinal);
            _settings = published;
            Volatile.Write(ref _publishedSettings, published);
            if (hotkeyChanged) Interlocked.Exchange(ref _hotkeyHeld, 0);
            _state.SetTownState(_inTown, _settings.SuppressAlertsInTown);
            int rev = Interlocked.Increment(ref _settingsRevision);
            if (mappingsChanged) { _state.Reset(_character.HasValue); _nextScan = 0; }
            TimerView view = _state.Read(Now);
            Reaction? predicted = ReactionMatcher.PredictNextSpikeReaction(view.BaseStance, _mostRecentPrimer);
            _predictedNextSpike = predicted;
            Volatile.Write(ref _snapshot, _snapshot with { View = view, SettingsRevision = rev, PredictedNextSpike = predicted });
            SchedulePendingSaveLocked(published.Copy(), _activeServer, _activeCharacterName, _activeCharacterKey);
        }
    }

    internal void SavePosition(double x, double y)
    {
        lock (_gate)
        {
            if (_disposed) return;
            Settings updated = _settings.Copy();
            updated.HudX = x;
            updated.HudY = y;
            updated.Validate();
            _settings = updated;
            Volatile.Write(ref _publishedSettings, updated);
            int rev = Interlocked.Increment(ref _settingsRevision);
            Volatile.Write(ref _snapshot, _snapshot with { SettingsRevision = rev });
            SchedulePendingSaveLocked(updated.Copy(), _activeServer, _activeCharacterName, _activeCharacterKey);
        }
    }

    internal void ResetHudLayout()
    {
        lock (_gate)
        {
            if (_disposed) return;
            Settings updated = _settings.Copy();
            updated.HudX = 0.5;
            updated.HudY = 0.72;
            updated.FontSizePixels = 28;
            updated.HudOpacity = 0.90;
            updated.HudEnabled = true;
            updated.Validate();
            _settings = updated;
            Volatile.Write(ref _publishedSettings, updated);
            int rev = Interlocked.Increment(ref _settingsRevision);
            Volatile.Write(ref _snapshot, _snapshot with { SettingsRevision = rev });
            SchedulePendingSaveLocked(updated.Copy(), _activeServer, _activeCharacterName, _activeCharacterKey);
        }
    }

    // Must be called under _gate so _settings, _activeCharacterKey, _disposed, and _pendingSave stay atomic.
    private void SchedulePendingSaveLocked(Settings snapshot, string? server, string? charName, string charKey)
    {
        if (_disposed) return;
        Volatile.Write(ref _pendingSave, new PendingSave(snapshot, server, charName, charKey));
        try
        {
            _saveTimer.Change(SaveDebounceMs, Timeout.Infinite);
        }
        catch (ObjectDisposedException)
        {
            // Dispose() flushes synchronously after releasing _gate.
        }
    }

    internal void FlushPendingSave()
    {
        lock (_diskLock)
        {
            PendingSave? pending = Interlocked.Exchange(ref _pendingSave, null);
            if (pending is null) return;
            try
            {
                if (!string.IsNullOrEmpty(pending.CharacterKey))
                    _store.SaveForCharacter(pending.Server, pending.CharacterName, pending.Settings);
                else
                    _store.Save(pending.Settings);
            }
            catch (Exception ex)
            {
                LogRateLimited("settings-save", ex);
            }
        }
    }

    // Lock-free read of the immutable published effects snapshot.
    internal EffectInfo[] GetEffects() => Volatile.Read(ref _publishedEffects);

    internal Dh5HudSnapshot Snapshot() => Volatile.Read(ref _snapshot);

    internal bool TryInvokeQuickRespike(out string message)
    {
        Settings s = ReadSettingsSnapshot();
        if (!s.QuickRespikeEnabled)
        {
            message = "Quick Re-Spike is disabled. Enable it in the Quick-Cast tab first.";
            return false;
        }

        Dh5HudSnapshot snap = Snapshot();
        var resolved = QuickRespikeResolver.Resolve(s, snap.View.BaseStance);
        if (!QuickRespikeResolver.HasTarget(resolved))
        {
            string needed = ReactionMatcher.NextPrimerFor(snap.View.BaseStance) ?? "primer";
            message = $"Quick Re-Spike not configured for {needed} (set Bar/Slot or Spell DID in Quick-Cast tab).";
            return false;
        }

        string primerPrefix = resolved.Primer != PrimerColor.None ? $"{resolved.Primer} " : "";

        if (QuickRespikeResolver.HasValidHotbar(resolved.Bar, resolved.Slot))
        {
            uint bar = (uint)(resolved.Bar - 1);
            uint slot = (uint)(resolved.Slot - 1);
            try
            {
                bool ok = _data.InvokeHotbar(bar, slot, null);
                message = ok
                    ? $"Queued {primerPrefix}Quick Re-Spike (Bar {resolved.Bar}, Slot {resolved.Slot})."
                    : $"Game declined {primerPrefix}Quick Re-Spike (Bar {resolved.Bar}, Slot {resolved.Slot}).";
                return ok;
            }
            catch (Exception e)
            {
                LogRateLimited("invoke-hotbar", e);
                message = "Quick Re-Spike failed: " + e.Message;
                return false;
            }
        }

        if (resolved.SpellDid > 0)
        {
            try
            {
                ulong selfId = snap.CharacterId ?? _data.GetCurrentCharacterId() ?? 0UL;
                _data.InvokeAction((uint)resolved.SpellDid, selfId);
                message = $"Queued {primerPrefix}Quick Re-Spike (Spell DID {resolved.SpellDid}).";
                return true;
            }
            catch (Exception e)
            {
                LogRateLimited("invoke-action", e);
                message = "Quick Re-Spike failed: " + e.Message;
                return false;
            }
        }

        message = "Quick Re-Spike target unavailable.";
        return false;
    }

    internal PrimerScanResult ScanForPrimerSpells()
    {
        DetectedPrimerSlot? crimsonite = null;
        DetectedPrimerSlot? gildleaf = null;
        DetectedPrimerSlot? ceruleite = null;
        int hotbarScanned = 0;
        int spellbookScanned = 0;

        try
        {
            IHotbarSlot[]? hotbars = _data.GetHotbarMap();
            if (hotbars is not null)
            {
                foreach (IHotbarSlot slot in hotbars
                    .Where(h => h is not null && h.ReferenceDid > 0 && h.ItemIid == 0 && h.ShortcutType != 18 && h.Bar < 20 && h.Slot < 10)
                    .OrderBy(h => h.Bar)
                    .ThenBy(h => h.Slot))
                {
                    ++hotbarScanned;
                    PrimerColor color = ClassifyPrimerWeenie(slot.ReferenceDid, out string spellName);
                    if (color == PrimerColor.None) continue;
                    int bar1 = (int)slot.Bar + 1;
                    int slot1 = (int)slot.Slot + 1;
                    int did = unchecked((int)slot.ReferenceDid);
                    if (did <= 0) continue;

                    switch (color)
                    {
                        case PrimerColor.Crimsonite when crimsonite is null:
                            crimsonite = new(color, bar1, slot1, did, spellName, "hotbar");
                            break;
                        case PrimerColor.Gildleaf when gildleaf is null:
                            gildleaf = new(color, bar1, slot1, did, spellName, "hotbar");
                            break;
                        case PrimerColor.Ceruleite when ceruleite is null:
                            ceruleite = new(color, bar1, slot1, did, spellName, "hotbar");
                            break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            LogRateLimited("primer-scan-hotbar", ex);
        }

        if (crimsonite is null || gildleaf is null || ceruleite is null)
        {
            try
            {
                IReadOnlyList<ISpellbook>? books = _data.GetSpellbooks();
                if (books is not null)
                {
                    foreach (ISpellbook book in books)
                    {
                        if (book is null) continue;
                        IEnumerable<uint> candidates = (book.PreparedSpells ?? Array.Empty<uint>())
                            .Concat(book.KnownSpells ?? Array.Empty<uint>());
                        foreach (uint rawDid in candidates)
                        {
                            if (rawDid == 0) continue;
                            int did = unchecked((int)rawDid);
                            if (did <= 0) continue;
                            ++spellbookScanned;
                            PrimerColor color = ClassifyPrimerWeenie(rawDid, out string spellName);
                            if (color == PrimerColor.None) continue;

                            switch (color)
                            {
                                case PrimerColor.Crimsonite when crimsonite is null:
                                    crimsonite = new(color, 0, 0, did, spellName, "spellbook");
                                    break;
                                case PrimerColor.Gildleaf when gildleaf is null:
                                    gildleaf = new(color, 0, 0, did, spellName, "spellbook");
                                    break;
                                case PrimerColor.Ceruleite when ceruleite is null:
                                    ceruleite = new(color, 0, 0, did, spellName, "spellbook");
                                    break;
                            }

                            if (crimsonite is not null && gildleaf is not null && ceruleite is not null)
                                break;
                        }
                        if (crimsonite is not null && gildleaf is not null && ceruleite is not null)
                            break;
                    }
                }
            }
            catch (Exception ex)
            {
                LogRateLimited("primer-scan-spellbook", ex);
            }
        }

        return new PrimerScanResult(crimsonite, gildleaf, ceruleite, hotbarScanned, spellbookScanned);
    }

    private PrimerColor ClassifyPrimerWeenie(uint did, out string spellName)
    {
        spellName = "";
        try
        {
            uint curDid = did;
            HashSet<uint>? visited = null;
            for (int hop = 0; hop <= 3 && curDid != 0; hop++)
            {
                IPropertyCollection? props = _data.GetWeenieProperties(curDid);
                if (props is null) break;

                string hopName = ExtractWeenieName(curDid, props);
                if (string.IsNullOrWhiteSpace(spellName) && !string.IsNullOrWhiteSpace(hopName))
                    spellName = hopName;

                PrimerColor fromFlags = ClassifyPrimerFromModifier2Flags(props);
                if (fromFlags != PrimerColor.None) return fromFlags;

                PrimerColor fromName = ReactionMatcher.ClassifyPrimerSpellName(hopName);
                if (fromName != PrimerColor.None) return fromName;

                uint nextDid = ReadWeenieLinkDid(props, SpellMasterPropertyId)
                    ?? ReadWeenieLinkDid(props, UsageUsableActionPropertyId)
                    ?? 0u;
                if (nextDid == 0u || nextDid == curDid) break;
                visited ??= new HashSet<uint> { did };
                if (!visited.Add(nextDid)) break;
                curDid = nextDid;
            }
            return PrimerColor.None;
        }
        catch (Exception ex)
        {
            LogRateLimited("primer-classify", ex);
            return PrimerColor.None;
        }
    }

    private static uint? ReadWeenieLinkDid(IPropertyCollection props, uint propertyId)
    {
        uint? direct = props.GetUInt32PropertyValue(propertyId);
        if (direct is > 0) return direct.Value;

        IUInt32Property? propIdProp = props.GetPropertyIdProperty(propertyId);
        if (propIdProp?.UInt32Value is > 0) return propIdProp.UInt32Value.Value;

        int? i32 = props.GetInt32PropertyValue(propertyId);
        if (i32 is > 0) return unchecked((uint)i32.Value);

        IProperty? raw = props.GetProperty(propertyId);
        if (raw is not null)
        {
            if (raw is IUInt32Property u && u.UInt32Value is > 0) return u.UInt32Value.Value;
            if (raw is IInt32Property i && i.Int32Value is > 0) return unchecked((uint)i.Int32Value.Value);
            if (raw.Value is uint uv && uv > 0) return uv;
            if (raw.Value is int iv && iv > 0) return unchecked((uint)iv);
            if (raw.RawUInt32 > 0) return raw.RawUInt32;
        }
        return null;
    }

    private static PrimerColor ClassifyPrimerFromModifier2Flags(IPropertyCollection props)
    {
        static PrimerColor FromBitField(IBitFieldProperty? bf)
        {
            if (bf is null) return PrimerColor.None;
            if (bf.HasEnumFlag((uint)Spell_Modifier2Flags.AlchemistRed)) return PrimerColor.Crimsonite;
            if (bf.HasEnumFlag((uint)Spell_Modifier2Flags.AlchemistYellow)) return PrimerColor.Gildleaf;
            if (bf.HasEnumFlag((uint)Spell_Modifier2Flags.AlchemistBlue)) return PrimerColor.Ceruleite;
            if (bf.Values is not null)
            {
                foreach (string v in bf.Values)
                {
                    if (string.Equals(v, nameof(Spell_Modifier2Flags.AlchemistRed), StringComparison.OrdinalIgnoreCase))
                        return PrimerColor.Crimsonite;
                    if (string.Equals(v, nameof(Spell_Modifier2Flags.AlchemistYellow), StringComparison.OrdinalIgnoreCase))
                        return PrimerColor.Gildleaf;
                    if (string.Equals(v, nameof(Spell_Modifier2Flags.AlchemistBlue), StringComparison.OrdinalIgnoreCase))
                        return PrimerColor.Ceruleite;
                }
            }
            return PrimerColor.None;
        }

        static PrimerColor FromEnumProp(IEnumProperty? ep)
        {
            if (ep is null) return PrimerColor.None;
            string s = ep.EnumString ?? "";
            if (s.Contains("AlchemistRed", StringComparison.OrdinalIgnoreCase)) return PrimerColor.Crimsonite;
            if (s.Contains("AlchemistYellow", StringComparison.OrdinalIgnoreCase)) return PrimerColor.Gildleaf;
            if (s.Contains("AlchemistBlue", StringComparison.OrdinalIgnoreCase)) return PrimerColor.Ceruleite;
            if ((ep.EnumType ?? "").Contains("Spell_Modifier2Flags", StringComparison.OrdinalIgnoreCase))
            {
                return ep.RawUInt32 switch
                {
                    (uint)Spell_Modifier2Flags.AlchemistRed => PrimerColor.Crimsonite,
                    (uint)Spell_Modifier2Flags.AlchemistYellow => PrimerColor.Gildleaf,
                    (uint)Spell_Modifier2Flags.AlchemistBlue => PrimerColor.Ceruleite,
                    _ => PrimerColor.None
                };
            }
            return PrimerColor.None;
        }

        PrimerColor direct = FromBitField(props.GetBitFieldProperty(ActionSpellModifier2FlagsPropertyId));
        if (direct != PrimerColor.None) return direct;
        direct = FromBitField(props.GetBitFieldProperty(SpellModifier2TypesPropertyId));
        if (direct != PrimerColor.None) return direct;

        IReadOnlyList<IProperty>? list = props.Properties;
        if (list is null) return PrimerColor.None;
        foreach (IProperty? p in list)
        {
            if (p is null) continue;
            if (p is IBitFieldProperty bf)
            {
                bool matchesType = (bf.EnumType ?? "").Contains("Spell_Modifier2Flags", StringComparison.OrdinalIgnoreCase) ||
                    (p.PropertyName ?? "").Contains("Modifier2", StringComparison.OrdinalIgnoreCase) ||
                    p.PropertyId is ActionSpellModifier2FlagsPropertyId or SpellModifier2TypesPropertyId;
                if (matchesType)
                {
                    PrimerColor c = FromBitField(bf);
                    if (c != PrimerColor.None) return c;
                }
            }
            else if (p is IEnumProperty ep)
            {
                bool matchesType = (ep.EnumType ?? "").Contains("Spell_Modifier2Flags", StringComparison.OrdinalIgnoreCase) ||
                    (p.PropertyName ?? "").Contains("Modifier2", StringComparison.OrdinalIgnoreCase);
                if (matchesType)
                {
                    PrimerColor c = FromEnumProp(ep);
                    if (c != PrimerColor.None) return c;
                }
            }
        }
        return PrimerColor.None;
    }

    internal static void PlayExpirySound()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { _ = MessageBeep(MbIconExclamation); }
        catch (Exception) { /* Non-fatal audio notification failure. */ }
    }

    private Task HandleKeyDownAsync(HotKeyEventArgs args)
    {
        if (_disposed || HotkeyCaptureActive || args is null || args.Key <= 0 || args.KeyUp || args.Win)
            return Task.CompletedTask;
        Settings s = ReadSettingsSnapshot();
        if (!s.QuickRespikeEnabled || string.IsNullOrEmpty(s.QuickRespikeHotkey)) return Task.CompletedTask;
        if (!HotkeyChord.TryParse(s.QuickRespikeHotkey, out var chord)) return Task.CompletedTask;
        if (!chord.MatchesVirtualKey(args.Control, args.Alt, args.Shift, args.Key)) return Task.CompletedTask;
        if (Interlocked.CompareExchange(ref _hotkeyHeld, 1, 0) == 0)
        {
            TryInvokeQuickRespike(out _);
        }
        return Task.CompletedTask;
    }

    private Task HandleKeyUpAsync(HotKeyEventArgs args)
    {
        if (_disposed || args is null) return Task.CompletedTask;
        if (Volatile.Read(ref _hotkeyHeld) == 0) return Task.CompletedTask;
        Settings s = ReadSettingsSnapshot();
        if (!HotkeyChord.TryParse(s.QuickRespikeHotkey, out var chord) || args.Key == chord.VirtualKey)
        {
            Interlocked.Exchange(ref _hotkeyHeld, 0);
        }
        return Task.CompletedTask;
    }

    private Task HandleChatCommandAsync(IChatCommand command)
    {
        if (_disposed) return Task.CompletedTask;
        try
        {
            string rest = (command?.Rest ?? "").Trim();
            string[] parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string sub = parts.Length > 0 ? parts[0].ToLowerInvariant() : "help";
            switch (sub)
            {
                case "status":
                {
                    var snap = Snapshot();
                    var v = snap.View;
                    string stateText = HudPresentation.Text(v, false);
                    string alchLvText = snap.AlchemistLevel.HasValue
                        ? $" | Alch Lv: {snap.AlchemistLevel.Value}"
                        : "";
                    string stanceText = v.BaseStance != Reaction.Any
                        ? $" | Stance: {v.BaseStance} (next: {ReactionMatcher.NextPrimerFor(v.BaseStance)})"
                        : "";
                    string engineStanceText = snap.EngineStance != Reaction.Any
                        ? $" | Engine Stance: {snap.EngineStance}"
                        : "";
                    string predictedText = snap.PredictedNextSpike.HasValue
                        ? $" | Next Spike: {snap.PredictedNextSpike.Value}"
                        : "";
                    string spText = snap.SpellPointsCurrent.HasValue && snap.SpellPointsMax is > 0
                        ? $" | SP: {snap.SpellPointsCurrent}/{snap.SpellPointsMax}"
                        : "";
                    PrintChat($"Status: {stateText}{alchLvText}{stanceText}{engineStanceText}{predictedText}{spText}");
                    break;
                }
                case "warn":
                {
                    if (parts.Length < 2 || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) || !double.IsFinite(sec))
                    {
                        PrintChat("Usage: /alch warn <0-10>");
                        break;
                    }
                    var s = GetSettings();
                    s.WarningSeconds = Math.Clamp(sec, 0, 10);
                    SaveSettings(s);
                    PrintChat($"Warning threshold set to {s.WarningSeconds:0.0}s.");
                    break;
                }
                case "hud":
                {
                    var s = GetSettings();
                    string arg = parts.Length > 1 ? parts[1].ToLowerInvariant() : "toggle";
                    if (arg == "on") s.HudEnabled = true;
                    else if (arg == "off") s.HudEnabled = false;
                    else if (arg == "pill") { s.HudEnabled = true; s.HudMode = HudDisplayMode.CompactPill; }
                    else if (arg == "donut") { s.HudEnabled = true; s.HudMode = HudDisplayMode.RadialDonut; }
                    else s.HudEnabled = !s.HudEnabled;
                    SaveSettings(s);
                    PrintChat($"HUD {(s.HudEnabled ? "enabled" : "hidden")} ({s.HudMode}).");
                    break;
                }
                case "autohide":
                {
                    var s = GetSettings();
                    string arg = parts.Length > 1 ? parts[1].ToLowerInvariant() : "toggle";
                    s.AutoHideWhenNotAlchemist = arg switch
                    {
                        "on" => true,
                        "off" => false,
                        _ => !s.AutoHideWhenNotAlchemist
                    };
                    SaveSettings(s);
                    PrintChat($"Auto-hide idle HUD on non-Alchemist characters: {(s.AutoHideWhenNotAlchemist ? "ON" : "OFF")}.");
                    break;
                }
                case "town":
                {
                    var s = GetSettings();
                    string arg = parts.Length > 1 ? parts[1].ToLowerInvariant() : "toggle";
                    s.SuppressAlertsInTown = arg switch
                    {
                        "on" => true,
                        "off" => false,
                        _ => !s.SuppressAlertsInTown
                    };
                    SaveSettings(s);
                    PrintChat($"Town/shrine alert suppression: {(s.SuppressAlertsInTown ? "ON" : "OFF")}.");
                    break;
                }
                case "respike":
                {
                    TryInvokeQuickRespike(out string msg);
                    PrintChat(msg);
                    break;
                }
                case "theme":
                {
                    if (parts.Length < 2 || !UiThemePalettes.TryParse(parts[1], out var parsedTheme))
                    {
                        PrintChat("Usage: /alch theme <eberron|cannith|feywild>");
                        break;
                    }
                    var s = GetSettings();
                    s.Theme = parsedTheme;
                    SaveSettings(s);
                    PrintChat($"Theme set to {UiThemePalettes.DisplayName(parsedTheme)}.");
                    break;
                }
                case "reset":
                {
                    ResetHudLayout();
                    PrintChat("HUD position, font size (28px), and opacity (90%) reset to defaults.");
                    break;
                }
                default:
                    PrintChat("Commands: /alch status | /alch warn <sec> | /alch hud [on|off|pill|donut] | /alch autohide [on|off] | /alch town [on|off] | /alch theme <eberron|cannith|feywild> | /alch respike | /alch reset");
                    break;
            }
        }
        catch (Exception e)
        {
            LogRateLimited("chat-command", e);
        }
        return Task.CompletedTask;
    }

    private void PrintChat(string message)
    {
        try
        {
            _data.Print($"<RGB=#E2B75B>Alch Reaction Timer:</RGB> {message}");
        }
        catch (Exception ex)
        {
            LogRateLimited("chat-print", ex);
        }
    }

    // Non-reentrant async tick: awaits batched 2-wave frame-marshaled SDK calls BEFORE taking _gate.
    internal async Task TickAsync()
    {
        if (_disposed || Interlocked.CompareExchange(ref _tickRunning, 1, 0) != 0) return;
        try
        {
            if (_disposed) return;
            double now = Now;
            bool shouldScan;
            lock (_gate) shouldScan = now >= _nextScan;

            ulong? character = null;
            bool? inTown = null;
            int? spCurrent = null;
            int? spMax = null;
            int? alchemistLevel = null;
            Reaction engineStance = Reaction.Any;
            PrimerColor mostRecentPrimer = PrimerColor.None;
            string? characterName = null;
            string? serverName = null;
            IActiveEffect[]? activeEntries = null;
            Exception? scanError = null;

            if (shouldScan)
            {
                try
                {
                    character = _data.GetCurrentCharacterId();
                    if (character.HasValue && character.Value != 0)
                    {
                        // Wave 1: launch InTownAsync() and GetCurrentCharacterAsync() concurrently BEFORE awaiting.
                        Task<bool?> inTownTask = SafeInTownAsync();
                        Task<IEntity?> charTask = SafeGetCurrentCharacterAsync();
                        await Task.WhenAll(inTownTask, charTask).ConfigureAwait(false);
                        inTown = await inTownTask.ConfigureAwait(false);
                        IEntity? me = await charTask.ConfigureAwait(false);

                        string? fetchedName = null;
                        if (me is not null && !me.IsDeleted)
                        {
                            // Wave 2: hydrate all 8 DDO Alchemist properties (and character name concurrently if blank).
                            Task<bool> hydrateTask = SafeUpdatePropertiesAsync(me, AlchemistHydrationPropertyIds);
                            bool hydratedOk;
                            if (string.IsNullOrWhiteSpace(me.Name))
                            {
                                Task<string?> nameTask = SafeGetCurrentCharacterNameAsync();
                                await Task.WhenAll(hydrateTask, nameTask).ConfigureAwait(false);
                                hydratedOk = await hydrateTask.ConfigureAwait(false);
                                fetchedName = await nameTask.ConfigureAwait(false);
                            }
                            else
                            {
                                hydratedOk = await hydrateTask.ConfigureAwait(false);
                            }

                            if (!me.IsDeleted)
                            {
                                spCurrent = me.SpellPoints_Current;
                                spMax = me.SpellPoints_Max;
                                characterName = !string.IsNullOrWhiteSpace(me.Name) ? me.Name : fetchedName;

                                IPropertyCollection? combined = SafeGetCombinedProperties(me);
                                // DDO property tables are sparse: 0x1000BBE1 is omitted when AlchemistLevel == 0.
                                // Only default absent 0x1000BBE1 to 0 when hydration succeeded on a live entity.
                                int? rawAlchLevel = ReadEntityIntProperty(me, combined, AlchemistPropertyIds.CharacterAlchemistLevelPropertyId);
                                alchemistLevel = rawAlchLevel ?? (hydratedOk ? 0 : null);

                                bool? isOrange = ReadEntityBoolProperty(me, combined, AlchemistPropertyIds.CharacterIsAlchemistOrangePropertyId);
                                bool? isPurple = ReadEntityBoolProperty(me, combined, AlchemistPropertyIds.CharacterIsAlchemistPurplePropertyId);
                                bool? isGreen = ReadEntityBoolProperty(me, combined, AlchemistPropertyIds.CharacterIsAlchemistGreenPropertyId);
                                if (isOrange.HasValue || isPurple.HasValue || isGreen.HasValue)
                                {
                                    engineStance = ReactionMatcher.EvaluateEngineStance(
                                        isOrange == true, isPurple == true, isGreen == true);
                                }

                                int? mostRecentRaw = ReadEntityIntProperty(me, combined, AlchemistPropertyIds.CharacterMostRecentSpellColorPropertyId);
                                mostRecentPrimer = ReactionMatcher.PrimerColorFromPropertyValue(mostRecentRaw);
                            }
                        }
                        else
                        {
                            characterName = await SafeGetCurrentCharacterNameAsync().ConfigureAwait(false);
                        }

                        serverName = SafeGetServerName();
                        var active = _data.GetActiveEffects();
                        if (active is null) throw new InvalidOperationException("Active effects not available");
                        activeEntries = active.Values.ToArray();
                    }
                }
                catch (Exception ex)
                {
                    scanError = ex;
                }
            }

            if (_disposed) return;

            // Per-character settings resolution outside _gate (never perform disk I/O under _gate).
            if (shouldScan && scanError is null)
            {
                string currentKey;
                ulong currentProfileCharId;
                lock (_gate)
                {
                    currentKey = _activeCharacterKey;
                    currentProfileCharId = _activeProfileCharacterId;
                }

                if (character.HasValue && character.Value != 0)
                {
                    string charKey = SettingsStore.BuildCharacterKey(serverName, characterName);
                    if (!string.IsNullOrEmpty(charKey))
                    {
                        if (!string.Equals(charKey, currentKey, StringComparison.Ordinal) ||
                            currentProfileCharId != character.Value)
                        {
                            FlushPendingSave();
                            Settings? loaded = LoadCharacterSettingsOutsideGate(serverName, characterName);
                            if (loaded is not null)
                            {
                                ApplyCharacterSettings(loaded, serverName, characterName, charKey, character.Value);
                            }
                        }
                    }
                    else if (!string.IsNullOrEmpty(currentKey) && currentProfileCharId != 0 && currentProfileCharId != character.Value)
                    {
                        // Swapped to a different character whose name is still loading: flush prior profile
                        // and revert to shared root settings so edits during loading never bleed into the old profile.
                        FlushPendingSave();
                        Settings shared = LoadSharedSettingsOutsideGate() ?? new Settings();
                        ApplyCharacterSettings(shared, null, null, "", 0UL);
                    }
                }
                else if (!string.IsNullOrEmpty(currentKey) || currentProfileCharId != 0)
                {
                    // Logged out: flush character profile first, then reload shared root reaction-timer.json
                    // so character-specific settings never bleed into root or the next character.
                    FlushPendingSave();
                    Settings shared = LoadSharedSettingsOutsideGate() ?? new Settings();
                    ApplyCharacterSettings(shared, null, null, "", 0UL);
                }
            }

            if (_disposed) return;

            bool playSound = false;
            lock (_gate)
            {
                if (_disposed) return;
                now = Now;
                bool effectsDirty = false;
                while (_events.TryDequeue(out var e))
                {
                    if (e.Kind == 4 || e.Kind == 6)
                    {
                        _state.Reset(e.Kind == 4);
                        _effects.Clear();
                        effectsDirty = true;
                        _names.Clear();
                        _character = null;
                        _inTown = false;
                        _spCurrent = null;
                        _spMax = null;
                        _alchemistLevel = null;
                        _engineStance = Reaction.Any;
                        _mostRecentPrimer = PrimerColor.None;
                        _predictedNextSpike = null;
                        _characterName = null;
                        _state.SetTownState(false, _settings.SuppressAlertsInTown);
                        _nextScan = e.Kind == 4 ? now + .25 : (string.IsNullOrEmpty(_activeCharacterKey) ? now + 1 : 0);
                        continue;
                    }
                    if (e.Kind == 5) { _nextScan = 0; continue; }
                    if (e.Kind == 2) { _state.Remove(e.Id); continue; }
                    if (e.Kind == 3)
                    {
                        double left = e.Paused ? e.Remaining : Math.Max(0, e.Remaining - (now - e.ReceivedAt));
                        _state.Update(e.Id, left, e.Duration ?? 12, e.Paused, now);
                        continue;
                    }
                    string name = NameFor(e.Did, now);
                    Remember(e.Did, name, e.Duration, now);
                    effectsDirty = true;
                    if (ReactionMatcher.MatchBaseStance(name, e.Duration) is { } baseStance)
                        _state.SetBaseStance(baseStance);
                    var reaction = Match(e.Did, name, e.Duration);
                    if (reaction is null) continue;
                    double duration = e.Duration is > 0 and <= 120 ? e.Duration.Value : 12;
                    _state.Apply(e.Id, e.Did, reaction.Value, Math.Max(0, duration - (now - e.ReceivedAt)),
                        duration, false, e.Duration is null or <= 0, now, refresh: true);
                }

                if (shouldScan)
                {
                    _nextScan = now + 1;
                    if (scanError is not null)
                    {
                        if (effectsDirty) PublishEffectsLocked();
                        var errView = new TimerView(TimerMode.Error, Reaction.Any, null, 12, false,
                            _snapshot.View.Alarm, "Effect data unavailable • retrying");
                        Volatile.Write(ref _snapshot, _snapshot with { View = errView, SettingsRevision = _settingsRevision });
                        LogRateLimited("sdk-read", scanError);
                        return;
                    }

                    ReconcileScan(now, character, inTown, spCurrent, spMax, alchemistLevel, engineStance, mostRecentPrimer, characterName, activeEntries);
                    effectsDirty = true;
                }

                if (effectsDirty) PublishEffectsLocked();

                TimerView view = _state.Read(now);
                Reaction? predicted = ReactionMatcher.PredictNextSpikeReaction(view.BaseStance, _mostRecentPrimer);
                _predictedNextSpike = predicted;

                bool townQuiet = view.InTown && _settings.SuppressAlertsInTown;
                if (!townQuiet && _lastSoundAlarm >= 0 && view.Alarm > _lastSoundAlarm &&
                    _settings.SoundOnExpiry && view.Mode == TimerMode.Expired)
                {
                    playSound = true;
                }
                _lastSoundAlarm = view.Alarm;
                Volatile.Write(ref _snapshot, new Dh5HudSnapshot(
                    view, _spCurrent, _spMax, _character, _inTown, _settingsRevision,
                    _alchemistLevel, _engineStance, _mostRecentPrimer, predicted, _characterName));
            }

            if (playSound) PlayExpirySound();
        }
        catch (Exception e)
        {
            LogRateLimited("tick", e);
        }
        finally
        {
            Interlocked.Exchange(ref _tickRunning, 0);
        }
    }

    private async Task<bool?> SafeInTownAsync()
    {
        try { return await _data.InTownAsync().ConfigureAwait(false); }
        catch (Exception ex) { LogRateLimited("in-town", ex); return null; }
    }

    private async Task<IEntity?> SafeGetCurrentCharacterAsync()
    {
        try { return await _data.GetCurrentCharacterAsync().ConfigureAwait(false); }
        catch (Exception ex) { LogRateLimited("get-character", ex); return null; }
    }

    private async Task<bool> SafeUpdatePropertiesAsync(IEntity entity, uint[] propertyIds)
    {
        try
        {
            await entity.UpdateProperties(propertyIds).ConfigureAwait(false);
            return !entity.IsDeleted;
        }
        catch (Exception ex)
        {
            LogRateLimited("hydrate-properties", ex);
            return false;
        }
    }

    private async Task<string?> SafeGetCurrentCharacterNameAsync()
    {
        try { return await _data.GetCurrentCharacterNameAsync().ConfigureAwait(false); }
        catch (Exception ex) { LogRateLimited("get-character-name", ex); return null; }
    }

    private string? SafeGetServerName()
    {
        try { return _data.GetServerName(); }
        catch (Exception ex) { LogRateLimited("get-server-name", ex); return null; }
    }

    private IPropertyCollection? SafeGetCombinedProperties(IEntity entity)
    {
        try { return entity.GetCombinedPropertyCollection(); }
        catch (Exception ex) { LogRateLimited("combined-properties", ex); return null; }
    }

    private Settings? LoadSharedSettingsOutsideGate()
    {
        lock (_diskLock)
        {
            try
            {
                return _store.Load();
            }
            catch (Exception ex)
            {
                LogRateLimited("shared-settings-load", ex);
                return null;
            }
        }
    }

    private Settings? LoadCharacterSettingsOutsideGate(string? server, string? characterName)
    {
        lock (_diskLock)
        {
            try
            {
                return _store.LoadForCharacter(server, characterName);
            }
            catch (Exception ex)
            {
                LogRateLimited("character-settings-load", ex);
                return null;
            }
        }
    }

    private void ApplyCharacterSettings(Settings loaded, string? server, string? characterName, string charKey, ulong profileCharacterId)
    {
        Settings copy = loaded.Copy();
        copy.Validate();
        lock (_gate)
        {
            if (_disposed) return;
            bool mappingsChanged = _settings.EffectMappings.Count != copy.EffectMappings.Count ||
                _settings.EffectMappings.Any(x => !copy.EffectMappings.TryGetValue(x.Key, out var r) || r != x.Value);
            bool hotkeyChanged = !string.Equals(_settings.QuickRespikeHotkey, copy.QuickRespikeHotkey, StringComparison.Ordinal);
            _settings = copy;
            Volatile.Write(ref _publishedSettings, copy);
            if (hotkeyChanged) Interlocked.Exchange(ref _hotkeyHeld, 0);
            _activeServer = server;
            _activeCharacterName = characterName;
            _activeProfileCharacterId = profileCharacterId;
            Volatile.Write(ref _activeCharacterKey, charKey);
            _state.SetTownState(_inTown, _settings.SuppressAlertsInTown);
            int rev = Interlocked.Increment(ref _settingsRevision);
            if (mappingsChanged) { _state.Reset(_character.HasValue); _nextScan = 0; }
            Volatile.Write(ref _snapshot, _snapshot with { SettingsRevision = rev });
        }
    }

    private int? ReadEntityIntProperty(IEntity entity, IPropertyCollection? combined, uint propertyId)
    {
        IProperty? prop = null;
        try { prop = entity.GetProperty(propertyId); }
        catch (Exception ex) { LogRateLimited("entity-prop-int", ex); }
        prop ??= combined?.GetProperty(propertyId);

        if (prop is not null)
        {
            if (prop is IInt32Property i32 && i32.Int32Value.HasValue) return i32.Int32Value.Value;
            if (prop is IUInt32Property u32 && u32.UInt32Value.HasValue) return unchecked((int)u32.UInt32Value.Value);
            if (prop is IByteProperty bp) return bp.ByteValue;
            if (prop.Value is int iv) return iv;
            if (prop.Value is uint uv) return unchecked((int)uv);
            if (prop.Value is long lv) return unchecked((int)lv);
            if (prop.Value is byte bv) return bv;
            if (prop.Value is bool b) return b ? 1 : 0;
            if (prop.Value is Enum ev) return Convert.ToInt32(ev, CultureInfo.InvariantCulture);
            if (prop is IEnumProperty) return unchecked((int)prop.RawUInt32);
        }

        if (combined is not null)
        {
            int? i32Val = combined.GetInt32PropertyValue(propertyId);
            if (i32Val.HasValue) return i32Val.Value;
            uint? u32Val = combined.GetUInt32PropertyValue(propertyId);
            if (u32Val.HasValue) return unchecked((int)u32Val.Value);
            byte? bVal = combined.GetBytePropertyValue(propertyId);
            if (bVal.HasValue) return bVal.Value;
        }
        return null;
    }

    private bool? ReadEntityBoolProperty(IEntity entity, IPropertyCollection? combined, uint propertyId)
    {
        IProperty? prop = null;
        try { prop = entity.GetProperty(propertyId); }
        catch (Exception ex) { LogRateLimited("entity-prop-bool", ex); }
        prop ??= combined?.GetProperty(propertyId);

        if (prop is not null)
        {
            if (prop.Value is bool b) return b;
            if (prop is IByteProperty bp) return bp.ByteValue != 0;
            if (prop is IInt32Property i32 && i32.Int32Value.HasValue) return i32.Int32Value.Value != 0;
            if (prop is IUInt32Property u32 && u32.UInt32Value.HasValue) return u32.UInt32Value.Value != 0;
            if (prop.Value is byte bv) return bv != 0;
            if (prop.Value is int iv) return iv != 0;
            if (prop.Value is uint uv) return uv != 0;
            return prop.RawUInt32 != 0;
        }

        if (combined is not null)
        {
            byte? bVal = combined.GetBytePropertyValue(propertyId);
            if (bVal.HasValue) return bVal.Value != 0;
            int? i32Val = combined.GetInt32PropertyValue(propertyId);
            if (i32Val.HasValue) return i32Val.Value != 0;
            uint? u32Val = combined.GetUInt32PropertyValue(propertyId);
            if (u32Val.HasValue) return u32Val.Value != 0;
        }
        return null;
    }

    private void ReconcileScan(
        double now,
        ulong? character,
        bool? inTown,
        int? spCurrent,
        int? spMax,
        int? alchemistLevel,
        Reaction engineStance,
        PrimerColor mostRecentPrimer,
        string? characterName,
        IActiveEffect[]? entries)
    {
        if (character != _character)
        {
            _state.Reset(character.HasValue && character != 0);
            _effects.Clear();
            _names.Clear();
            _character = character;
            _inTown = false;
            _spCurrent = null;
            _spMax = null;
            _alchemistLevel = null;
            _engineStance = Reaction.Any;
            _mostRecentPrimer = PrimerColor.None;
            _predictedNextSpike = null;
            _characterName = null;
        }
        if (!character.HasValue || character == 0)
        {
            _state.Reset(false);
            return;
        }

        if (inTown.HasValue) _inTown = inTown.Value;
        _spCurrent = spCurrent;
        _spMax = spMax;
        _alchemistLevel = alchemistLevel;
        _engineStance = engineStance;
        _mostRecentPrimer = mostRecentPrimer;
        if (!string.IsNullOrWhiteSpace(characterName)) _characterName = characterName;
        _state.SetTownState(_inTown, _settings.SuppressAlertsInTown);

        if (entries is null) return;
        var ids = new HashSet<int>();
        Reaction? detectedBaseStance = null;
        foreach (var effect in entries)
        {
            ids.Add(effect.EffectId);
            string name = NameFor(effect.EffectDid, now);
            double? dur = effect.Duration.HasValue ? (double)effect.Duration.Value : null;
            Remember(effect.EffectDid, name, dur, now);
            if (ReactionMatcher.MatchBaseStance(name, dur) is { } stance)
                detectedBaseStance = stance;
            bool pausedChanged = false;
            if (_state.Contains(effect.EffectId))
            {
                pausedChanged = _state.IsPaused(effect.EffectId) != effect.IsPaused;
                if (!pausedChanged) continue;
            }
            var reaction = Match(effect.EffectDid, name, dur);
            if (reaction is null) continue;

            double? remaining = CalculateRemaining(effect);
            if (effect.IsPaused) remaining = null;
            _state.Apply(effect.EffectId, effect.EffectDid, reaction.Value, remaining,
                dur is > 0 ? dur.Value : 12, effect.IsPaused, false, now, refresh: pausedChanged);
        }

        // Prefer authoritative non-Any DDO engine stance over string-matched base stance.
        Reaction effectiveStance = engineStance != Reaction.Any
            ? engineStance
            : (detectedBaseStance ?? Reaction.Any);
        _state.SetBaseStance(effectiveStance);
        _predictedNextSpike = ReactionMatcher.PredictNextSpikeReaction(effectiveStance, mostRecentPrimer);

        _state.Retain(ids);
        foreach (var did in _effects.Where(x => now - x.Value.LastSeen > 60).Select(x => x.Key).ToArray())
            _effects.Remove(did);
    }

    private void PublishEffectsLocked()
    {
        EffectInfo[] snapshot = _effects.Count == 0
            ? Array.Empty<EffectInfo>()
            : _effects.Values.OrderByDescending(x => x.LastSeen).ToArray();
        Volatile.Write(ref _publishedEffects, snapshot);
    }

    // Drift-free mid-spike attach using DH 5's IActiveEffect.Expiration and Created properties.
    private static double? CalculateRemaining(IActiveEffect effect)
    {
        DateTime? expiry = effect.Expiration;
        if (expiry.HasValue && expiry.Value != DateTime.MaxValue)
        {
            var wallNow = expiry.Value.Kind == DateTimeKind.Utc ? DateTime.UtcNow : DateTime.Now;
            return Math.Max(0, (expiry.Value - wallNow).TotalSeconds);
        }
        if (effect.Duration is > 0 && effect.Created != default && effect.Created != DateTime.MinValue)
        {
            var wallNow = effect.Created.Kind == DateTimeKind.Utc ? DateTime.UtcNow : DateTime.Now;
            double elapsed = Math.Max(0, (wallNow - effect.Created).TotalSeconds);
            return Math.Max(0, effect.Duration.Value - elapsed);
        }
        return null;
    }

    private Reaction? Match(int did, string name, double? duration) =>
        _settings.EffectMappings.TryGetValue(did, out var mapped) ? mapped : ReactionMatcher.Match(name, duration);

    private void Remember(int did, string name, double? duration, double now) =>
        _effects[did] = new(did, name, duration, now);

    private string ResolveStringInfoText(IStringInfoProperty sip, uint did, IPropertyCollection props)
    {
        if (sip.IsLiteral && !string.IsNullOrWhiteSpace(sip.Text))
            return sip.Text;
        string result = sip.GetText(_data.PropertyMaster, did, props) ?? "";
        if (string.IsNullOrWhiteSpace(result) && sip.Table.HasValue && sip.Key.HasValue && _data.PropertyMaster is not null)
            result = _data.PropertyMaster.GetString(sip.Table.Value, sip.Key.Value) ?? "";
        if (string.IsNullOrWhiteSpace(result) && !string.IsNullOrWhiteSpace(sip.Text))
            result = sip.Text;
        return result;
    }

    private string ExtractWeenieName(uint did, IPropertyCollection? props)
    {
        if (props is null) return "";

        IStringInfoProperty? actionNameProp = props.GetStringInfoProperty(ActionNamePropertyId);
        if (actionNameProp is not null)
        {
            string actionName = ResolveStringInfoText(actionNameProp, did, props);
            if (!string.IsNullOrWhiteSpace(actionName)) return actionName;
        }

        IReadOnlyList<IProperty>? list = props.Properties;
        if (list is null) return "";
        foreach (var p in list)
        {
            if (p is null) continue;
            bool isNameProp = p.PropertyId == ActionNamePropertyId ||
                (p.PropertyName ?? "").Contains("Name", StringComparison.OrdinalIgnoreCase);
            if (!isNameProp) continue;

            string result = "";
            if (p is IStringInfoProperty sip)
                result = ResolveStringInfoText(sip, did, props);
            else if (p is IStringProperty sp)
                result = sp.StringValue ?? "";
            if (!string.IsNullOrWhiteSpace(result)) return result;
        }
        return "";
    }

    private string NameFor(int did, double now)
    {
        if (_names.TryGetValue(did, out var cache) && now < cache.RetryAt) return cache.Name;
        string result = "";
        try
        {
            var props = _data.GetWeenieProperties(unchecked((uint)did));
            result = ExtractWeenieName(unchecked((uint)did), props);
        }
        catch (Exception ex)
        {
            LogRateLimited("weenie-name", ex);
        }
        if (_names.Count > 4096) _names.Clear();
        _names[did] = (result, string.IsNullOrWhiteSpace(result) ? now + 5 : double.PositiveInfinity);
        return result;
    }

    internal string ExportDiagnostics()
    {
        string path = Path.Combine(Folder, "reaction-timer-effects.json");
        var payload = new
        {
            PluginVersion = typeof(Dh5Plugin).Assembly.GetName().Version?.ToString() ?? "0.0.0.0",
            Host = "DH5",
            ActiveCharacterKey = ActiveCharacterKey,
            Snapshot = Snapshot(),
            Effects = GetEffects(),
            Settings = GetSettings()
        };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(payload,
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    internal void LogRateLimited(string category, Exception ex, double minIntervalSeconds = 15.0) =>
        LogRateLimited(category, $"{ex.GetType().Name}: {ex.Message}", minIntervalSeconds);

    internal void LogRateLimited(string category, string message, double minIntervalSeconds = 15.0)
    {
        double now = Now;
        if (_lastCategoryLog.Count > 128) _lastCategoryLog.Clear();
        if (_lastCategoryLog.TryGetValue(category, out double last) && now - last < minIntervalSeconds)
            return;
        _lastCategoryLog[category] = now;
        Log($"[{category}] {message}");
    }

    private void Log(string message)
    {
        lock (_logLock)
        {
            try
            {
                string path = Path.Combine(Folder, "reaction-timer.log");
                if (File.Exists(path) && new FileInfo(path).Length > 256 * 1024)
                    File.Move(path, path + ".previous", true);
                File.AppendAllText(path, $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}Z {message}{Environment.NewLine}");
            }
            catch (Exception) { /* Logging must never crash the plugin. */ }
        }
    }

    public void Dispose()
    {
        bool unregisterChat;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            unregisterChat = _chatRegistered;
            _chatRegistered = false;
            _timer.Dispose();
            _saveTimer.Dispose();
            while (_events.TryDequeue(out _)) { }
            _effects.Clear();
            PublishEffectsLocked();
            _state.Reset(false);
            Volatile.Write(ref _snapshot, _snapshot with { View = _state.Read(Now) });
        }

        // Flush any debounced settings save synchronously before returning from Dispose().
        FlushPendingSave();

        if (unregisterChat)
        {
            try { _eventsProvider.OnChatCommand.RemoveHandler("alch"); }
            catch (Exception ex) { LogRateLimited("chat-unregister", ex); }
        }
    }
}
