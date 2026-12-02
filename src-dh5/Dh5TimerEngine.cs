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
    double Remaining = 0, bool Paused = false, double ReceivedAt = 0, double? ApplicationTimestamp = null);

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
    private const int MaxEmptySeedChecks = 3;
    private const int MaxEffectsCacheEntries = 512;
    private const uint ActionSpellModifier2FlagsPropertyId = 0x1000A810u;
    private const uint SpellModifier2TypesPropertyId = 0x1000A815u;
    private const uint SpellPropertyId = 0x100011AFu;
    private const uint UsageUsableActionPropertyId = 0x10001AE9u;
    private const uint SpellMasterPropertyId = 0x100011CBu;
    private const uint SpellArrayPropertyId = 0x100011ADu;
    private const uint SpellSelectorPropertyId = 0x10002CB1u;
    private const uint SpellChoiceArrayPropertyId = 0x10002CB2u;
    private const uint FeatGrantedSpellPropertyId = 0x1000354Du;
    private const uint FeatGrantedSpellsArrayPropertyId = 0x100087D6u;
    private const uint FeatBaseFeatPropertyId = 0x10001809u;
    private const uint EnhancementCellFeatPropertyId = 0x10005CFDu;
    private const uint EnhancementCellFeatArrayPropertyId = 0x10005CFBu;
    private const uint FeatPropertyId = 0x10001801u;
    private const uint FeatActivePropertyId = 0x10001808u;
    private const uint ActionIsActivePropertyId = 0x10001AE6u;
    private const uint NamePropertyId = 0x0000011Cu;
    private const uint NameQualifiedPropertyId = 0x100018AAu;
    private const uint ActionNamePropertyId = 0x10001A56u;
    private const uint EffectNamePropertyId = 0x1000048Du;
    private const uint AdvancementSpellPropertyId = 0x100012E8u;
    private const uint AdvancementGrsSpellTrainedPropertyId = 0x100025BDu;
    private const uint StartingSpellPreparedEntryPropertyId = 0x10001891u;
    private const uint AdvancementSpellArrayPropertyId = 0x10001529u;
    private const uint GrantedFeatPropertyId = 0x10001516u;
    private const uint AdvancementFeatPropertyId = 0x100012EBu;
    private const uint AdvancementGrsFeatTrainedPropertyId = 0x100025BEu;
    private const uint CooldownTimer1PropertyId = 0x10001DCAu;
    private const uint CooldownTimer2PropertyId = 0x10001DC6u;
    private const uint CooldownTimer3PropertyId = 0x10001DC7u;
    private const int MaxPrimerClassifyHops = 6;
    private const int MaxPrimerClassifyNodes = 32;
    private const int MaxCooldownTimerCacheEntries = 256;
    private const int MaxItemActionDidCacheEntries = 256;
    private const int MaxItemResolveAttempts = 5;
    private const int MaxLearnedCooldownTimerEntries = 64;
    private const uint CooldownTimerPropertyType = 13u;
    private const double CooldownReadinessToleranceSeconds = 0.05;
    private const double MaxLearnedCooldownDurationSeconds = 3600.0;
    private const int CooldownLearnFirstProbeDelayMs = 300;
    private const int CooldownLearnSecondProbeDelayMs = 1000;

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
    private readonly object _primerCacheLock = new();
    private readonly Dictionary<uint, uint[]> _cooldownTimerCache = new();
    private readonly Dictionary<ulong, uint> _itemActionDidCache = new();
    private readonly Dictionary<ulong, int> _itemResolveFailures = new();
    private readonly ConcurrentDictionary<(int Bar1, int Slot1, uint ActionDid), uint[]> _learnedCooldownTimers = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly object _learnProbeLock = new();
    private CancellationTokenSource? _activeLearnProbeCts;
    private long _learnSessionEpoch;
    private IReadOnlyDictionary<uint, double> _publishedTimerExpiries = new Dictionary<uint, double>();
    private ICharacter? _cachedBuildData;
    private ulong _cachedBuildDataCharId;
    private IHotbarSlot[]? _cachedHotbarMap;
    private bool _hotbarMapDirty = true;
    private int _emptyHotbarChecksRemaining = MaxEmptySeedChecks;
    private double _nextEmptyHotbarRetryAt;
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
    private ulong _effectsSeededForCharId;
    private int _emptySeedChecksRemaining = MaxEmptySeedChecks;
    private bool _forceEffectRescan;
    private Reaction _eventBaseStance = Reaction.Any;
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
            ? new(1, e.EffectId.Value, e.EffectDid, e.Duration, ReceivedAt: Now, ApplicationTimestamp: e.ApplicationTimestamp) : new(5)));
        eventsProvider.OnEffectSuppress.AddHandler(id => Enqueue(new(2, id)));
        eventsProvider.OnEffectUpdateDuration.AddHandler(e => Enqueue(new(3, e.EffectId,
            Duration: e.OriginalDuration, Remaining: e.RemainingSeconds, Paused: e.IsPaused, ReceivedAt: Now)));
        eventsProvider.OnLogin.AddHandler(_ => Enqueue(new(4)));
        eventsProvider.OnLogout.AddHandler(() => Enqueue(new(6)));

        try
        {
            eventsProvider.OnHotbarChange?.AddHandler(_ =>
            {
                InvalidateHotbarCache();
                return Task.CompletedTask;
            });
        }
        catch (Exception e)
        {
            LogRateLimited("hotbar-event-register", e);
        }

        try
        {
            eventsProvider.OnHotbarUsage?.AddHandler(HandleHotbarUsageAsync);
        }
        catch (Exception e)
        {
            LogRateLimited("hotbar-usage-register", e);
        }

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

    internal void RequestEffectRescan()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _forceEffectRescan = true;
            _nextScan = 0;
        }
    }

    // Handles negative ApplicationTimestamp elapsed offsets cleanly without ever subtracting GetServerTimestamp().
    internal static double ComputeExpressRemaining(double duration, double? applicationTimestamp, double queueDelaySeconds)
    {
        double safeDuration = double.IsFinite(duration) && duration > 0.0 ? duration : 12.0;
        double elapsed = double.IsFinite(queueDelaySeconds) && queueDelaySeconds > 0.0 ? queueDelaySeconds : 0.0;
        if (applicationTimestamp.HasValue && double.IsFinite(applicationTimestamp.Value) && applicationTimestamp.Value < 0.0)
        {
            elapsed += -applicationTimestamp.Value;
        }
        return Math.Clamp(safeDuration - elapsed, 0.0, safeDuration);
    }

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
            if (mappingsChanged)
            {
                _state.Reset(_character.HasValue);
                _eventBaseStance = Reaction.Any;
                _forceEffectRescan = true;
                _nextScan = 0;
            }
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

        // Proactive DH5 Cooldown Spec readiness check: avoid blindly invoking a cooling-down primer.
        if (TryGetTargetCooldownRemaining(resolved.Bar, resolved.Slot, resolved.SpellDid, out double primaryRem))
        {
            bool hasGenericFallback = resolved.Primer != PrimerColor.None &&
                (QuickRespikeResolver.HasValidHotbar(s.QuickRespikeBar, s.QuickRespikeSlot) || s.QuickRespikeSpellDid > 0) &&
                !IsSameTarget(resolved.Bar, resolved.Slot, resolved.SpellDid, s.QuickRespikeBar, s.QuickRespikeSlot, s.QuickRespikeSpellDid);

            if (hasGenericFallback && !TryGetTargetCooldownRemaining(s.QuickRespikeBar, s.QuickRespikeSlot, s.QuickRespikeSpellDid, out _))
            {
                return InvokeResolvedTarget(
                    s.QuickRespikeBar, s.QuickRespikeSlot, s.QuickRespikeSpellDid,
                    snap.CharacterId,
                    $"{resolved.Primer} on cooldown ({primaryRem.ToString("0.0", CultureInfo.InvariantCulture)}s); fallback ",
                    out message);
            }

            string cdPrefix = resolved.Primer != PrimerColor.None ? $"{resolved.Primer} " : "";
            message = $"{cdPrefix}Quick Re-Spike on cooldown ({primaryRem.ToString("0.0", CultureInfo.InvariantCulture)}s remaining).";
            return false;
        }

        string primerPrefix = resolved.Primer != PrimerColor.None ? $"{resolved.Primer} " : "";
        return InvokeResolvedTarget(resolved.Bar, resolved.Slot, resolved.SpellDid, snap.CharacterId, primerPrefix, out message);
    }

    private static bool IsSameTarget(int barA, int slotA, int didA, int barB, int slotB, int didB)
    {
        bool hotbarA = QuickRespikeResolver.HasValidHotbar(barA, slotA);
        bool hotbarB = QuickRespikeResolver.HasValidHotbar(barB, slotB);
        if (hotbarA && hotbarB)
            return barA == barB && slotA == slotB;
        if (!hotbarA && !hotbarB && didA > 0 && didB > 0)
            return didA == didB;
        return false;
    }

    private bool InvokeResolvedTarget(int bar1, int slot1, int spellDid, ulong? characterId, string labelPrefix, out string message)
    {
        if (QuickRespikeResolver.HasValidHotbar(bar1, slot1))
        {
            uint bar = (uint)(bar1 - 1);
            uint slot = (uint)(slot1 - 1);
            try
            {
                bool ok = _data.InvokeHotbar(bar, slot, null);
                if (ok)
                {
                    uint actionDid = LookupTargetActionDid(bar1, slot1, spellDid);
                    ScheduleCooldownLearnProbe(bar1, slot1, actionDid);
                }
                message = ok
                    ? $"Queued {labelPrefix}Quick Re-Spike (Bar {bar1}, Slot {slot1})."
                    : $"Game declined {labelPrefix}Quick Re-Spike (Bar {bar1}, Slot {slot1}).";
                return ok;
            }
            catch (Exception e)
            {
                LogRateLimited("invoke-hotbar", e);
                message = "Quick Re-Spike failed: " + e.Message;
                return false;
            }
        }

        if (spellDid > 0)
        {
            try
            {
                ulong selfId = characterId ?? _data.GetCurrentCharacterId() ?? 0UL;
                _data.InvokeAction((uint)spellDid, selfId);
                ScheduleCooldownLearnProbe(0, 0, unchecked((uint)spellDid));
                message = $"Queued {labelPrefix}Quick Re-Spike (Spell DID {spellDid}).";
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

    internal uint[] ResolveCooldownTimerPropertyIds(uint actionDid)
    {
        if (actionDid == 0u) return Array.Empty<uint>();
        lock (_primerCacheLock)
        {
            if (_cooldownTimerCache.TryGetValue(actionDid, out uint[]? cached))
                return cached;
        }

        uint[] resolved = ComputeCooldownTimerPropertyIds(actionDid);
        lock (_primerCacheLock)
        {
            if (_cooldownTimerCache.Count >= MaxCooldownTimerCacheEntries)
                _cooldownTimerCache.Clear();
            _cooldownTimerCache[actionDid] = resolved;
        }
        return resolved;
    }

    private uint[] ComputeCooldownTimerPropertyIds(uint actionDid) =>
        ComputeCooldownTimerPropertyIdsCore(actionDid, SafeGetWeenieProperties(actionDid));

    private uint[] ComputeCooldownTimerPropertyIdsCore(uint actionDid, IPropertyCollection? baseProps)
    {
        try
        {
            // Strict DH5 Cooldown Spec + live DDO .dat SLA precedence:
            // 1. Item / Usable Action links: 0x10001AE9 -> its 0x100011CB, then 0x100011AF -> its 0x100011CB
            // 2. Direct 0x100011CB Spell_Master -> Base actionDid (preserves active SLA Feat's own 0x10001DCA Timer1, e.g. 0x70032CDE -> 0x1000BEE9)
            // 3. Enhancement / Feat wrapper chain: 0x10005CFD / 0x10005CFB / 0x10001801 / 0x10001809 Feat_BaseFeat (up to 4 hops, e.g. 0x70032CAE -> 0x70032CDE)
            // 4. Spell_Selector / Spell_Choice_Array & GrantedSpell / Spell_Array fallback (never clobbering earlier SLA Timer1).
            var candidates = new List<uint>(12);
            var seen = new HashSet<uint>();
            void AddCandidate(uint id)
            {
                if (id != 0u && seen.Add(id))
                    candidates.Add(id);
            }

            if (baseProps is not null)
            {
                uint? usableAction = ReadPropertyIdRef(baseProps, UsageUsableActionPropertyId);
                if (usableAction is > 0u)
                {
                    AddCandidate(usableAction.Value);
                    IPropertyCollection? uProps = SafeGetWeenieProperties(usableAction.Value);
                    if (uProps is not null)
                    {
                        uint? uMaster = ReadPropertyIdRef(uProps, SpellMasterPropertyId);
                        if (uMaster is > 0u) AddCandidate(uMaster.Value);
                    }
                }

                uint? spellLink = ReadPropertyIdRef(baseProps, SpellPropertyId);
                if (spellLink is > 0u)
                {
                    AddCandidate(spellLink.Value);
                    IPropertyCollection? sProps = SafeGetWeenieProperties(spellLink.Value);
                    if (sProps is not null)
                    {
                        uint? sMaster = ReadPropertyIdRef(sProps, SpellMasterPropertyId);
                        if (sMaster is > 0u) AddCandidate(sMaster.Value);
                    }
                }

                uint? directMaster = ReadPropertyIdRef(baseProps, SpellMasterPropertyId);
                if (directMaster is > 0u) AddCandidate(directMaster.Value);

                AddCandidate(actionDid);

                // Walk Enhancement cell & Feat_BaseFeat chain BEFORE GrantedSpell so SLA Timer1 is never overwritten by the spellbook spell's Timer1.
                var featChain = new List<(uint Did, IPropertyCollection Props)>(6) { (actionDid, baseProps) };
                var featSeen = new HashSet<uint> { actionDid };
                var featQueue = new Queue<(uint Did, IPropertyCollection Props, int Depth)>();
                featQueue.Enqueue((actionDid, baseProps, 0));
                var linkScratch = new List<uint>(8);

                while (featQueue.Count > 0 && featChain.Count < 12)
                {
                    var (_, curProps, depth) = featQueue.Dequeue();
                    if (depth >= 4) continue;
                    foreach (uint linkPid in new[] { EnhancementCellFeatPropertyId, EnhancementCellFeatArrayPropertyId, FeatPropertyId, FeatBaseFeatPropertyId })
                    {
                        linkScratch.Clear();
                        ExtractPropertyDids(curProps, linkPid, linkScratch, maxItems: 8);
                        foreach (uint nextFeatDid in linkScratch)
                        {
                            if (nextFeatDid == 0u || !featSeen.Add(nextFeatDid)) continue;
                            AddCandidate(nextFeatDid);
                            IPropertyCollection? nfProps = SafeGetWeenieProperties(nextFeatDid);
                            if (nfProps is not null)
                            {
                                featChain.Add((nextFeatDid, nfProps));
                                featQueue.Enqueue((nextFeatDid, nfProps, depth + 1));
                            }
                        }
                    }
                }

                // Helper to append Spell_Selector (0x10002CB1) -> Spell_Master and Spell_Choice_Array (0x10002CB2) choices -> Spell_Master.
                var choiceScratch = new List<uint>(8);
                void AddSelectorAndChoices(IPropertyCollection sourceProps)
                {
                    uint? selectorDid = ReadPropertyIdRef(sourceProps, SpellSelectorPropertyId);
                    if (selectorDid is > 0u)
                    {
                        AddCandidate(selectorDid.Value);
                        IPropertyCollection? selProps = SafeGetWeenieProperties(selectorDid.Value);
                        if (selProps is not null)
                        {
                            uint? selMaster = ReadPropertyIdRef(selProps, SpellMasterPropertyId);
                            if (selMaster is > 0u) AddCandidate(selMaster.Value);

                            choiceScratch.Clear();
                            ExtractPropertyDids(selProps, SpellChoiceArrayPropertyId, choiceScratch, maxItems: 8);
                            foreach (uint selChoiceDid in choiceScratch)
                            {
                                if (selChoiceDid == 0u) continue;
                                AddCandidate(selChoiceDid);
                                IPropertyCollection? scProps = SafeGetWeenieProperties(selChoiceDid);
                                if (scProps is not null)
                                {
                                    uint? scMaster = ReadPropertyIdRef(scProps, SpellMasterPropertyId);
                                    if (scMaster is > 0u) AddCandidate(scMaster.Value);
                                }
                            }
                        }
                    }

                    choiceScratch.Clear();
                    ExtractPropertyDids(sourceProps, SpellChoiceArrayPropertyId, choiceScratch, maxItems: 8);
                    foreach (uint choiceDid in choiceScratch)
                    {
                        if (choiceDid == 0u) continue;
                        AddCandidate(choiceDid);
                        IPropertyCollection? cProps = SafeGetWeenieProperties(choiceDid);
                        if (cProps is not null)
                        {
                            uint? cMaster = ReadPropertyIdRef(cProps, SpellMasterPropertyId);
                            if (cMaster is > 0u) AddCandidate(cMaster.Value);
                        }
                    }
                }

                // Append Spell_Selector / Spell_Choice_Array and GrantedSpell / GrantedSpells_Array / Spell_Array
                // (+ each target's Spell_Master and sub-spell Spell_Selector / Spell_Choice_Array) after the feat chain.
                foreach (var (_, fProps) in featChain)
                {
                    AddSelectorAndChoices(fProps);

                    foreach (uint gsPid in new[] { FeatGrantedSpellPropertyId, FeatGrantedSpellsArrayPropertyId, SpellArrayPropertyId })
                    {
                        linkScratch.Clear();
                        ExtractPropertyDids(fProps, gsPid, linkScratch, maxItems: 8);
                        foreach (uint gsDid in linkScratch)
                        {
                            if (gsDid == 0u) continue;
                            AddCandidate(gsDid);
                            IPropertyCollection? gProps = SafeGetWeenieProperties(gsDid);
                            if (gProps is not null)
                            {
                                uint? gMaster = ReadPropertyIdRef(gProps, SpellMasterPropertyId);
                                if (gMaster is > 0u) AddCandidate(gMaster.Value);
                                AddSelectorAndChoices(gProps);
                            }
                        }
                    }
                }
            }
            else
            {
                AddCandidate(actionDid);
            }

            uint? t1 = null;
            uint? t2 = null;
            uint? t3 = null;
            foreach (uint candDid in candidates)
            {
                IPropertyCollection? props = candDid == actionDid ? baseProps : SafeGetWeenieProperties(candDid);
                if (props is null) continue;
                t1 ??= ReadPropertyIdRef(props, CooldownTimer1PropertyId);
                t2 ??= ReadPropertyIdRef(props, CooldownTimer2PropertyId);
                t3 ??= ReadPropertyIdRef(props, CooldownTimer3PropertyId);
                if (t1.HasValue && t2.HasValue && t3.HasValue) break;
            }

            var timers = new List<uint>(3);
            if (t1 is > 0u) timers.Add(t1.Value);
            if (t2 is > 0u && !timers.Contains(t2.Value)) timers.Add(t2.Value);
            if (t3 is > 0u && !timers.Contains(t3.Value)) timers.Add(t3.Value);
            return timers.Count == 0 ? Array.Empty<uint>() : timers.ToArray();
        }
        catch (Exception ex)
        {
            LogRateLimited("cooldown-resolve", ex);
            return Array.Empty<uint>();
        }
    }

    private void RecordItemResolveFailure(ulong itemIid)
    {
        if (itemIid == 0UL) return;
        lock (_primerCacheLock)
        {
            if (_itemResolveFailures.Count >= MaxItemActionDidCacheEntries && !_itemResolveFailures.ContainsKey(itemIid))
                _itemResolveFailures.Clear();
            _itemResolveFailures[itemIid] = _itemResolveFailures.TryGetValue(itemIid, out int prev) ? prev + 1 : 1;
        }
    }

    private async Task ResolveConfiguredItemHotbarSlotsAsync(Settings s, bool forceRefreshHotbars)
    {
        if (forceRefreshHotbars)
        {
            lock (_primerCacheLock) _itemResolveFailures.Clear();
        }

        (int Bar, int Slot)[] targets =
        {
            (s.CrimsoniteBar, s.CrimsoniteSlot),
            (s.GildleafBar, s.GildleafSlot),
            (s.CeruleiteBar, s.CeruleiteSlot),
            (s.QuickRespikeBar, s.QuickRespikeSlot)
        };

        bool anyValidHotbar = false;
        foreach (var (bar, slot) in targets)
        {
            if (QuickRespikeResolver.HasValidHotbar(bar, slot))
            {
                anyValidHotbar = true;
                break;
            }
        }
        if (!anyValidHotbar) return;

        IHotbarSlot[]? hotbars = GetCachedHotbarMap(forceRefresh: forceRefreshHotbars);
        if (hotbars is null || hotbars.Length == 0) return;

        List<ulong>? itemIidsToResolve = null;
        foreach (var (bar, slot) in targets)
        {
            if (!QuickRespikeResolver.HasValidHotbar(bar, slot)) continue;
            uint targetBar = (uint)(bar - 1);
            uint targetSlot = (uint)(slot - 1);
            foreach (IHotbarSlot? hbSlot in hotbars)
            {
                if (hbSlot is null || hbSlot.Bar != targetBar || hbSlot.Slot != targetSlot) continue;
                if (hbSlot.ShortcutType == 18 || hbSlot.ReferenceDid != 0 || hbSlot.ItemIid == 0) continue;
                bool shouldResolve;
                lock (_primerCacheLock)
                {
                    shouldResolve = !_itemActionDidCache.ContainsKey(hbSlot.ItemIid) &&
                        (forceRefreshHotbars ||
                         !_itemResolveFailures.TryGetValue(hbSlot.ItemIid, out int fails) ||
                         fails < MaxItemResolveAttempts);
                }
                if (shouldResolve)
                {
                    itemIidsToResolve ??= new List<ulong>(4);
                    if (!itemIidsToResolve.Contains(hbSlot.ItemIid))
                        itemIidsToResolve.Add(hbSlot.ItemIid);
                }
            }
        }

        if (itemIidsToResolve is null) return;

        foreach (ulong itemIid in itemIidsToResolve)
        {
            if (_disposed) return;
            IEntity? itemEnt = await SafeGetEntityAsync(itemIid).ConfigureAwait(false);
            if (_disposed) return;
            if (itemEnt is null || itemEnt.IsDeleted)
            {
                RecordItemResolveFailure(itemIid);
                continue;
            }

            IPropertyCollection? wProps = null;
            try { wProps = itemEnt.WeeniePropertyCollection; }
            catch (Exception ex) { LogRateLimited("item-weenie-props", ex); }

            uint? weenieId = null;
            try { weenieId = itemEnt.WeenieId; }
            catch (Exception ex) { LogRateLimited("item-weenie-id", ex); }

            uint resolvedDid = (wProps is not null ? ReadPropertyIdRef(wProps, UsageUsableActionPropertyId) : null)
                ?? weenieId
                ?? (wProps is not null ? ReadPropertyIdRef(wProps, SpellPropertyId) : null)
                ?? 0u;
            if (resolvedDid == 0u)
            {
                RecordItemResolveFailure(itemIid);
                continue;
            }

            uint[] computedTimers = ComputeCooldownTimerPropertyIds(resolvedDid);
            uint[] fallbackTimers = computedTimers.Length == 0 && wProps is not null
                ? ComputeCooldownTimerPropertyIdsCore(resolvedDid, wProps)
                : Array.Empty<uint>();

            lock (_primerCacheLock)
            {
                _itemResolveFailures.Remove(itemIid);
                if (_itemActionDidCache.Count >= MaxItemActionDidCacheEntries)
                    _itemActionDidCache.Clear();
                _itemActionDidCache[itemIid] = resolvedDid;

                if (fallbackTimers.Length > 0 &&
                    (!_cooldownTimerCache.TryGetValue(resolvedDid, out uint[]? existingTimers) || existingTimers.Length == 0))
                {
                    if (_cooldownTimerCache.Count >= MaxCooldownTimerCacheEntries)
                        _cooldownTimerCache.Clear();
                    _cooldownTimerCache[resolvedDid] = fallbackTimers;
                }
            }
        }
    }

    private uint LookupTargetActionDid(int bar1, int slot1, int spellDid)
    {
        if (QuickRespikeResolver.HasValidHotbar(bar1, slot1))
        {
            IHotbarSlot[]? hotbars = GetCachedHotbarMap();
            if (hotbars is not null)
            {
                uint targetBar = (uint)(bar1 - 1);
                uint targetSlot = (uint)(slot1 - 1);
                foreach (IHotbarSlot? slot in hotbars)
                {
                    if (slot is null || slot.Bar != targetBar || slot.Slot != targetSlot || slot.ShortcutType == 18)
                        continue;
                    if (slot.ReferenceDid > 0)
                        return slot.ReferenceDid;
                    if (slot.ItemIid > 0)
                    {
                        lock (_primerCacheLock)
                        {
                            if (_itemActionDidCache.TryGetValue(slot.ItemIid, out uint cachedDid) && cachedDid > 0u)
                                return cachedDid;
                        }
                    }
                }
            }
        }
        return spellDid > 0 ? unchecked((uint)spellDid) : 0u;
    }

    private void ResetPrimerAndHotbarCaches(bool clearSessionCaches)
    {
        lock (_primerCacheLock)
        {
            if (clearSessionCaches)
            {
                _cooldownTimerCache.Clear();
                _itemActionDidCache.Clear();
                _cachedHotbarMap = null;
            }
            _itemResolveFailures.Clear();
            _hotbarMapDirty = true;
            _emptyHotbarChecksRemaining = MaxEmptySeedChecks;
            _nextEmptyHotbarRetryAt = 0;
        }
    }

    private void InvalidateHotbarCache()
    {
        ResetPrimerAndHotbarCaches(clearSessionCaches: false);
        ResetLearnedCooldownState(clearTimers: true);
    }

    private IHotbarSlot[]? GetCachedHotbarMap(bool forceRefresh = false)
    {
        lock (_primerCacheLock)
        {
            if (!forceRefresh && !_hotbarMapDirty && _cachedHotbarMap is not null &&
                (_cachedHotbarMap.Length > 0 || _emptyHotbarChecksRemaining <= 0 || Now < _nextEmptyHotbarRetryAt))
            {
                return _cachedHotbarMap;
            }
        }
        try
        {
            IHotbarSlot[]? fresh = _data.GetHotbarMap();
            lock (_primerCacheLock)
            {
                if (fresh is { Length: > 0 })
                {
                    _cachedHotbarMap = fresh;
                    _hotbarMapDirty = false;
                    _emptyHotbarChecksRemaining = 0;
                    _nextEmptyHotbarRetryAt = 0;
                }
                else
                {
                    _cachedHotbarMap = fresh ?? Array.Empty<IHotbarSlot>();
                    _hotbarMapDirty = false;
                    if (!forceRefresh && _emptyHotbarChecksRemaining > 0)
                    {
                        _emptyHotbarChecksRemaining--;
                        _nextEmptyHotbarRetryAt = Now + 0.9;
                    }
                }
                return _cachedHotbarMap;
            }
        }
        catch (Exception ex)
        {
            LogRateLimited("hotbar-map", ex);
            lock (_primerCacheLock) return _cachedHotbarMap;
        }
    }

    private List<uint> CollectConfiguredCooldownTimerIds(Settings s)
    {
        var result = new List<uint>();
        if (!s.QuickRespikeEnabled &&
            s.CrimsoniteBar == 0 && s.CrimsoniteSpellDid == 0 &&
            s.GildleafBar == 0 && s.GildleafSpellDid == 0 &&
            s.CeruleiteBar == 0 && s.CeruleiteSpellDid == 0 &&
            s.QuickRespikeBar == 0 && s.QuickRespikeSpellDid == 0)
        {
            return result;
        }

        var seen = new HashSet<uint>();
        ReadOnlySpan<(int Bar, int Slot, int Did)> targets = stackalloc (int, int, int)[]
        {
            (s.CrimsoniteBar, s.CrimsoniteSlot, s.CrimsoniteSpellDid),
            (s.GildleafBar, s.GildleafSlot, s.GildleafSpellDid),
            (s.CeruleiteBar, s.CeruleiteSlot, s.CeruleiteSpellDid),
            (s.QuickRespikeBar, s.QuickRespikeSlot, s.QuickRespikeSpellDid)
        };

        foreach (var (bar, slot, did) in targets)
        {
            if (!QuickRespikeResolver.HasValidHotbar(bar, slot) && did <= 0) continue;
            uint actionDid = LookupTargetActionDid(bar, slot, did);
            if (actionDid != 0u)
            {
                foreach (uint timerPropId in ResolveCooldownTimerPropertyIds(actionDid))
                {
                    if (timerPropId != 0u && seen.Add(timerPropId) && result.Count < 32)
                        result.Add(timerPropId);
                }
            }

            if (_learnedCooldownTimers.TryGetValue((bar, slot, actionDid), out uint[]? learned))
            {
                foreach (uint timerPropId in learned)
                {
                    if (timerPropId != 0u && seen.Add(timerPropId) && result.Count < 32)
                        result.Add(timerPropId);
                }
            }
            if (bar > 0 && slot > 0 && actionDid != 0u &&
                _learnedCooldownTimers.TryGetValue((bar, slot, 0u), out uint[]? learnedBySlot))
            {
                foreach (uint timerPropId in learnedBySlot)
                {
                    if (timerPropId != 0u && seen.Add(timerPropId) && result.Count < 32)
                        result.Add(timerPropId);
                }
            }
        }
        return result;
    }

    private bool TryGetTargetCooldownRemaining(int bar1, int slot1, int spellDid, out double remainingSeconds)
    {
        remainingSeconds = 0.0;
        if (!QuickRespikeResolver.HasValidHotbar(bar1, slot1) && spellDid <= 0) return false;
        uint actionDid = LookupTargetActionDid(bar1, slot1, spellDid);

        uint[] staticTimers = actionDid != 0u ? ResolveCooldownTimerPropertyIds(actionDid) : Array.Empty<uint>();
        _learnedCooldownTimers.TryGetValue((bar1, slot1, actionDid), out uint[]? learnedTimers);
        uint[]? learnedSlotTimers = null;
        if (bar1 > 0 && slot1 > 0 && actionDid != 0u)
            _learnedCooldownTimers.TryGetValue((bar1, slot1, 0u), out learnedSlotTimers);

        if (staticTimers.Length == 0 && (learnedTimers is null || learnedTimers.Length == 0) &&
            (learnedSlotTimers is null || learnedSlotTimers.Length == 0))
        {
            return false;
        }

        IReadOnlyDictionary<uint, double> expiries = Volatile.Read(ref _publishedTimerExpiries);
        if (expiries.Count == 0) return false;

        double maxExpiry = 0.0;
        static void ScanMax(uint[]? ids, IReadOnlyDictionary<uint, double> map, ref double maxExp)
        {
            if (ids is null) return;
            foreach (uint propId in ids)
            {
                if (map.TryGetValue(propId, out double exp) && double.IsFinite(exp) && exp > maxExp)
                    maxExp = exp;
            }
        }
        ScanMax(staticTimers, expiries, ref maxExpiry);
        ScanMax(learnedTimers, expiries, ref maxExpiry);
        ScanMax(learnedSlotTimers, expiries, ref maxExpiry);
        if (maxExpiry <= 0.0) return false;

        double? serverTs = SafeGetServerTimestamp();
        if (!serverTs.HasValue || !double.IsFinite(serverTs.Value) || serverTs.Value <= 0.0)
            return false;

        double rem = maxExpiry - serverTs.Value;
        if (rem > CooldownReadinessToleranceSeconds)
        {
            remainingSeconds = rem;
            return true;
        }
        return false;
    }

    private static bool IsConfiguredHotbarSlot(Settings s, int bar1, int slot1)
    {
        if (!QuickRespikeResolver.HasValidHotbar(bar1, slot1)) return false;
        return (s.CrimsoniteBar == bar1 && s.CrimsoniteSlot == slot1) ||
               (s.GildleafBar == bar1 && s.GildleafSlot == slot1) ||
               (s.CeruleiteBar == bar1 && s.CeruleiteSlot == slot1) ||
               (s.QuickRespikeBar == bar1 && s.QuickRespikeSlot == slot1);
    }

    private Task HandleHotbarUsageAsync(IHotbarSlot? slot)
    {
        if (_disposed || slot is null || slot.ShortcutType == 18 || slot.Bar >= 20 || slot.Slot >= 10)
            return Task.CompletedTask;
        int bar1 = (int)slot.Bar + 1;
        int slot1 = (int)slot.Slot + 1;
        Settings s = ReadSettingsSnapshot();
        if (!IsConfiguredHotbarSlot(s, bar1, slot1)) return Task.CompletedTask;
        if (slot.ItemIid != 0)
        {
            lock (_primerCacheLock) _itemResolveFailures.Remove(slot.ItemIid);
        }
        uint actionDid = slot.ReferenceDid > 0 ? slot.ReferenceDid : LookupTargetActionDid(bar1, slot1, 0);
        ScheduleCooldownLearnProbe(bar1, slot1, actionDid);
        return Task.CompletedTask;
    }

    private void ResetLearnedCooldownState(bool clearTimers)
    {
        CancellationTokenSource? cts;
        lock (_learnProbeLock)
        {
            _learnSessionEpoch++;
            cts = _activeLearnProbeCts;
            _activeLearnProbeCts = null;
            if (clearTimers)
                _learnedCooldownTimers.Clear();
        }
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void ScheduleCooldownLearnProbe(int bar1, int slot1, uint actionDid)
    {
        if (_disposed) return;
        if (actionDid != 0u && ResolveCooldownTimerPropertyIds(actionDid).Length > 0) return;
        if (_learnedCooldownTimers.ContainsKey((bar1, slot1, actionDid))) return;
        if (bar1 > 0 && slot1 > 0 && actionDid != 0u && _learnedCooldownTimers.ContainsKey((bar1, slot1, 0u))) return;

        ulong charId = Snapshot().CharacterId ?? 0UL;
        if (charId == 0UL)
        {
            try { charId = _data.GetCurrentCharacterId() ?? 0UL; }
            catch (Exception) { charId = 0UL; }
        }
        if (charId == 0UL) return;

        CancellationTokenSource? previousCts;
        CancellationTokenSource? probeCts = null;
        CancellationToken probeToken = default;
        long epoch;
        lock (_learnProbeLock)
        {
            if (_disposed) return;
            previousCts = _activeLearnProbeCts;
            _activeLearnProbeCts = null;
            try
            {
                probeCts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
                probeToken = probeCts.Token;
            }
            catch (ObjectDisposedException)
            {
                probeCts?.Dispose();
                probeCts = null;
            }
            _activeLearnProbeCts = probeCts;
            epoch = _learnSessionEpoch;
        }
        try { previousCts?.Cancel(); } catch (ObjectDisposedException) { }
        if (probeCts is null) return;

        _ = RunCooldownLearnProbeAsync(bar1, slot1, actionDid, charId, epoch, probeCts, probeToken);
    }

    private async Task RunCooldownLearnProbeAsync(
        int bar1,
        int slot1,
        uint actionDid,
        ulong charId,
        long epoch,
        CancellationTokenSource probeCts,
        CancellationToken ct)
    {
        try
        {
            if (_disposed || ct.IsCancellationRequested) return;
            IEntity? self = await SafeGetCurrentCharacterAsync().ConfigureAwait(false);
            if (_disposed || ct.IsCancellationRequested || self is null || self.IsDeleted) return;

            Dictionary<uint, double> preCastTimers = CollectCooldownDoubleProperties(self);

            int[] delaysMs = { CooldownLearnFirstProbeDelayMs, CooldownLearnSecondProbeDelayMs };
            foreach (int delayMs in delaysMs)
            {
                if (_disposed || ct.IsCancellationRequested) return;
                try
                {
                    await Task.Delay(delayMs, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                if (_disposed || ct.IsCancellationRequested) return;

                ulong? curChar = null;
                try { curChar = _data.GetCurrentCharacterId(); }
                catch (Exception) { }
                if (!curChar.HasValue || curChar.Value != charId) return;

                if (self.IsDeleted)
                {
                    self = await SafeGetCurrentCharacterAsync().ConfigureAwait(false);
                    if (_disposed || ct.IsCancellationRequested || self is null || self.IsDeleted) return;
                }

                if (!await SafeUpdateEntityAsync(self).ConfigureAwait(false)) continue;
                if (_disposed || ct.IsCancellationRequested || self.IsDeleted) return;

                double? serverTs = SafeGetServerTimestamp();
                if (!serverTs.HasValue || !double.IsFinite(serverTs.Value) || serverTs.Value <= 0.0)
                    continue;

                Dictionary<uint, double> postTimers = CollectCooldownDoubleProperties(self);
                var jumped = new List<(uint PropId, double EndsAt)>(4);
                foreach (var (propId, val) in postTimers)
                {
                    if (val <= serverTs.Value + CooldownReadinessToleranceSeconds ||
                        val > serverTs.Value + MaxLearnedCooldownDurationSeconds)
                    {
                        continue;
                    }
                    if (!preCastTimers.TryGetValue(propId, out double preVal) ||
                        val > preVal + CooldownReadinessToleranceSeconds)
                    {
                        jumped.Add((propId, val));
                    }
                }

                if (jumped.Count > 0 && !ct.IsCancellationRequested && !_disposed)
                {
                    jumped.Sort(static (a, b) =>
                    {
                        int cmp = b.EndsAt.CompareTo(a.EndsAt);
                        return cmp != 0 ? cmp : a.PropId.CompareTo(b.PropId);
                    });
                    int count = Math.Min(jumped.Count, 8);
                    uint[] learnedArr = new uint[count];
                    for (int i = 0; i < count; i++)
                        learnedArr[i] = jumped[i].PropId;

                    lock (_gate)
                    {
                        if (_disposed || ct.IsCancellationRequested || (_character.HasValue && _character.Value != charId))
                            return;
                        lock (_learnProbeLock)
                        {
                            if (_disposed || ct.IsCancellationRequested || _learnSessionEpoch != epoch)
                                return;
                            if (_learnedCooldownTimers.Count >= MaxLearnedCooldownTimerEntries)
                                _learnedCooldownTimers.Clear();
                            _learnedCooldownTimers[(bar1, slot1, actionDid)] = learnedArr;
                        }

                        IReadOnlyDictionary<uint, double> currentExpiries = Volatile.Read(ref _publishedTimerExpiries);
                        var merged = new Dictionary<uint, double>(currentExpiries.Count + learnedArr.Length);
                        foreach (var kv in currentExpiries) merged[kv.Key] = kv.Value;
                        foreach (uint pid in learnedArr)
                        {
                            if (postTimers.TryGetValue(pid, out double exp))
                                merged[pid] = exp;
                        }
                        Volatile.Write(ref _publishedTimerExpiries, merged);
                    }
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LogRateLimited("cooldown-learn", ex);
        }
        finally
        {
            lock (_learnProbeLock)
            {
                if (ReferenceEquals(_activeLearnProbeCts, probeCts))
                    _activeLearnProbeCts = null;
            }
            try { probeCts.Dispose(); } catch (ObjectDisposedException) { }
        }
    }

    private Dictionary<uint, double> CollectCooldownDoubleProperties(IEntity entity)
    {
        IPropertyMaster? pm = null;
        try { pm = _data.PropertyMaster; }
        catch (Exception ex) { LogRateLimited("property-master", ex); }

        var result = new Dictionary<uint, double>();
        void Scan(IPropertyCollection? col)
        {
            IReadOnlyList<IProperty>? list = col?.Properties;
            if (list is null) return;
            foreach (IProperty? p in list)
            {
                if (p is null || p.PropertyId == 0u) continue;
                if (!IsCooldownTimerDoubleProperty(p, pm)) continue;
                double val = ((IDoubleProperty)p).DoubleValue!.Value;
                if (!result.TryGetValue(p.PropertyId, out double existing) || val > existing)
                    result[p.PropertyId] = val;
            }
        }

        Scan(SafeGetCombinedProperties(entity));
        try { Scan(entity.InstanceProperties); } catch (Exception) { }
        try { Scan(entity.DetailedProperties); } catch (Exception) { }
        return result;
    }

    private bool IsCooldownTimerDoubleProperty(IProperty prop, IPropertyMaster? pm)
    {
        if (prop is not IDoubleProperty dp || !dp.DoubleValue.HasValue || !double.IsFinite(dp.DoubleValue.Value))
            return false;

        if (pm is not null)
        {
            try
            {
                IPropertyDefinition? def = pm.GetPropertyDefinition(prop.PropertyId);
                if (def is not null)
                {
                    return def.PropertyType == CooldownTimerPropertyType ||
                           (def.Name ?? "").Contains("CooldownTimer", StringComparison.OrdinalIgnoreCase);
                }
            }
            catch (Exception ex)
            {
                LogRateLimited("property-def", ex);
            }
        }

        return (prop.PropertyName ?? "").Contains("CooldownTimer", StringComparison.OrdinalIgnoreCase);
    }

    private double? SafeGetServerTimestamp()
    {
        try { return _data.GetServerTimestamp(); }
        catch (Exception ex) { LogRateLimited("server-timestamp", ex); return null; }
    }

    internal PrimerScanResult ScanForPrimerSpells() =>
        ScanForPrimerSpellsCore(Volatile.Read(ref _cachedBuildData));

    internal async Task<PrimerScanResult> ScanForPrimerSpellsAsync()
    {
        await ResolveConfiguredItemHotbarSlotsAsync(ReadSettingsSnapshot(), forceRefreshHotbars: true).ConfigureAwait(false);
        ICharacter? buildData = Volatile.Read(ref _cachedBuildData);
        ulong? charId = Snapshot().CharacterId ?? _data.GetCurrentCharacterId();
        if (charId is > 0UL && (buildData is null || _cachedBuildDataCharId != charId.Value))
        {
            buildData = await SafeGetCharacterBuildDataAsync(charId.Value).ConfigureAwait(false);
            if (buildData is not null)
            {
                Volatile.Write(ref _cachedBuildData, buildData);
                _cachedBuildDataCharId = charId.Value;
            }
        }
        return ScanForPrimerSpellsCore(buildData);
    }

    private PrimerScanResult ScanForPrimerSpellsCore(ICharacter? buildData)
    {
        DetectedPrimerSlot? crimsonite = null;
        DetectedPrimerSlot? gildleaf = null;
        DetectedPrimerSlot? ceruleite = null;
        int hotbarScanned = 0;
        int spellbookScanned = 0;

        bool AllFound() => crimsonite is not null && gildleaf is not null && ceruleite is not null;

        void TryRecord(PrimerColor color, int bar1, int slot1, int did, string spellName, string source)
        {
            if (did <= 0) return;
            switch (color)
            {
                case PrimerColor.Crimsonite when crimsonite is null:
                    crimsonite = new(color, bar1, slot1, did, spellName, source);
                    break;
                case PrimerColor.Gildleaf when gildleaf is null:
                    gildleaf = new(color, bar1, slot1, did, spellName, source);
                    break;
                case PrimerColor.Ceruleite when ceruleite is null:
                    ceruleite = new(color, bar1, slot1, did, spellName, source);
                    break;
            }
        }

        // 1. Hotbars: allow ItemIid != 0 shortcuts (ShortcutType != 18 && ReferenceDid > 0), prioritizing non-item spells first.
        try
        {
            IHotbarSlot[]? hotbars = GetCachedHotbarMap(forceRefresh: true);
            if (hotbars is not null)
            {
                foreach (IHotbarSlot slot in hotbars
                    .Where(h => h is not null && h.ReferenceDid > 0 && h.ShortcutType != 18 && h.Bar < 20 && h.Slot < 10)
                    .OrderBy(h => h.ItemIid != 0 ? 1 : 0)
                    .ThenBy(h => h.Bar)
                    .ThenBy(h => h.Slot))
                {
                    ++hotbarScanned;
                    PrimerColor color = ClassifyPrimerWeenie(slot.ReferenceDid, out string spellName, out _, out _, out _, out bool matchedByFlags);
                    // Inventory item shortcuts (ItemIid != 0) must carry a real Spell_Modifier2Flags Alchemist bit on their linked spell/action
                    // so non-Alchemist consumables ("Goldskin Potion", "Vial of Pure Water", "Vial of Perfume") never hijack primer slots.
                    if (color == PrimerColor.None || (slot.ItemIid != 0 && !matchedByFlags)) continue;
                    TryRecord(color, (int)slot.Bar + 1, (int)slot.Slot + 1, unchecked((int)slot.ReferenceDid), spellName, "hotbar");
                    if (AllFound()) break;
                }
            }
        }
        catch (Exception ex)
        {
            LogRateLimited("primer-scan-hotbar", ex);
        }

        // 2. Spellbooks (when available; may be empty if DH attached mid-session).
        if (!AllFound())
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
                            PrimerColor color = ClassifyPrimerWeenie(rawDid, out string spellName, out _, out _);
                            if (color == PrimerColor.None) continue;
                            TryRecord(color, 0, 0, did, spellName, "spellbook");
                            if (AllFound()) break;
                        }
                        if (AllFound()) break;
                    }
                }
            }
            catch (Exception ex)
            {
                LogRateLimited("primer-scan-spellbook", ex);
            }
        }

        // 3. Enhancements & Epic Destiny trees (preserving outer active SLA Feat DID when IsActive == true).
        if (!AllFound())
        {
            ScanEnhancementTrees(_data.Enhancements, "enhancement", ref spellbookScanned, TryRecord, AllFound);
        }
        if (!AllFound())
        {
            ScanEnhancementTrees(_data.DestinyTrees, "destiny", ref spellbookScanned, TryRecord, AllFound);
        }

        // 4. Character build data fallback (ICharacter.Properties: spells + granted/advancement feats).
        if (!AllFound() && buildData?.Properties is { } buildProps)
        {
            try
            {
                var buildSpells = new List<uint>();
                var buildFeats = new List<uint>();
                CollectBuildDataDids(buildProps, buildSpells, buildFeats, depth: 0);

                foreach (uint rawDid in buildSpells)
                {
                    if (AllFound()) break;
                    if (rawDid == 0u) continue;
                    int did = unchecked((int)rawDid);
                    if (did <= 0) continue;
                    ++spellbookScanned;
                    PrimerColor color = ClassifyPrimerWeenie(rawDid, out string spellName, out _, out _);
                    if (color == PrimerColor.None) continue;
                    TryRecord(color, 0, 0, did, spellName, "build");
                }

                foreach (uint rawDid in buildFeats)
                {
                    if (AllFound()) break;
                    if (rawDid == 0u) continue;
                    ++spellbookScanned;
                    PrimerColor color = ClassifyPrimerWeenie(rawDid, out string spellName, out uint activeSlaDid, out bool isActiveSla, out bool explicitInactive);
                    if (color == PrimerColor.None || explicitInactive) continue;
                    uint castDid = isActiveSla && activeSlaDid != 0u ? activeSlaDid : rawDid;
                    TryRecord(color, 0, 0, unchecked((int)castDid), spellName, "build-feat");
                }
            }
            catch (Exception ex)
            {
                LogRateLimited("primer-scan-build", ex);
            }
        }

        return new PrimerScanResult(crimsonite, gildleaf, ceruleite, hotbarScanned, spellbookScanned);
    }

    private void ScanEnhancementTrees(
        IReadOnlyList<IEnhancementTree>? trees,
        string source,
        ref int scannedCount,
        Action<PrimerColor, int, int, int, string, string> tryRecord,
        Func<bool> allFound)
    {
        if (trees is null) return;
        try
        {
            foreach (IEnhancementTree? tree in trees)
            {
                if (tree?.SelectedEnhancements is null) continue;
                foreach (uint enhDid in tree.SelectedEnhancements)
                {
                    if (allFound()) return;
                    if (enhDid == 0u) continue;
                    ++scannedCount;
                    PrimerColor color = ClassifyPrimerWeenie(enhDid, out string spellName, out uint activeSlaDid, out bool isActiveSla, out bool explicitInactive);
                    if (color == PrimerColor.None || explicitInactive) continue;
                    // Preserve outer active SLA Feat DID when IsActive == true so InvokeAction casts the SLA cleanly.
                    uint castDid = isActiveSla && activeSlaDid != 0u ? activeSlaDid : enhDid;
                    tryRecord(color, 0, 0, unchecked((int)castDid), spellName, source);
                }
            }
        }
        catch (Exception ex)
        {
            LogRateLimited("primer-scan-" + source, ex);
        }
    }

    private static void CollectBuildDataDids(IPropertyCollection root, List<uint> spellDids, List<uint> featDids, int depth)
    {
        if (depth > 5 || (spellDids.Count + featDids.Count) >= 256) return;

        static void CollectFromProp(IProperty? p, List<uint> spellOut, List<uint> featOut, int currentDepth)
        {
            if (p is null || currentDepth > 5 || (spellOut.Count + featOut.Count) >= 256) return;
            uint pid = p.PropertyId;

            if (pid is AdvancementSpellPropertyId or AdvancementGrsSpellTrainedPropertyId or StartingSpellPreparedEntryPropertyId)
            {
                uint? val = ReadPropertyScalarDid(p);
                if (val is > 0u && !spellOut.Contains(val.Value)) spellOut.Add(val.Value);
                return;
            }
            if (pid is GrantedFeatPropertyId or AdvancementFeatPropertyId or AdvancementGrsFeatTrainedPropertyId)
            {
                uint? val = ReadPropertyScalarDid(p);
                if (val is > 0u && !featOut.Contains(val.Value)) featOut.Add(val.Value);
                return;
            }
            if (p is IArrayProperty arr && arr.Properties is not null)
            {
                bool isSpellArray = pid == AdvancementSpellArrayPropertyId;
                foreach (IProperty? item in arr.Properties)
                {
                    if (item is null) continue;
                    if (isSpellArray)
                    {
                        uint? val = ReadPropertyScalarDid(item);
                        if (val is > 0u && !spellOut.Contains(val.Value)) spellOut.Add(val.Value);
                    }
                    CollectFromProp(item, spellOut, featOut, currentDepth + 1);
                }
            }
        }

        // Check direct typed lookups on root collection first (handles mocks or sparse accessors)
        foreach (uint spPid in new[] { AdvancementSpellPropertyId, AdvancementGrsSpellTrainedPropertyId, StartingSpellPreparedEntryPropertyId, AdvancementSpellArrayPropertyId })
        {
            ExtractPropertyDids(root, spPid, spellDids, maxItems: 64);
        }
        foreach (uint ftPid in new[] { GrantedFeatPropertyId, AdvancementFeatPropertyId, AdvancementGrsFeatTrainedPropertyId })
        {
            ExtractPropertyDids(root, ftPid, featDids, maxItems: 64);
        }

        if (root.Properties is not null)
        {
            foreach (IProperty? p in root.Properties)
                CollectFromProp(p, spellDids, featDids, depth);
        }
    }

    private PrimerColor ClassifyPrimerWeenie(uint did, out string spellName, out uint activeSlaFeatDid, out bool isActiveSla) =>
        ClassifyPrimerWeenie(did, out spellName, out activeSlaFeatDid, out isActiveSla, out _, out _);

    private PrimerColor ClassifyPrimerWeenie(
        uint did,
        out string spellName,
        out uint activeSlaFeatDid,
        out bool isActiveSla,
        out bool explicitInactive) =>
        ClassifyPrimerWeenie(did, out spellName, out activeSlaFeatDid, out isActiveSla, out explicitInactive, out _);

    private PrimerColor ClassifyPrimerWeenie(
        uint did,
        out string spellName,
        out uint activeSlaFeatDid,
        out bool isActiveSla,
        out bool explicitInactive,
        out bool matchedByFlags)
    {
        spellName = "";
        activeSlaFeatDid = 0u;
        isActiveSla = false;
        explicitInactive = false;
        matchedByFlags = false;
        try
        {
            var queue = new Queue<(uint Did, int Depth, bool CanBeOuterSla)>();
            var visited = new HashSet<uint> { did };
            queue.Enqueue((did, 0, true));

            PrimerColor? nameFallbackColor = null;
            int nodesVisited = 0;

            while (queue.Count > 0 && nodesVisited < MaxPrimerClassifyNodes)
            {
                var (curDid, depth, canBeOuterSla) = queue.Dequeue();
                if (curDid == 0u) continue;
                IPropertyCollection? props = SafeGetWeenieProperties(curDid);
                if (props is null) continue;
                ++nodesVisited;

                string hopName = ExtractWeenieName(curDid, props);
                if (string.IsNullOrWhiteSpace(spellName) && !string.IsNullOrWhiteSpace(hopName))
                    spellName = hopName;

                if (canBeOuterSla)
                {
                    bool? activeFlag = TryReadWeenieIsActive(props);
                    if (activeFlag == true && activeSlaFeatDid == 0u)
                    {
                        activeSlaFeatDid = curDid;
                        isActiveSla = true;
                        explicitInactive = false;
                    }
                    else if (activeFlag == false && activeSlaFeatDid == 0u && curDid == did)
                    {
                        explicitInactive = true;
                    }
                }

                PrimerColor fromFlags = ClassifyPrimerFromModifier2Flags(props);
                if (fromFlags != PrimerColor.None)
                {
                    matchedByFlags = true;
                    return fromFlags;
                }

                if (!nameFallbackColor.HasValue)
                {
                    PrimerColor fromName = ReactionMatcher.ClassifyPrimerSpellName(hopName);
                    if (fromName != PrimerColor.None)
                        nameFallbackColor = fromName;
                }

                if (depth >= MaxPrimerClassifyHops) continue;

                // Enqueue linked weenies across all live DDO .dat chains (vials/bottles, SLAs, enhancements, feats, spells)
                var nextIds = new List<uint>(8);
                void EnqueueLinks(uint propId, bool childCanBeOuterSla)
                {
                    nextIds.Clear();
                    ExtractPropertyDids(props, propId, nextIds, maxItems: 16);
                    foreach (uint childDid in nextIds)
                    {
                        if (childDid != 0u && visited.Add(childDid))
                            queue.Enqueue((childDid, depth + 1, childCanBeOuterSla));
                    }
                }

                EnqueueLinks(UsageUsableActionPropertyId, false);
                EnqueueLinks(SpellPropertyId, false);
                EnqueueLinks(EnhancementCellFeatPropertyId, true);
                EnqueueLinks(EnhancementCellFeatArrayPropertyId, true);
                EnqueueLinks(FeatPropertyId, true);
                EnqueueLinks(FeatBaseFeatPropertyId, canBeOuterSla);
                EnqueueLinks(FeatGrantedSpellPropertyId, false);
                EnqueueLinks(FeatGrantedSpellsArrayPropertyId, false);
                EnqueueLinks(SpellMasterPropertyId, false);
                EnqueueLinks(SpellArrayPropertyId, false);
            }

            return nameFallbackColor ?? PrimerColor.None;
        }
        catch (Exception ex)
        {
            LogRateLimited("primer-classify", ex);
            return PrimerColor.None;
        }
    }

    private IPropertyCollection? SafeGetWeenieProperties(uint did)
    {
        try { return _data.GetWeenieProperties(did); }
        catch (Exception ex) { LogRateLimited("weenie-props", ex); return null; }
    }

    private static bool? TryReadWeenieIsActive(IPropertyCollection props)
    {
        static bool? ReadFlag(IProperty? p)
        {
            if (p is null) return null;
            if (p.Value is bool b) return b;
            if (p is IByteProperty bp) return bp.ByteValue != 0;
            if (p is IInt32Property i32 && i32.Int32Value.HasValue) return i32.Int32Value.Value != 0;
            if (p is IUInt32Property u32 && u32.UInt32Value.HasValue) return u32.UInt32Value.Value != 0;
            if (p.Value is byte bv) return bv != 0;
            if (p.Value is int iv) return iv != 0;
            if (p.Value is uint uv) return uv != 0;
            return p.RawUInt32 != 0;
        }

        foreach (uint pid in new[] { ActionIsActivePropertyId, FeatActivePropertyId })
        {
            byte? b = props.GetBytePropertyValue(pid);
            if (b.HasValue) return b.Value != 0;
            int? i = props.GetInt32PropertyValue(pid);
            if (i.HasValue) return i.Value != 0;
            IProperty? p = props.GetProperty(pid);
            if (p is not null) return ReadFlag(p);
        }

        if (props.Properties is not null)
        {
            foreach (IProperty? p in props.Properties)
            {
                if (p is null) continue;
                if (p.PropertyId is ActionIsActivePropertyId or FeatActivePropertyId ||
                    string.Equals(p.PropertyName, "IsActive", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.PropertyName, "Action_Action_m_bIsActive", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.PropertyName, "Feat_Active", StringComparison.OrdinalIgnoreCase))
                {
                    return ReadFlag(p);
                }
            }
        }
        return null;
    }

    private static uint? ReadPropertyScalarDid(IProperty raw)
    {
        if (raw is IUInt32Property u && u.UInt32Value is > 0u) return u.UInt32Value.Value;
        if (raw is IInt32Property i && i.Int32Value is > 0) return unchecked((uint)i.Int32Value.Value);
        if (raw.Value is uint uv && uv > 0u) return uv;
        if (raw.Value is int iv && iv > 0) return unchecked((uint)iv);
        if (raw.RawUInt32 > 0u) return raw.RawUInt32;
        return null;
    }

    internal static uint? ReadPropertyIdRef(IPropertyCollection props, uint propertyId)
    {
        IProperty? raw = props.GetProperty(propertyId);
        if (raw is not null)
        {
            uint? fromRaw = ReadPropertyScalarDid(raw);
            if (fromRaw is > 0u) return fromRaw.Value;
        }

        try
        {
            IUInt32Property? typed = props.GetProperty<IUInt32Property>(propertyId);
            if (typed?.UInt32Value is > 0u) return typed.UInt32Value.Value;
        }
        catch (Exception)
        {
            // Some VoK.Sdk implementations throw InvalidCastException when property type differs.
        }

        IUInt32Property? propIdProp = props.GetPropertyIdProperty(propertyId);
        if (propIdProp?.UInt32Value is > 0u) return propIdProp.UInt32Value.Value;

        uint? direct = props.GetUInt32PropertyValue(propertyId);
        if (direct is > 0u) return direct.Value;

        int? i32 = props.GetInt32PropertyValue(propertyId);
        if (i32 is > 0) return unchecked((uint)i32.Value);

        return null;
    }

    private static void ExtractPropertyDids(IPropertyCollection props, uint propertyId, List<uint> dest, int maxItems)
    {
        void AddIfNew(uint val)
        {
            if (val != 0u && dest.Count < maxItems && !dest.Contains(val))
                dest.Add(val);
        }

        uint? scalar = ReadPropertyIdRef(props, propertyId);
        if (scalar is > 0u) AddIfNew(scalar.Value);

        try
        {
            IArrayProperty? arr = props.GetArrayProperty(propertyId);
            if (arr?.Properties is not null)
            {
                foreach (IProperty? item in arr.Properties)
                {
                    if (item is null || dest.Count >= maxItems) break;
                    uint? v = ReadPropertyScalarDid(item);
                    if (v is > 0u) AddIfNew(v.Value);
                }
            }
        }
        catch (Exception)
        {
            // Non-array property or unmocked GetArrayProperty.
        }

        if (props.Properties is not null)
        {
            foreach (IProperty? p in props.Properties)
            {
                if (p is null || dest.Count >= maxItems) break;
                if (p.PropertyId != propertyId) continue;
                if (p is IArrayProperty arrProp && arrProp.Properties is not null)
                {
                    foreach (IProperty? item in arrProp.Properties)
                    {
                        if (item is null || dest.Count >= maxItems) break;
                        uint? v = ReadPropertyScalarDid(item);
                        if (v is > 0u) AddIfNew(v.Value);
                    }
                }
                else
                {
                    uint? v = ReadPropertyScalarDid(p);
                    if (v is > 0u) AddIfNew(v.Value);
                }
            }
        }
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
            Dictionary<uint, double>? hydratedTimerExpiries = null;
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
                            // Wave 2: hydrate all 8 DDO Alchemist properties + configured primer cooldown timers (and character name concurrently if blank).
                            Settings settingsForHydration = ReadSettingsSnapshot();
                            await ResolveConfiguredItemHotbarSlotsAsync(settingsForHydration, forceRefreshHotbars: false).ConfigureAwait(false);
                            List<uint> timerPropIds = CollectConfiguredCooldownTimerIds(settingsForHydration);
                            uint[] hydrationIds = timerPropIds.Count == 0
                                ? AlchemistHydrationPropertyIds
                                : AlchemistHydrationPropertyIds.Concat(timerPropIds).ToArray();

                            Task<bool> hydrateTask = SafeUpdatePropertiesAsync(me, hydrationIds);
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

                                if (timerPropIds.Count > 0)
                                {
                                    hydratedTimerExpiries = new Dictionary<uint, double>(timerPropIds.Count);
                                    foreach (uint timerPropId in timerPropIds)
                                    {
                                        double? exp = ReadEntityDoubleProperty(me, combined, timerPropId);
                                        if (exp.HasValue && double.IsFinite(exp.Value) && exp.Value > 0.0)
                                            hydratedTimerExpiries[timerPropId] = exp.Value;
                                    }
                                }
                                else
                                {
                                    hydratedTimerExpiries = new Dictionary<uint, double>();
                                }
                            }
                        }
                        else
                        {
                            characterName = await SafeGetCurrentCharacterNameAsync().ConfigureAwait(false);
                        }

                        // One-shot character build data cache per character attach for mid-session primer scanning.
                        if (_cachedBuildDataCharId != character.Value)
                        {
                            ICharacter? buildData = await SafeGetCharacterBuildDataAsync(character.Value).ConfigureAwait(false);
                            Volatile.Write(ref _cachedBuildData, buildData);
                            _cachedBuildDataCharId = character.Value;
                        }

                        serverName = SafeGetServerName();
                        bool shouldFetchActiveEffects;
                        lock (_gate)
                        {
                            bool charChanged = _character != character;
                            bool needsSeed = charChanged ||
                                _effectsSeededForCharId != character.Value ||
                                _emptySeedChecksRemaining > 0;
                            shouldFetchActiveEffects = needsSeed || _forceEffectRescan;
                        }
                        if (shouldFetchActiveEffects)
                        {
                            var active = _data.GetActiveEffects();
                            if (active is null) throw new InvalidOperationException("Active effects not available");
                            activeEntries = active.Values.ToArray();
                        }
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
                        _effectsSeededForCharId = 0;
                        _emptySeedChecksRemaining = MaxEmptySeedChecks;
                        _forceEffectRescan = false;
                        _eventBaseStance = Reaction.Any;
                        _cachedBuildDataCharId = 0UL;
                        Volatile.Write(ref _cachedBuildData, null);
                        Volatile.Write(ref _publishedTimerExpiries, new Dictionary<uint, double>());
                        ResetLearnedCooldownState(clearTimers: true);
                        ResetPrimerAndHotbarCaches(clearSessionCaches: true);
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
                    if (e.Kind == 5) { _forceEffectRescan = true; _nextScan = 0; continue; }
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
                    if (_effectsSeededForCharId != 0)
                        _emptySeedChecksRemaining = 0;
                    if (ReactionMatcher.MatchBaseStance(name, e.Duration) is { } baseStance)
                    {
                        _eventBaseStance = baseStance;
                        _state.SetBaseStance(_engineStance != Reaction.Any ? _engineStance : baseStance);
                    }
                    var reaction = Match(e.Did, name, e.Duration);
                    if (reaction is null) continue;
                    double duration = e.Duration is > 0 and <= 120 ? e.Duration.Value : 12;
                    double expressRemaining = ComputeExpressRemaining(duration, e.ApplicationTimestamp, now - e.ReceivedAt);
                    _state.Apply(e.Id, e.Did, reaction.Value, expressRemaining,
                        duration, false, e.Duration is null or <= 0, now, refresh: true);
                }

                if (shouldScan)
                {
                    _nextScan = now + 1;
                    if (scanError is not null)
                    {
                        _forceEffectRescan = true;
                        if (effectsDirty) PublishEffectsLocked();
                        var errView = new TimerView(TimerMode.Error, Reaction.Any, null, 12, false,
                            _snapshot.View.Alarm, "Effect data unavailable • retrying");
                        Volatile.Write(ref _snapshot, _snapshot with { View = errView, SettingsRevision = _settingsRevision });
                        LogRateLimited("sdk-read", scanError);
                        return;
                    }

                    ReconcileScan(now, character, inTown, spCurrent, spMax, alchemistLevel, engineStance, mostRecentPrimer, characterName, activeEntries);
                    if (character.HasValue && character.Value != 0 && hydratedTimerExpiries is not null)
                        Volatile.Write(ref _publishedTimerExpiries, hydratedTimerExpiries);
                    if (activeEntries is not null)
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

    private async Task<IEntity?> SafeGetEntityAsync(ulong instanceId)
    {
        if (instanceId == 0UL) return null;
        try { return await _data.GetEntityAsync(instanceId).ConfigureAwait(false); }
        catch (Exception ex) { LogRateLimited("get-entity", ex); return null; }
    }

    private async Task<bool> SafeUpdateEntityAsync(IEntity entity)
    {
        try
        {
            await entity.UpdateAsync().ConfigureAwait(false);
            return !entity.IsDeleted;
        }
        catch (Exception ex)
        {
            LogRateLimited("update-entity", ex);
            return false;
        }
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

    private async Task<ICharacter?> SafeGetCharacterBuildDataAsync(ulong characterId)
    {
        try { return await _data.GetCharacterBuildDataAsync(characterId).ConfigureAwait(false); }
        catch (Exception ex) { LogRateLimited("get-character-build", ex); return null; }
    }

    private double? ReadEntityDoubleProperty(IEntity entity, IPropertyCollection? combined, uint propertyId)
    {
        IProperty? prop = null;
        try { prop = entity.GetProperty(propertyId); }
        catch (Exception ex) { LogRateLimited("entity-prop-double", ex); }
        prop ??= combined?.GetProperty(propertyId);

        if (prop is not null)
        {
            if (prop is IDoubleProperty dp && dp.DoubleValue.HasValue && double.IsFinite(dp.DoubleValue.Value))
                return dp.DoubleValue.Value;
            if (prop is IFloatProperty fp && fp.FloatValue.HasValue && float.IsFinite(fp.FloatValue.Value))
                return fp.FloatValue.Value;
            if (prop is IInt32Property i32 && i32.Int32Value.HasValue)
                return i32.Int32Value.Value;
            if (prop is IUInt32Property u32 && u32.UInt32Value.HasValue)
                return u32.UInt32Value.Value;
            if (prop is IInt64Property i64 && i64.Int64Value.HasValue)
                return i64.Int64Value.Value;
            if (prop.Value is double dv && double.IsFinite(dv)) return dv;
            if (prop.Value is float fv && float.IsFinite(fv)) return fv;
            if (prop.Value is int iv) return iv;
            if (prop.Value is uint uv) return uv;
            if (prop.Value is long lv) return lv;
        }

        if (combined is not null)
        {
            double? dVal = combined.GetDoublePropertyValue(propertyId);
            if (dVal.HasValue && double.IsFinite(dVal.Value)) return dVal.Value;
            float? fVal = combined.GetFloatPropertyValue(propertyId);
            if (fVal.HasValue && float.IsFinite(fVal.Value)) return fVal.Value;
            int? i32Val = combined.GetInt32PropertyValue(propertyId);
            if (i32Val.HasValue) return i32Val.Value;
            uint? u32Val = combined.GetUInt32PropertyValue(propertyId);
            if (u32Val.HasValue) return u32Val.Value;
            long? i64Val = combined.GetInt64PropertyValue(propertyId);
            if (i64Val.HasValue) return i64Val.Value;
        }
        return null;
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
            if (mappingsChanged)
            {
                _state.Reset(_character.HasValue);
                _eventBaseStance = Reaction.Any;
                _forceEffectRescan = true;
                _nextScan = 0;
            }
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
            _effectsSeededForCharId = 0;
            _emptySeedChecksRemaining = MaxEmptySeedChecks;
            _forceEffectRescan = false;
            _eventBaseStance = Reaction.Any;
            Volatile.Write(ref _publishedTimerExpiries, new Dictionary<uint, double>());
            ResetLearnedCooldownState(clearTimers: true);
            ResetPrimerAndHotbarCaches(clearSessionCaches: true);
            if (!character.HasValue || character == 0)
            {
                _cachedBuildDataCharId = 0UL;
                Volatile.Write(ref _cachedBuildData, null);
            }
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

        if (entries is not null)
        {
            _effectsSeededForCharId = character.Value;
            _forceEffectRescan = false;
            if (entries.Length > 0)
                _emptySeedChecksRemaining = 0;
            else if (_emptySeedChecksRemaining > 0)
                _emptySeedChecksRemaining--;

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

            _eventBaseStance = detectedBaseStance ?? Reaction.Any;
            _state.Retain(ids);
            foreach (var did in _effects.Where(x => now - x.Value.LastSeen > 60).Select(x => x.Key).ToArray())
                _effects.Remove(did);
        }

        // Prefer authoritative non-Any DDO engine stance over event/seed base stance (updated every 1s even with 0 GetActiveEffects polling).
        Reaction effectiveStance = engineStance != Reaction.Any
            ? engineStance
            : _eventBaseStance;
        _state.SetBaseStance(effectiveStance);
        _predictedNextSpike = ReactionMatcher.PredictNextSpikeReaction(effectiveStance, mostRecentPrimer);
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

    private void Remember(int did, string name, double? duration, double now)
    {
        if (_effects.Count >= MaxEffectsCacheEntries && !_effects.ContainsKey(did))
            _effects.Clear();
        _effects[did] = new(did, name, duration, now);
    }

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

        foreach (uint namePid in new[] { ActionNamePropertyId, NamePropertyId, NameQualifiedPropertyId, EffectNamePropertyId })
        {
            IStringInfoProperty? sip = props.GetStringInfoProperty(namePid);
            if (sip is not null)
            {
                string resolved = ResolveStringInfoText(sip, did, props);
                if (!string.IsNullOrWhiteSpace(resolved)) return resolved;
            }
            IStringProperty? sp = props.GetStringProperty(namePid);
            if (sp is not null && !string.IsNullOrWhiteSpace(sp.StringValue))
                return sp.StringValue;
            IProperty? raw = props.GetProperty(namePid);
            if (raw is IStringInfoProperty rawSip)
            {
                string resolved = ResolveStringInfoText(rawSip, did, props);
                if (!string.IsNullOrWhiteSpace(resolved)) return resolved;
            }
            else if (raw is IStringProperty rawSp && !string.IsNullOrWhiteSpace(rawSp.StringValue))
            {
                return rawSp.StringValue;
            }
            else if (raw?.Value is string sv && !string.IsNullOrWhiteSpace(sv))
            {
                return sv;
            }
        }

        IReadOnlyList<IProperty>? list = props.Properties;
        if (list is null) return "";
        foreach (var p in list)
        {
            if (p is null) continue;
            bool isNameProp = p.PropertyId is ActionNamePropertyId or NamePropertyId or NameQualifiedPropertyId or EffectNamePropertyId ||
                (p.PropertyName ?? "").Contains("Name", StringComparison.OrdinalIgnoreCase);
            if (!isNameProp) continue;

            string result = "";
            if (p is IStringInfoProperty sip)
                result = ResolveStringInfoText(sip, did, props);
            else if (p is IStringProperty sp)
                result = sp.StringValue ?? "";
            else if (p.Value is string sv)
                result = sv;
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
            ResetLearnedCooldownState(clearTimers: true);
            try { _disposeCts.Cancel(); } catch (ObjectDisposedException) { }
            unregisterChat = _chatRegistered;
            _chatRegistered = false;
            _timer.Dispose();
            _saveTimer.Dispose();
            _disposeCts.Dispose();
            while (_events.TryDequeue(out _)) { }
            _effects.Clear();
            _effectsSeededForCharId = 0;
            _emptySeedChecksRemaining = 0;
            _forceEffectRescan = false;
            _eventBaseStance = Reaction.Any;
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
