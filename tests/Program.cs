using System;
using System.Collections.Generic;
using System.IO;
using System.Drawing;
using VoK.ReactionTimer;

internal static class Program
{
    private static int _count;
    private static void Assert(bool condition, string name)
    {
        if (!condition) throw new Exception("FAILED: " + name);
        ++_count; Console.WriteLine("PASS " + name);
    }
    private static void Main(string[] args)
    {
        var s = new TimerState();
        Assert(s.Read(0).Mode == TimerMode.Waiting, "initial waiting state");
        s.Apply(1, 10, Reaction.Pyrite, 12, 12, false, false, 100, true);
        Assert(s.Read(104).Remaining == 8, "elapsed countdown");
        s.Apply(1, 10, Reaction.Pyrite, 12, 12, false, false, 104, false);
        Assert(s.Read(105).Remaining == 7, "repeated snapshot cannot restart a timer");
        s.Update(1, 6, 12, true, 106);
        Assert(s.Read(200).Mode == TimerMode.Paused && s.Read(200).Remaining == 6, "paused time does not elapse");
        s.Update(1, 6, 12, false, 200);
        Assert(s.Read(202).Remaining == 4, "resume from server remaining time");
        s.Update(1, 12, 12, false, 203);
        Assert(s.Read(204).Remaining == 11, "refresh with reused effect ID");
        long before = s.Read(214).Alarm;
        Assert(s.Read(215).Mode == TimerMode.Expired && s.Read(215).Alarm == before + 1, "expiration raises one alert");
        Assert(s.Read(300).Alarm == before + 1, "expired state does not repeat alert");
        s.Apply(1, 10, Reaction.Pyrite, 12, 12, false, false, 301, true);
        Assert(s.Read(302).Remaining == 11, "reapplication starts fresh");
        s.Remove(1);
        Assert(s.Read(303).Mode == TimerMode.Expired, "early game removal ends timer");
        s.Reset(true);
        s.Apply(2, 20, Reaction.Orchidium, 3, 12, false, false, 0, false);
        Assert(s.Read(1).Remaining == 2, "attach to partially elapsed effect");
        s.Reset(true);
        s.Apply(3, 30, Reaction.Verdanite, null, 12, false, false, 0, false);
        Assert(s.Read(100).Mode == TimerMode.Active && s.Read(100).Remaining is null, "unknown timing does not invent 12 seconds");
        s.Reset(false);
        Assert(s.Read(100).Mode == TimerMode.Disconnected, "logout clears old state");
        s.Reset(true);
        Assert(s.Read(100).Mode == TimerMode.Waiting, "new character starts waiting");
        s.Apply(1, 1, Reaction.Pyrite, 12, 12, false, false, 0, true);
        s.Apply(2, 2, Reaction.Orchidium, 12, 12, false, false, 1, true);
        Assert(s.Read(2).Reaction == Reaction.Orchidium, "newest overlapping spike displayed");
        s.Remove(2);
        Assert(s.Read(3).Reaction == Reaction.Pyrite, "remaining valid spike survives unrelated removal");
        s.Retain(new HashSet<int>());
        Assert(s.Read(4).Mode == TimerMode.Expired, "resync repairs a missed removal event");
        Assert(ReactionMatcher.Match("Pyrite Reaction Spike", 12) == Reaction.Pyrite, "named spike detection");
        Assert(ReactionMatcher.Match("Pyrite Reaction", -1) is null, "permanent base reaction excluded");
        Assert(ReactionMatcher.Match("Pyrite Reaction Spike", -1) is null, "permanent effect excluded despite name");
        Assert(ReactionMatcher.Match("Fire Shield", 12) is null, "unrelated 12-second effect excluded");
        Assert(ReactionMatcher.Match("Reaction Spike", 12) == Reaction.Any, "generic spike name supported");
        Assert(ReactionMatcher.Match("Orchidium Spike", 12) == Reaction.Orchidium, "Orchidium detection");
        Assert(ReactionMatcher.Match("Verdanite Spike", 12) == Reaction.Verdanite, "Verdanite detection");

        // Persistent base Reaction stance & opposing primer hints
        Assert(ReactionMatcher.MatchBaseStance("Pyrite Reaction", -1) == Reaction.Pyrite, "permanent Pyrite base stance detected");
        Assert(ReactionMatcher.MatchBaseStance("Pyrite Reaction", 0) == Reaction.Pyrite, "zero-duration permanent Pyrite base stance detected");
        Assert(ReactionMatcher.MatchBaseStance("Orchidium Reaction", 3600) == Reaction.Orchidium, "long-duration Orchidium base stance detected");
        Assert(ReactionMatcher.MatchBaseStance("Verdanite Reaction", null) == Reaction.Verdanite, "indefinite Verdanite base stance detected");
        Assert(ReactionMatcher.MatchBaseStance("Pyrite Reaction Spike", -1) is null, "spike name excluded from base stance");
        Assert(ReactionMatcher.MatchBaseStance("Pyrite Reaction", 12) is null, "short duration excluded from base stance");
        Assert(ReactionMatcher.NextPrimerFor(Reaction.Pyrite) == "Ceruleite", "Pyrite next primer is Ceruleite");
        Assert(ReactionMatcher.NextPrimerFor(Reaction.Orchidium) == "Gildleaf", "Orchidium next primer is Gildleaf");
        Assert(ReactionMatcher.NextPrimerFor(Reaction.Verdanite) == "Crimsonite", "Verdanite next primer is Crimsonite");
        Assert(ReactionMatcher.NextPrimerFor(Reaction.Any) is null, "Any stance has no specific primer");

        // Authoritative DDO engine Alchemist property IDs, stance flags, primer colors & next-spike prediction
        Assert(AlchemistPropertyIds.CharacterAlchemistLevelPropertyId == 0x1000BBE1u &&
               ReactionMatcher.CharacterAlchemistLevelPropertyId == 0x1000BBE1u &&
               AlchemistPropertyIds.CharacterIsAlchemistGreenPropertyId == 0x1000BD99u &&
               AlchemistPropertyIds.CharacterIsAlchemistPurplePropertyId == 0x1000BD9Au &&
               AlchemistPropertyIds.CharacterIsAlchemistOrangePropertyId == 0x1000BD9Bu &&
               AlchemistPropertyIds.CharacterMostRecentSpellColorPropertyId == 0x1000BEE5u &&
               AlchemistPropertyIds.AlchemistBlueCountPropertyId == 0x1000BD96u &&
               AlchemistPropertyIds.AlchemistRedCountPropertyId == 0x1000BD97u &&
               AlchemistPropertyIds.AlchemistYellowCountPropertyId == 0x1000BD98u,
            "verified DDO Alchemist engine property IDs match spec");
        Assert((int)PrimerColor.None == 0 && (int)PrimerColor.Gildleaf == 1 &&
               (int)PrimerColor.Ceruleite == 2 && (int)PrimerColor.Crimsonite == 3,
            "PrimerColor enum values match CharacterMostRecentSpellColor encoding");
        Assert(ReactionMatcher.PrimerColorFromPropertyValue(1) == PrimerColor.Gildleaf &&
               ReactionMatcher.PrimerColorFromPropertyValue(2) == PrimerColor.Ceruleite &&
               ReactionMatcher.PrimerColorFromPropertyValue(3) == PrimerColor.Crimsonite &&
               ReactionMatcher.PrimerColorFromPropertyValue(0) == PrimerColor.None &&
               ReactionMatcher.PrimerColorFromPropertyValue(null) == PrimerColor.None &&
               ReactionMatcher.PrimerColorFromPropertyValue(99) == PrimerColor.None,
            "PrimerColorFromPropertyValue maps 1/2/3 and rejects out-of-range values");
        Assert(ReactionMatcher.EvaluateEngineStance(true, false, false) == Reaction.Pyrite &&
               ReactionMatcher.EvaluateEngineStance(false, true, false) == Reaction.Orchidium &&
               ReactionMatcher.EvaluateEngineStance(false, false, true) == Reaction.Verdanite &&
               ReactionMatcher.EvaluateEngineStance(false, false, false) == Reaction.Any,
            "EvaluateEngineStance resolves single active stance and none");
        Assert(ReactionMatcher.EvaluateEngineStance(true, true, true) == Reaction.Pyrite &&
               ReactionMatcher.EvaluateEngineStance(true, false, true) == Reaction.Pyrite &&
               ReactionMatcher.EvaluateEngineStance(false, true, true) == Reaction.Orchidium,
            "EvaluateEngineStance applies deterministic priority Pyrite > Orchidium > Verdanite");
        Assert(ReactionMatcher.RequiredPrimerColorFor(Reaction.Pyrite) == PrimerColor.Ceruleite &&
               ReactionMatcher.RequiredPrimerColorFor(Reaction.Orchidium) == PrimerColor.Gildleaf &&
               ReactionMatcher.RequiredPrimerColorFor(Reaction.Verdanite) == PrimerColor.Crimsonite &&
               ReactionMatcher.RequiredPrimerColorFor(Reaction.Any) == PrimerColor.None,
            "RequiredPrimerColorFor maps each Reaction stance to its opposing primer");
        Assert(ReactionMatcher.PredictNextSpikeReaction(Reaction.Pyrite, PrimerColor.Crimsonite) == Reaction.Orchidium &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Pyrite, PrimerColor.Gildleaf) == Reaction.Verdanite &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Pyrite, PrimerColor.Ceruleite) is null &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Pyrite, PrimerColor.None) is null,
            "PredictNextSpikeReaction computes Pyrite transitions accurately");
        Assert(ReactionMatcher.PredictNextSpikeReaction(Reaction.Orchidium, PrimerColor.Crimsonite) == Reaction.Pyrite &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Orchidium, PrimerColor.Ceruleite) == Reaction.Verdanite &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Orchidium, PrimerColor.Gildleaf) is null &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Orchidium, PrimerColor.None) is null,
            "PredictNextSpikeReaction computes Orchidium transitions accurately");
        Assert(ReactionMatcher.PredictNextSpikeReaction(Reaction.Verdanite, PrimerColor.Gildleaf) == Reaction.Pyrite &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Verdanite, PrimerColor.Ceruleite) == Reaction.Orchidium &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Verdanite, PrimerColor.Crimsonite) is null &&
               ReactionMatcher.PredictNextSpikeReaction(Reaction.Any, PrimerColor.Crimsonite) is null,
            "PredictNextSpikeReaction computes Verdanite and Any transitions accurately");
        Assert(ReactionMatcher.ClassifyPrimerSpellName("Crimsonite Vial") == PrimerColor.Crimsonite &&
               ReactionMatcher.ClassifyPrimerSpellName("Multivial of Poison") == PrimerColor.Crimsonite &&
               ReactionMatcher.ClassifyPrimerSpellName("Vial of Flame") == PrimerColor.Crimsonite &&
               ReactionMatcher.ClassifyPrimerSpellName("Gildleaf Admixture") == PrimerColor.Gildleaf &&
               ReactionMatcher.ClassifyPrimerSpellName("Curative Admixture: Cure Critical Wounds") == PrimerColor.Gildleaf &&
               ReactionMatcher.ClassifyPrimerSpellName("Flash Freeze") == PrimerColor.Gildleaf &&
               ReactionMatcher.ClassifyPrimerSpellName("Ceruleite Ward") == PrimerColor.Ceruleite &&
               ReactionMatcher.ClassifyPrimerSpellName("Cerulite Shielding") == PrimerColor.Ceruleite &&
               ReactionMatcher.ClassifyPrimerSpellName("Greater Liquid Courage") == PrimerColor.Ceruleite &&
               ReactionMatcher.ClassifyPrimerSpellName("Goldskin Potion") == PrimerColor.Ceruleite &&
               ReactionMatcher.ClassifyPrimerSpellName("Fireball") == PrimerColor.None &&
               ReactionMatcher.ClassifyPrimerSpellName("") == PrimerColor.None &&
               ReactionMatcher.ClassifyPrimerSpellName(null) == PrimerColor.None,
            "ClassifyPrimerSpellName classifies explicit primers, canonical Alchemist spells, and ignores non-Alchemist spells");

        // Town suppression, shrine pause-change resync, & base-stance exposure in TimerState
        s.Reset(true);
        s.SetBaseStance(Reaction.Pyrite);
        s.SetTownState(true, true);
        s.Apply(10, 100, Reaction.Pyrite, 12, 12, false, false, 10, true);
        var townActive = s.Read(15);
        Assert(townActive.Mode == TimerMode.Paused && townActive.InTown && townActive.BaseStance == Reaction.Pyrite,
            "active spike in town shows calm paused state when suppressed");
        long townAlarmBefore = townActive.Alarm;
        var townExpired = s.Read(30);
        Assert(townExpired.Mode == TimerMode.Paused && townExpired.InTown && townExpired.Alarm == townAlarmBefore,
            "expiring in town suppresses alarm and stays calm");
        Assert(HudPresentation.Text(townActive, false) == "TOWN  PAUSED", "town active text displays TOWN  PAUSED");
        Assert(HudPresentation.Text(townExpired, false) == "TOWN  RESTING", "town resting text displays TOWN  RESTING");
        s.SetTownState(false, true);
        s.Apply(11, 100, Reaction.Pyrite, 12, 12, false, false, 40, true);
        var questExpired = s.Read(60);
        Assert(questExpired.Mode == TimerMode.Expired && questExpired.Alarm == townAlarmBefore + 1 && questExpired.BaseStance == Reaction.Pyrite,
            "leaving town resumes normal expiry alerts with base stance");
        Assert(HudPresentation.NextPrimerHint(questExpired) == "CAST CERULEITE", "expired Pyrite stance cues Ceruleite");
        s.SetTownState(true, false);
        s.SetBaseStance(Reaction.Orchidium);
        s.Apply(12, 100, Reaction.Orchidium, 12, 12, false, false, 70, true);
        var townUnsuppressed = s.Read(90);
        Assert(townUnsuppressed.Mode == TimerMode.Expired && townUnsuppressed.Alarm == questExpired.Alarm + 1,
            "disabling SuppressAlertsInTown allows town alerts");
        Assert(HudPresentation.NextPrimerHint(townUnsuppressed) == "CAST GILDLEAF",
            "expired spike in town with SuppressAlertsInTown=false still shows next-primer hint");

        // Shrine IsPaused scan resync (standing up from Rest Shrine without OnEffectUpdateDuration)
        s.Reset(true);
        s.Apply(20, 200, Reaction.Verdanite, null, 12, paused: true, estimated: false, now: 100, refresh: false);
        Assert(s.IsPaused(20) && s.Read(105).Mode == TimerMode.Paused, "shrine-paused spike tracked as paused");
        // Snapshot with unchanged IsPaused must not restart; changed IsPaused refreshes cleanly
        s.Apply(20, 200, Reaction.Verdanite, 8, 12, paused: false, estimated: false, now: 106, refresh: true);
        Assert(!s.IsPaused(20) && s.Read(108).Mode == TimerMode.Active && s.Read(108).Remaining == 6,
            "shrine unpause scan resync transitions paused spike back to active countdown");

        // Smooth 60+ FPS render timing (ActiveEndMonotonic + LiveViewForRender) & non-Alchemist auto-hide
        s.Reset(true);
        s.Apply(30, 300, Reaction.Pyrite, 12, 12, false, false, 100, true);
        var activeRead = s.Read(104);
        Assert(activeRead.ActiveEndMonotonic == 112.0, "active timed TimerView exposes ActiveEndMonotonic");
        var smoothed = HudPresentation.LiveViewForRender(activeRead, 104.25);
        Assert(smoothed.Mode == TimerMode.Active && smoothed.Remaining.HasValue && Math.Abs(smoothed.Remaining.Value - 7.75) < 0.0001 &&
               Math.Abs(HudPresentation.DepletionFraction(smoothed) - (7.75 / 12.0)) < 0.0001,
            "LiveViewForRender smoothly interpolates sub-tick remaining time and depletion fraction");
        Assert(HudPresentation.LiveViewForRender(activeRead, 113.5).Remaining == 0.0,
            "LiveViewForRender clamps past-end monotonic timestamps to zero");
        Assert(HudPresentation.LiveViewForRender(activeRead, double.NaN).Remaining == activeRead.Remaining,
            "LiveViewForRender ignores non-finite render timestamps");
        s.Update(30, 6, 12, true, 106);
        var pausedRead = s.Read(108);
        Assert(pausedRead.ActiveEndMonotonic is null && HudPresentation.LiveViewForRender(pausedRead, 110).Remaining == 6,
            "paused TimerView clears ActiveEndMonotonic and stays frozen during render");
        s.Reset(true);
        s.SetTownState(true, true);
        s.Apply(31, 301, Reaction.Orchidium, 12, 12, false, false, 200, true);
        Assert(s.Read(202).ActiveEndMonotonic is null, "town-suppressed active spike clears ActiveEndMonotonic");
        s.Reset(true);
        s.Apply(32, 302, Reaction.Verdanite, null, 12, false, false, 300, false);
        var unknownTimingRead = s.Read(305);
        Assert(unknownTimingRead.ActiveEndMonotonic is null && HudPresentation.LiveViewForRender(unknownTimingRead, 310).Remaining is null,
            "unknown timing leaves ActiveEndMonotonic null");
        Assert(HudPresentation.ShouldAutoHideHud(true, true, 0, TimerMode.Waiting, false, false),
            "ShouldAutoHideHud hides idle waiting HUD on non-Alchemist characters");
        Assert(!HudPresentation.ShouldAutoHideHud(true, true, 1, TimerMode.Waiting, false, false) &&
               !HudPresentation.ShouldAutoHideHud(true, true, 20, TimerMode.Waiting, false, false) &&
               !HudPresentation.ShouldAutoHideHud(true, true, null, TimerMode.Waiting, false, false) &&
               !HudPresentation.ShouldAutoHideHud(true, true, 0, TimerMode.Active, false, false) &&
               !HudPresentation.ShouldAutoHideHud(true, true, 0, TimerMode.Expired, false, false) &&
               !HudPresentation.ShouldAutoHideHud(true, true, 0, TimerMode.Waiting, true, false) &&
               !HudPresentation.ShouldAutoHideHud(true, true, 0, TimerMode.Waiting, false, true) &&
               !HudPresentation.ShouldAutoHideHud(true, false, 0, TimerMode.Waiting, false, false) &&
               !HudPresentation.ShouldAutoHideHud(false, true, 0, TimerMode.Waiting, false, false),
            "ShouldAutoHideHud stays visible for Alchemists, unknown level, active/expired spikes, demo, edit, or disabled flag");

        var settings = new Settings
        {
            WarningSeconds = double.NaN,
            FontSizePixels = 999,
            HudX = double.NaN,
            HudY = -1,
            HudOpacity = 5.0,
            QuickRespikeBar = 99,
            QuickRespikeSlot = -3,
            QuickRespikeSpellDid = -50,
            CrimsoniteBar = 40,
            CrimsoniteSlot = -1,
            CrimsoniteSpellDid = -10,
            GildleafBar = -2,
            GildleafSlot = 99,
            GildleafSpellDid = -5,
            CeruleiteBar = 25,
            CeruleiteSlot = 11,
            CeruleiteSpellDid = -1,
            QuickRespikeHotkey = "shift + ctrl + r",
            Theme = (UiTheme)999
        };
        settings.Validate();
        Assert(settings.WarningSeconds == 2 && settings.FontSizePixels == 160 && settings.HudX == .5 && settings.HudY == 0, "invalid settings bounded");
        Assert(settings.HudOpacity == 1.0 && settings.QuickRespikeBar == 20 && settings.QuickRespikeSlot == 0 && settings.Theme == UiTheme.EberronGold,
            "new DH5/UX/theme settings bounded");
        Assert(settings.QuickRespikeSpellDid == 0 &&
               settings.CrimsoniteBar == 20 && settings.CrimsoniteSlot == 0 && settings.CrimsoniteSpellDid == 0 &&
               settings.GildleafBar == 0 && settings.GildleafSlot == 10 && settings.GildleafSpellDid == 0 &&
               settings.CeruleiteBar == 20 && settings.CeruleiteSlot == 10 && settings.CeruleiteSpellDid == 0 &&
               settings.QuickRespikeHotkey == "Ctrl+Shift+R",
            "v1.2.0 primer targets, SpellDid clamping, and hotkey normalization validated");
        settings.QuickRespikeHotkey = "Ctrl+BadKey";
        settings.Validate();
        Assert(settings.QuickRespikeHotkey == "", "invalid QuickRespikeHotkey normalizes to empty");
        var freshDefaults = new Settings();
        Assert(freshDefaults.SuppressAlertsInTown && freshDefaults.ShowDepletionBar && freshDefaults.ShowSpellPointsBar &&
               freshDefaults.AutoHideWhenNotAlchemist &&
               freshDefaults.HudMode == HudDisplayMode.CompactPill && freshDefaults.Theme == UiTheme.EberronGold &&
               !freshDefaults.QuickRespikeEnabled && freshDefaults.QuickRespikeBar == 0 && freshDefaults.QuickRespikeSlot == 0 &&
               freshDefaults.QuickRespikeSpellDid == 0 && freshDefaults.QuickRespikeHotkey == "" &&
               freshDefaults.CrimsoniteBar == 0 && freshDefaults.GildleafBar == 0 && freshDefaults.CeruleiteBar == 0,
            "new gameplay/UX/theme/quick-cast settings default safely");

        // Stance-aware QuickRespikeResolver (disabled, all 3 stances, SpellDid, generic fallback, unconfigured)
        var disabledCfg = new Settings { QuickRespikeEnabled = false, CeruleiteBar = 2, CeruleiteSlot = 3, QuickRespikeBar = 1, QuickRespikeSlot = 1 };
        var disabledRes = QuickRespikeResolver.Resolve(disabledCfg, Reaction.Pyrite);
        Assert(disabledRes.Primer == PrimerColor.None && disabledRes.Bar == 0 && disabledRes.Slot == 0 &&
               disabledRes.SpellDid == 0 && disabledRes.Source == "disabled" && !QuickRespikeResolver.HasTarget(disabledRes),
            "QuickRespikeResolver blocks invocation when QuickRespikeEnabled is false");

        var primerCfg = new Settings
        {
            QuickRespikeEnabled = true,
            QuickRespikeBar = 9,
            QuickRespikeSlot = 9,
            QuickRespikeSpellDid = 9001,
            CeruleiteBar = 2,
            CeruleiteSlot = 4,
            CeruleiteSpellDid = 2001,
            GildleafBar = 3,
            GildleafSlot = 5,
            CrimsoniteSpellDid = 3001
        };
        var pyriteRes = QuickRespikeResolver.Resolve(primerCfg, Reaction.Pyrite);
        Assert(pyriteRes == (PrimerColor.Ceruleite, 2, 4, 2001, "primer:Ceruleite") && QuickRespikeResolver.HasTarget(pyriteRes),
            "QuickRespikeResolver maps Pyrite stance to Ceruleite primer target");
        var orchRes = QuickRespikeResolver.Resolve(primerCfg, Reaction.Orchidium);
        Assert(orchRes == (PrimerColor.Gildleaf, 3, 5, 0, "primer:Gildleaf") && QuickRespikeResolver.HasTarget(orchRes),
            "QuickRespikeResolver maps Orchidium stance to Gildleaf hotbar target");
        var verdRes = QuickRespikeResolver.Resolve(primerCfg, Reaction.Verdanite);
        Assert(verdRes == (PrimerColor.Crimsonite, 0, 0, 3001, "primer:Crimsonite") && QuickRespikeResolver.HasTarget(verdRes),
            "QuickRespikeResolver maps Verdanite stance to Crimsonite SpellDid-only target");
        var anyRes = QuickRespikeResolver.Resolve(primerCfg, Reaction.Any);
        Assert(anyRes == (PrimerColor.None, 9, 9, 9001, "generic") && QuickRespikeResolver.HasTarget(anyRes),
            "QuickRespikeResolver falls back to generic target when stance is Any");

        var genericFallbackCfg = new Settings
        {
            QuickRespikeEnabled = true,
            CeruleiteBar = 2,
            CeruleiteSlot = 0, // incomplete hotbar pair must not match
            QuickRespikeSpellDid = 7777
        };
        var fallbackRes = QuickRespikeResolver.Resolve(genericFallbackCfg, Reaction.Pyrite);
        Assert(fallbackRes == (PrimerColor.None, 0, 0, 7777, "generic"),
            "QuickRespikeResolver ignores incomplete per-primer hotbar and falls back to generic SpellDid");

        var unconfiguredRes = QuickRespikeResolver.Resolve(new Settings { QuickRespikeEnabled = true }, Reaction.Pyrite);
        Assert(unconfiguredRes == (PrimerColor.None, 0, 0, 0, "unconfigured") && !QuickRespikeResolver.HasTarget(unconfiguredRes),
            "QuickRespikeResolver reports unconfigured when enabled without any target");

        var hotbarClickyCfg = new Settings
        {
            QuickRespikeEnabled = true,
            CrimsoniteBar = 20,
            CrimsoniteSlot = 10,
            GildleafBar = 4,
            GildleafSlot = 1,
            CeruleiteBar = 1,
            CeruleiteSlot = 1,
            QuickRespikeBar = 21, // out of range; Validate() clamps to 20
            QuickRespikeSlot = 11 // out of range; Validate() clamps to 10
        };
        hotbarClickyCfg.Validate();
        Assert(hotbarClickyCfg.QuickRespikeBar == 20 && hotbarClickyCfg.QuickRespikeSlot == 10 &&
               QuickRespikeResolver.Resolve(hotbarClickyCfg, Reaction.Verdanite) == (PrimerColor.Crimsonite, 20, 10, 0, "primer:Crimsonite") &&
               QuickRespikeResolver.Resolve(hotbarClickyCfg, Reaction.Orchidium) == (PrimerColor.Gildleaf, 4, 1, 0, "primer:Gildleaf") &&
               QuickRespikeResolver.Resolve(hotbarClickyCfg, Reaction.Pyrite) == (PrimerColor.Ceruleite, 1, 1, 0, "primer:Ceruleite") &&
               QuickRespikeResolver.HasValidHotbar(20, 10) && !QuickRespikeResolver.HasValidHotbar(21, 10) && !QuickRespikeResolver.HasValidHotbar(1, 0),
            "QuickRespikeResolver supports hotbar-only item/clicky targets (SpellDid==0) and enforces 1..20 / 1..10 bounds");

        // HotkeyChord parsing, normalization & matching
        Assert(HotkeyChord.Normalize("ctrl + shift + r") == "Ctrl+Shift+R" &&
               HotkeyChord.Normalize("SHIFT+CONTROL+r") == "Ctrl+Shift+R" &&
               HotkeyChord.Normalize("alt+f1") == "Alt+F1" &&
               HotkeyChord.Normalize("r") == "R" &&
               HotkeyChord.Normalize("numpad5") == "Num5" &&
               HotkeyChord.Normalize("  ") == "" &&
               HotkeyChord.Normalize("none") == "" &&
               HotkeyChord.Normalize("off") == "",
            "HotkeyChord normalizes valid chords and off tokens");
        Assert(HotkeyChord.TryParse("Ctrl+Shift+R", out var chord) &&
               chord.Ctrl && !chord.Alt && chord.Shift && chord.Key == "R" && chord.VirtualKey == 'R' &&
               chord.Matches(true, false, true, "r") &&
               chord.MatchesVirtualKey(true, false, true, 'R') &&
               !chord.Matches(false, false, false, "R") &&
               !chord.Matches(true, true, true, "R") &&
               !chord.Matches(true, false, true, "T"),
            "HotkeyChord matches exact modifiers and key/virtual-key");
        foreach (string badChord in new[] { "", "Ctrl", "Ctrl+Shift", "Ctrl++R", "Ctrl+", "+R", "Ctrl+Ctrl+R", "Ctrl+R+T", "UnknownKey" })
            Assert(!HotkeyChord.TryParse(badChord, out _), "HotkeyChord rejects malformed chord: " + badChord);

        // All 3 DDO x Material Design 3 palettes & parser checks
        Assert(Enum.GetValues<UiTheme>().Length == 3, "exactly three DDO Material Dark themes defined");
        Assert(UiThemePalettes.Get(UiTheme.EberronGold).Primary == new ThemeRgb(0xE2, 0xB7, 0x5B) &&
               UiThemePalettes.Get(UiTheme.CannithArcane).Primary == new ThemeRgb(0x56, 0xCC, 0xF2) &&
               UiThemePalettes.Get(UiTheme.FeywildTwilight).Primary == new ThemeRgb(0xCD, 0xA4, 0xFF),
            "all three DDO Material Dark primary accents match spec");
        Assert(UiThemePalettes.TryParse("eberron", out var t0) && t0 == UiTheme.EberronGold &&
               UiThemePalettes.TryParse("cannith", out var t1) && t1 == UiTheme.CannithArcane &&
               UiThemePalettes.TryParse("feywild", out var t2) && t2 == UiTheme.FeywildTwilight &&
               !UiThemePalettes.TryParse("unknown", out _),
            "theme parser recognizes eberron/cannith/feywild and rejects invalid tokens");
        foreach (int requested in new[] { 10, 20, 30, 160 })
            Assert(SettingsInput.TryFontSize(requested.ToString(), out int parsed) && parsed == requested, $"font input {requested} stays exact");
        foreach (string invalid in new[] { "", "abc", "9", "161", "20.5", "999999999999" })
            Assert(!SettingsInput.TryFontSize(invalid, out _), "reject invalid font: " + invalid);
        string temp = Path.Combine(Path.GetTempPath(), "reaction-timer-tests-" + Guid.NewGuid());
        try
        {
            var store = new SettingsStore(temp);
            foreach (int pixels in new[] { 30, 20, 30, 20 })
            {
                var saved = store.Load(); saved.FontSizePixels = pixels; store.Save(saved);
                Assert(store.Load().FontSizePixels == pixels, $"save/reopen preserves {pixels}px");
            }
            File.WriteAllText(store.ConfigPath, "{\"TextScalePercent\":180,\"EffectMappings\":{\"42\":\"Pyrite\"}}");
            var migrated = store.Load();
            Assert(migrated.FontSizePixels == 28 && migrated.EffectMappings[42] == Reaction.Pyrite, "old settings retain mappings and use new pixel default");
            Assert(migrated.RespikeAlertSeconds == 5, "old settings receive five-second respike alert");
            Assert(migrated.SuppressAlertsInTown && migrated.ShowDepletionBar && migrated.HudOpacity == 0.90 && migrated.HudMode == HudDisplayMode.CompactPill,
                "old settings migrate with safe defaults for new fields");
            foreach (int seconds in new[] { 0, 1, 17, 60 })
            {
                migrated.RespikeAlertSeconds = seconds; store.Save(migrated);
                Assert(store.Load().RespikeAlertSeconds == seconds && migrated.Copy().RespikeAlertSeconds == seconds,
                    $"alert duration {seconds}s survives save and copy");
            }
            foreach (var theme in Enum.GetValues<UiTheme>())
            {
                migrated.Theme = theme;
                store.Save(migrated);
                Assert(store.Load().Theme == theme && migrated.Copy().Theme == theme, $"theme {theme} survives save and copy");
            }
            migrated.SuppressAlertsInTown = false;
            migrated.ShowDepletionBar = false;
            migrated.HudMode = HudDisplayMode.RadialDonut;
            migrated.HudOpacity = 0.65;
            migrated.QuickRespikeEnabled = true;
            migrated.QuickRespikeBar = 4;
            migrated.QuickRespikeSlot = 7;
            store.Save(migrated);
            var reloaded = store.Load();
            Assert(!reloaded.SuppressAlertsInTown && !reloaded.ShowDepletionBar &&
                   reloaded.HudMode == HudDisplayMode.RadialDonut && Math.Abs(reloaded.HudOpacity - 0.65) < 0.001 &&
                   reloaded.QuickRespikeEnabled && reloaded.QuickRespikeBar == 4 && reloaded.QuickRespikeSlot == 7,
                "new settings survive save and reload");

            // Hardened SettingsStore: PID .tmp cleanup, .corrupt quarantine (with PID fallback), and per-character isolation
            Assert(Directory.GetFiles(temp, "*.tmp", SearchOption.AllDirectories).Length == 0,
                "atomic save leaves no orphaned .tmp files");
            var badSave = reloaded.Copy();
            badSave.EffectMappings[999] = (Reaction)999;
            bool threwOnBadMapping = false;
            try { store.Save(badSave); }
            catch (InvalidDataException) { threwOnBadMapping = true; }
            Assert(threwOnBadMapping && Directory.GetFiles(temp, "*.tmp", SearchOption.AllDirectories).Length == 0 &&
                   store.Load().QuickRespikeBar == 4,
                "failed save cleans up cleanly and preserves previous valid config");

            var warnings = new List<string>();
            var hardenedStore = new SettingsStore(Path.Combine(temp, "hardened"), msg => warnings.Add(msg));
            File.WriteAllText(hardenedStore.ConfigPath, "{ malformed json 1");
            var recovered1 = hardenedStore.Load();
            string primaryCorrupt = hardenedStore.ConfigPath + ".corrupt";
            Assert(recovered1.FontSizePixels == 28 && warnings.Count == 1 &&
                   File.Exists(primaryCorrupt) && File.ReadAllText(primaryCorrupt) == "{ malformed json 1" &&
                   !File.Exists(hardenedStore.ConfigPath),
                "malformed JSON is moved to .corrupt with warning instead of overwritten");

            File.WriteAllText(hardenedStore.ConfigPath, "{ malformed json 2");
            var recovered2 = hardenedStore.Load();
            string pidCorrupt = $"{hardenedStore.ConfigPath}.{Environment.ProcessId}.corrupt";
            Assert(recovered2.FontSizePixels == 28 && warnings.Count == 2 &&
                   File.Exists(primaryCorrupt) && File.ReadAllText(primaryCorrupt) == "{ malformed json 1" &&
                   File.Exists(pidCorrupt) && File.ReadAllText(pidCorrupt) == "{ malformed json 2" &&
                   !File.Exists(hardenedStore.ConfigPath),
                "second malformed JSON uses PID .corrupt fallback without clobbering prior .corrupt");

            // Per-character key sanitization & profile isolation with shared Theme sync
            Assert(SettingsStore.BuildCharacterKey("Thelanis", "Alchman") == "Thelanis_Alchman" &&
                   SettingsStore.BuildCharacterKey("", "Alchman") == "default_Alchman" &&
                   SettingsStore.BuildCharacterKey("Thelanis", "   ") == "" &&
                   SettingsStore.BuildCharacterKey("Thelanis", "CON") == "Thelanis__CON",
                "BuildCharacterKey handles normal names, missing server, empty char, and Windows reserved names");
            string sanitizedTraversal = SettingsStore.BuildCharacterKey("../evil", "Dr. Boom/\\:*?");
            Assert(!sanitizedTraversal.Contains("..") && !sanitizedTraversal.Contains('/') && !sanitizedTraversal.Contains('\\') &&
                   !sanitizedTraversal.Contains(':') && sanitizedTraversal == "evil_Dr_Boom",
                "BuildCharacterKey strips path traversal and invalid filename characters");

            var charStore = new SettingsStore(Path.Combine(temp, "chars"), msg => warnings.Add(msg));
            var sharedSeed = new Settings { FontSizePixels = 34, Theme = UiTheme.CannithArcane, QuickRespikeBar = 2 };
            charStore.Save(sharedSeed);

            var alice = charStore.LoadForCharacter("Thelanis", "Alice");
            Assert(alice.FontSizePixels == 34 && alice.Theme == UiTheme.CannithArcane && alice.QuickRespikeBar == 2 &&
                   File.Exists(charStore.CharacterConfigPath("Thelanis", "Alice")),
                "new character profile seeds from shared reaction-timer.json");

            alice.FontSizePixels = 42;
            alice.CrimsoniteBar = 3;
            alice.CrimsoniteSlot = 5;
            alice.CrimsoniteSpellDid = 1234;
            alice.QuickRespikeHotkey = "alt + f1";
            alice.EffectMappings[77] = Reaction.Orchidium;
            charStore.SaveForCharacter("Thelanis", "Alice", alice);

            var sharedAfterAlice = charStore.Load();
            Assert(sharedAfterAlice.FontSizePixels == 34 && sharedAfterAlice.CrimsoniteBar == 0 &&
                   sharedAfterAlice.EffectMappings.Count == 0 && sharedAfterAlice.Theme == UiTheme.CannithArcane,
                "SaveForCharacter isolates per-character layout/bars/spells/mappings from shared config");

            var bob = charStore.LoadForCharacter("Thelanis", "Bob");
            Assert(bob.FontSizePixels == 34 && bob.CrimsoniteBar == 0 && bob.EffectMappings.Count == 0 &&
                   bob.Theme == UiTheme.CannithArcane,
                "second character seeds cleanly from shared config without inheriting Alice's overrides");

            bob.FontSizePixels = 20;
            bob.GildleafBar = 6;
            bob.GildleafSlot = 2;
            bob.Theme = UiTheme.FeywildTwilight;
            charStore.SaveForCharacter("Thelanis", "Bob", bob);

            var sharedAfterBob = charStore.Load();
            Assert(sharedAfterBob.Theme == UiTheme.FeywildTwilight && sharedAfterBob.FontSizePixels == 34 &&
                   sharedAfterBob.GildleafBar == 0,
                "SaveForCharacter updates shared Theme when changed without clobbering shared layout/bars");

            var aliceReloaded = charStore.LoadForCharacter("Thelanis", "Alice");
            Assert(aliceReloaded.FontSizePixels == 42 && aliceReloaded.CrimsoniteBar == 3 &&
                   aliceReloaded.CrimsoniteSlot == 5 && aliceReloaded.CrimsoniteSpellDid == 1234 &&
                   aliceReloaded.QuickRespikeHotkey == "Alt+F1" &&
                   aliceReloaded.EffectMappings[77] == Reaction.Orchidium &&
                   aliceReloaded.Theme == UiTheme.FeywildTwilight,
                "LoadForCharacter keeps per-character state isolated while syncing updated shared Theme");

            string bobPath = charStore.CharacterConfigPath("Thelanis", "Bob");
            File.WriteAllText(bobPath, "{ corrupt bob profile");
            int warnBeforeBob = warnings.Count;
            var bobRecovered = charStore.LoadForCharacter("Thelanis", "Bob");
            Assert(bobRecovered.FontSizePixels == 34 && bobRecovered.Theme == UiTheme.FeywildTwilight &&
                   warnings.Count == warnBeforeBob + 1 && File.Exists(bobPath + ".corrupt") && !File.Exists(bobPath),
                "corrupt per-character profile is quarantined to .corrupt and falls back to shared settings");
        }
        finally { Directory.Delete(temp, true); }
        var monitor = new Rectangle(-1920, 0, 1920, 1080);
        Assert(HudPresentation.Position(monitor, new Size(200, 40), 0, 0) == new Point(-1920, 0), "negative monitor origin");
        Assert(HudPresentation.Position(monitor, new Size(200, 40), 1, 1) == new Point(-200, 1040), "HUD stays within monitor at bottom right");
        var active = new TimerView(TimerMode.Active, Reaction.Pyrite, 3.5, 12, false, 0, "");
        Assert(HudPresentation.Text(active, false) == "PYRITE  3.5", "compact countdown text");
        Assert(HudPresentation.Text(active, true) == "PREVIEW  3.5", "preview clearly marked");
        Assert(Math.Abs(HudPresentation.DepletionFraction(active) - (3.5 / 12.0)) < 0.0001, "depletion bar fraction matches remaining/duration");
        Assert(Math.Abs(HudPresentation.WarningFraction(active, 2.0) - (2.0 / 12.0)) < 0.0001, "warning notch fraction matches warning/duration");
        Assert(HudPresentation.CvdSymbol(Reaction.Pyrite) == "▲" && HudPresentation.CvdSymbol(Reaction.Orchidium) == "◆" &&
               HudPresentation.CvdSymbol(Reaction.Verdanite) == "✚", "CVD-safe symbols mapped");
        var alertState = new HudAlertState();
        var expired = active with { Mode = TimerMode.Expired, Remaining = 0, Alarm = 1 };
        Assert(!alertState.Update(active, 0, 5).Enlarged, "active countdown has no respike alert");
        var alert = alertState.Update(expired, 10, 5);
        Assert(alert.Enlarged && alert.BlackBackground && alert.FontSize(30) == 60,
            "expiry doubles text and starts on black");
        Assert(alert.FontSize(160) == 320 && settings.FontSizePixels == 160, "alert doubles maximum font without mutating saved size");
        Assert(!alertState.Update(expired, 10.5, 5).BlackBackground && alertState.Update(expired, 10.5, 5).Enlarged,
            "black background switches off after half a second while text stays large");
        Assert(alertState.Update(expired, 11, 5).BlackBackground, "black background repeats once per second");
        Assert(alertState.Update(expired, 14.9, 60).Enlarged, "appearance change preserves current alert");
        Assert(!alertState.Update(expired, 15, 60).Enlarged, "duration changes do not extend current alert");
        Assert(!alertState.Update(expired, 50, 5).Enlarged, "expired polling and hidden time cannot replay alert");
        Assert(alertState.Update(expired with { Alarm = 2 }, 51, 5).Enlarged, "new expiry alarm starts fresh alert");
        Assert(!alertState.Update(active, 52, 5).Enlarged, "respiking cancels alert immediately");
        Assert(alertState.Update(expired with { Alarm = 3 }, 53, 5).Enlarged, "subsequent expiry alerts again");
        Assert(!alertState.Update(expired with { Mode = TimerMode.Disconnected }, 54, 5).Enlarged, "logout cancels alert");
        Assert(!alertState.Update(expired with { Mode = TimerMode.Paused }, 55, 5).Enlarged, "paused state does not alert");
        Assert(!alertState.Update(expired with { Alarm = 4 }, 56, 0).Enlarged, "zero seconds disables alert");
        Assert(!alertState.Update(expired with { Alarm = 4 }, 57, 5).Enlarged, "enabling alert does not replay an old expiry");
        Assert(alertState.Update(expired with { Alarm = 5 }, 58, 1).Enlarged &&
            !alertState.Update(expired with { Alarm = 5 }, 59, 1).Enlarged, "configured one-second alert ends exactly");
        Assert(new HudAlertFrame(false, false).FontSize(30) == 30, "normal font restored after alert");
        settings.RespikeAlertSeconds = -1; settings.Validate();
        Assert(settings.RespikeAlertSeconds == 0, "negative alert duration bounded");
        settings.RespikeAlertSeconds = 999; settings.Validate();
        Assert(settings.RespikeAlertSeconds == 60, "maximum alert duration bounded");

        // Anti-jitter DynamicTextFitter & BoxWidthRatchet (canonical digits, 2.5% quantization, immediate shrink, 5% grow deadband, ellipsis, bounded caches)
        Assert(DynamicTextFitter.CanonicalizeDigits("PYRITE  12.0") == "PYRITE  88.8" &&
               DynamicTextFitter.CanonicalizeDigits("PYRITE  01.9") == "PYRITE  88.8" &&
               DynamicTextFitter.CanonicalizeDigits("") == "" &&
               DynamicTextFitter.CanonicalizeDigits(null) == "",
            "CanonicalizeDigits maps all 0-9 digits to 8 and handles empty/null");
        const string noDigitHint = "CAST CERULEITE";
        Assert(ReferenceEquals(DynamicTextFitter.CanonicalizeDigits(noDigitHint), noDigitHint),
            "CanonicalizeDigits avoids allocating when no non-8 digits are present");

        // Realistic proportional font measurement where '1' is much narrower than '8'
        static (float Width, float Height) ProportionalFitMeasure(float px, string text)
        {
            float sFactor = px / 28f;
            float w = 0f;
            foreach (char c in text)
            {
                w += c switch
                {
                    '1' => 10.0f * sFactor,
                    '4' or '7' => 14.5f * sFactor,
                    '0' or '2' or '3' or '5' or '6' or '8' or '9' => 18.0f * sFactor,
                    '.' => 5.5f * sFactor,
                    ' ' => 7.0f * sFactor,
                    '…' => 16.0f * sFactor,
                    _ => 15.0f * sFactor
                };
            }
            return (w, 29.0f * sFactor);
        }

        var fitter = new DynamicTextFitter();
        // Zero-jitter across countdown ticks inside a constrained box where '11.1' would naturally fit wider than '88.8'
        string[] countdownSamples = { "PYRITE  12.0", "PYRITE  11.1", "PYRITE  10.0", "PYRITE  99.9", "PYRITE  01.1", "PYRITE  08.8" };
        float? firstCountdownScale = null;
        float? firstCountdownPx = null;
        foreach (string sample in countdownSamples)
        {
            FittedText fit = fitter.Fit("countdown-slot", sample, 28f, 165f, 40f, ProportionalFitMeasure);
            Assert(!fit.Truncated && fit.MeasuredWidth <= 165.25f, $"countdown sample '{sample}' fits without truncation");
            if (firstCountdownScale is null)
            {
                firstCountdownScale = fit.Scale;
                firstCountdownPx = fit.FontPx;
            }
            else
            {
                Assert(MathF.Abs(fit.Scale - firstCountdownScale.Value) < 1e-5f &&
                       MathF.Abs(fit.FontPx - firstCountdownPx!.Value) < 1e-5f,
                    $"countdown sample '{sample}' has 0.000 px scale/font jitter ({firstCountdownScale.Value} == {fit.Scale})");
            }
        }

        // Quantization (2.5% downward steps), immediate shrink, and 5% upward hysteresis deadband
        var hystFitter = new DynamicTextFitter();
        float sInit = hystFitter.ComputeScale("slotA", 100f, 20f, 90f, 40f);
        Assert(MathF.Abs(sInit - 0.90f) < 1e-4f, "exact 90% ratio quantizes to 0.900");
        float sShrink = hystFitter.ComputeScale("slotA", 100f, 20f, 80.9f, 40f);
        Assert(MathF.Abs(sShrink - 0.80f) < 1e-4f, "shrink occurs immediately with downward 2.5% quantization (0.809 -> 0.800)");
        float sHold = hystFitter.ComputeScale("slotA", 100f, 20f, 83.5f, 40f);
        Assert(MathF.Abs(sHold - 0.80f) < 1e-4f, "5% upward deadband suppresses +2.5% shimmer (0.825 holds at 0.800)");
        float sGrow = hystFitter.ComputeScale("slotA", 100f, 20f, 85.0f, 40f);
        Assert(MathF.Abs(sGrow - 0.85f) < 1e-4f, "scale grows back once quantized exceeds cached + 5% deadband (0.850)");
        float sMin = hystFitter.ComputeScale("slotA", 100f, 20f, 20f, 40f);
        Assert(MathF.Abs(sMin - DynamicTextFitter.DefaultMinScale) < 1e-4f, "extreme shrink clamps to DefaultMinScale (0.58)");

        // Truncation with ellipsis when text still exceeds availWidth at minScale
        FittedText clipped = hystFitter.Fit("narrow-slot", "CAST CRIMSONITE NOW", 28f, 95f, 40f, ProportionalFitMeasure);
        Assert(clipped.Truncated && clipped.DisplayText.EndsWith("…", StringComparison.Ordinal) &&
               clipped.MeasuredWidth <= 95.25f && MathF.Abs(clipped.Scale - DynamicTextFitter.DefaultMinScale) < 1e-4f,
            "narrow box at minScale truncates cleanly with ellipsis within availWidth");

        // Adversarial bounds (0 / negative / NaN / tiny width) never throw or overflow
        FittedText tinyFit = hystFitter.Fit("tiny-slot", "PYRITE", 28f, 2f, 40f, ProportionalFitMeasure);
        Assert(tinyFit.Truncated && tinyFit.DisplayText == "" && tinyFit.MeasuredWidth <= 2f,
            "sub-ellipsis availWidth returns safe empty string");
        Assert(MathF.Abs(hystFitter.ComputeScale("nan-slot", float.NaN, 20f, float.NaN, 20f) - DynamicTextFitter.DefaultMinScale) < 1e-4f,
            "NaN bounds clamp safely to minScale");

        // Bounded cache eviction (<= 128 entries)
        for (int i = 0; i < 200; i++)
            hystFitter.ComputeScale("k-" + i, 100f, 20f, 90f, 40f);
        Assert(hystFitter.CachedSlotCount <= DynamicTextFitter.MaxCacheEntries,
            "DynamicTextFitter cache stays bounded at <= 128 entries");

        // BoxWidthRatchet: immediate expand, 1.2s settle before shrink, immediate viewport clamp, bounded cache
        var ratchet = new BoxWidthRatchet();
        Assert(ratchet.Stabilize("pill", 140f, 1900f, 10.0) == 140f, "BoxWidthRatchet seeds initial width");
        Assert(ratchet.Stabilize("pill", 240f, 1900f, 10.1) == 240f, "BoxWidthRatchet expands immediately");
        Assert(ratchet.Stabilize("pill", 150f, 1900f, 10.2) == 240f, "BoxWidthRatchet starts settle window on narrower content");
        Assert(ratchet.Stabilize("pill", 150f, 1900f, 11.39) == 240f, "BoxWidthRatchet holds width before 1.2s settle elapses");
        Assert(ratchet.Stabilize("pill", 150f, 1900f, 11.40) == 150f, "BoxWidthRatchet shrinks cleanly after >= 1.2s settle");
        Assert(ratchet.Stabilize("pill", 300f, 1900f, 12.0) == 300f &&
               ratchet.Stabilize("pill", 260f, 200f, 12.1) == 200f,
            "BoxWidthRatchet immediately clamps to tighter viewport maxWidth");
        for (int i = 0; i < 100; i++)
            ratchet.Stabilize("r-" + i, 120f, 1900f, 12.0);
        Assert(ratchet.CachedSlotCount <= BoxWidthRatchet.MaxEntries,
            "BoxWidthRatchet cache stays bounded at <= 64 entries");

        Console.WriteLine($"{_count} checks passed.");
        if (args.Length == 2 && args[0] == "--contracts") ContractSnapshot.Write(args[1]);
    }
}
