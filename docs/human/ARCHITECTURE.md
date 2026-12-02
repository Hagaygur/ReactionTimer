# Code architecture

## Dual-target layout

Shared pure C# domain logic (`TimerState.cs`, `ReactionMatcher.cs`, `Settings.cs`, `HudPresentation.cs`, `DynamicTextFit.cs`, `UiTheme.cs`) lives in `src/` and is linked directly into `src-dh5/` via `<Compile Link="Shared/..." />` and into `tests/ReactionTimer.Tests.csproj` with zero duplicated state-machine logic.

| Component | DH 5 Beta (`src-dh5/`, `net10.0` `x64`) | DH 4 (`src/`, `net8.0-windows`) |
| --- | --- | --- |
| Plugin entry | `Dh5Plugin.cs` (`VoK.Sdk.IPlugin`, `[PluginId]`, `[PluginIcon("Icon.png")]`) | `ReactionTimerPlugin.cs` (`IDdoPlugin`, `IPluginUI`) |
| Engine | `Dh5TimerEngine` (event-driven active-effect seeding with `0` steady-state `GetActiveEffects()`/`GetHotbarMap()` polling, batched 2-wave `TickAsync()` hydrating `0x1000BBE1..0x1000BEE5` + primer cooldown timers, multi-hop `.dat` SLA/vial `ScanForPrimerSpells`, cooldown-aware 3-primer `InvokeHotbar`/`InvokeAction`, rising-edge `KeyDown`/`KeyUp` hotkey, `/alch` commands) | `TimerEngine` (10 Hz sync worker, `InTown()`, `GetActiveEffects()`, `SettingsStore` warning callback) |
| UI & HUD | `Dh5ReactionTimerUi.cs` (lock-free `ImGuiNET` DX10/11 rendering, `font.CalcTextSizeA` + `dl.AddText` with `DynamicTextFitter` & `BoxWidthRatchet`, `LiveViewForRender` 60–240 FPS interpolation, `CompactPill` or inscribed-chord `RadialDonut`, fixed header badge column, DPI-safe 2-digit steppers, `AutoHideWhenNotAlchemist`) | `ReactionTimerUi.cs` + `SettingsDialog.cs` + STA GDI+ DIB `HudWindow.cs` / `NativeHud.cs` (using shared `DynamicTextFitter` & `BoxWidthRatchet`) |

## State, time & DDO Alchemist behavior

Effect instance IDs identify active applications; definition IDs (DIDs) identify the kind of effect and key saved `EffectMappings` overrides. Automatic spike recognition requires `"spike"` plus `"reaction"`, `"Pyrite"`, `"Orchidium"`, or `"Verdanite"` with `duration <= 30s`.

On DH 5 (`v1.2.0`), `Dh5TimerEngine.TickAsync()` runs a batched 2-wave async scan:
1. **Wave 1:** Launches `InTownAsync()` and `GetCurrentCharacterAsync()` concurrently via `Task.WhenAll`.
2. **Wave 2:** Hydrates all 8 verified DDO Alchemist engine properties (`AlchemistPropertyIds` `0x1000BBE1..0x1000BEE5`) via `me.UpdateProperties(...)`, re-checks `!me.IsDeleted`, and populates `AlchemistLevel`, authoritative `EngineStance`, `MostRecentPrimer`, and `PredictedNextSpike`.

Authoritative `EngineStance` takes precedence over string-matched base-stance effects (`ReactionMatcher.MatchBaseStance`) to drive next-primer hints (`Pyrite -> Ceruleite`, `Orchidium -> Gildleaf`, `Verdanite -> Crimsonite`) and stance-aware 3-primer Quick Re-Spike (`QuickRespikeResolver.Resolve`). When `AutoHideWhenNotAlchemist` is `true` and hydrated `AlchemistLevel == 0` with no active spike or preview/move mode, `HudPresentation.ShouldAutoHideHud` hides the idle HUD.

When `SuppressAlertsInTown` is enabled, `InTown`/`InTownAsync()` or `effect.IsPaused` suppresses `RE-SPIKE` flashing and expiry audio, showing calm `TOWN  PAUSED` / `TOWN  RESTING` instead.

## Threading, rendering & persistence

- **DH 5:** `Dh5Plugin.ImGui_Render()` is lock-free and performs zero disk I/O per frame (`Volatile.Read` settings/effects + immutable `Dh5HudSnapshot`). `TimerState.Read(now)` publishes `ActiveEndMonotonic`, enabling `HudPresentation.LiveViewForRender` to interpolate depletion smoothly at 60–240 FPS. `font.CalcTextSizeA` (1:1 with `dl.AddText`, avoiding `ImGui.PushFont` DPI double-scaling), `DynamicTextFitter` (canonical `'8'` digits, `2.5%` downward quantization, `5%` upward hysteresis deadband), `BoxWidthRatchet` (`1.2s` shrink settle), `PushClipRect`/`PopClipRect`, cached `TabularMetrics`, and fixed header badge width (`ComputeHeaderBadgeColumnWidth`) guarantee `0.000 px` jitter and `0` text bleed across `CompactPill` and `RadialDonut`. Interactive drag/resize uses transient preview state and persists only on mouse release.
- **DH 4:** `HudController` owns a dedicated WinForms STA message loop, reading immutable `TimerView` snapshots via `Volatile`. `HudWindow` reuses a premultiplied-alpha DIB surface, caches per-pixel-size `TabularMetrics`, commits `UpdateLayeredWindow` (`Present`) before syncing `ClientSize`/`Location`, renders an optional 6px analog depletion bar (`ShowDepletionBar`) with a `WarningSeconds` tick mark, applies `IsWineRuntime` (`ntdll!wine_get_version`) guards, and preserves `(1,1)` corner pixel contracts during `RE-SPIKE`.
- **Persistence (`SettingsStore`, 29 properties):** Writes atomically via PID+GUID `.tmp` + `File.Move(..., overwrite: true)` with error cleanup, and quarantines malformed JSON to `.corrupt` (with PID fallback) without silently overwriting defaults. On DH 5, `Dh5TimerEngine` debounces writes off-thread (`250 ms` under `_diskLock`), flushes synchronously on character swap and `Dispose()`, and stores per-character profiles under `characters/<server>_<characterName>.json` while syncing shared `Theme` via root `reaction-timer.json`.

Agent counterpart: [Code map and invariants](../agents/CODE.md).
