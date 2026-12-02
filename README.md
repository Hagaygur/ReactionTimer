# Alchemist Reaction Timer



https://github.com/user-attachments/assets/b2a25192-92f7-4353-b99f-6ce6025b6728



[![Latest Release](https://img.shields.io/github/v/release/Hagaygur/ReactionTimer?label=Latest%20Release)](https://github.com/Hagaygur/ReactionTimer/releases/latest)
[![Build, test and release](https://img.shields.io/github/actions/workflow/status/Hagaygur/ReactionTimer/build.yml?label=CI)](https://github.com/Hagaygur/ReactionTimer/actions/workflows/build.yml)
[![Repository](https://img.shields.io/badge/GitHub-Hagaygur%2FReactionTimer-181717?logo=github)](https://github.com/Hagaygur/ReactionTimer)

**[Download Latest Release](https://github.com/Hagaygur/ReactionTimer/releases/latest)** · [Repository Home](https://github.com/Hagaygur/ReactionTimer) · [Documentation Map](docs/README.md) · [CI & Signing Guide](GITHUB.md) · [Agent Guide](AGENTS.md)

A Dungeon Helper plugin for **Dungeons & Dragons Online (DDO)** Alchemist Reaction Spikes. Runs inside Dungeon Helper with no RTSS or external timer executable, providing a rock-steady, zero-twitch countdown HUD across **Dungeon Helper 5 Beta** (`VoK.Sdk 5.3.0.0`, `.NET 10 x64` in-game `ImGuiNET` overlay) and **Dungeon Helper 4** (`VoK.Sdk 4.2.1.0`, `.NET 8 Windows`).

> [!IMPORTANT]
> **Choose the right ZIP before installing:**
> - **Dungeon Helper 5 Beta:** download **`ReactionTimer-X.Y.Z-dh5-plugin.zip`** (`Plugins -> Install from zip`).
> - **Dungeon Helper 4:** download **`ReactionTimer-X.Y.Z-dh4-plugin.zip`** (`Settings -> Add plugin from zip file`).
> - **Never install `ReactionTimer-X.Y.Z-source.zip`** into Dungeon Helper — that archive is source code and CI/dev files only.

> [!NOTE]
> **Support & Testing Policy:**
> **Dual Dungeon Helper 4 + Dungeon Helper 5 Beta testing covered releases through `v1.1.1`. Starting in `v1.2.0`, new runtime testing focuses on Dungeon Helper 5 Beta** (`ReactionTimer-1.1.1-dh4-plugin.zip` and `ReactionTimer-1.2.0-dh4-plugin.zip` remain available on [GitHub Releases](https://github.com/Hagaygur/ReactionTimer/releases/latest), with `v1.2.0-dh4-plugin.zip` inheriting portable core & `SettingsStore` hardening).
>
> - **Dungeon Helper 5 Beta (`v1.2.0`):** Verified locally and in CI with `152` portable C# behavioral/contract checks, `32` Python policy/SDK/signing/README checks, `Dh5Smoke --require-signed` (`82` checks: `60` DLL/engine/UI/security checks + `22` signed archive/entitlement/manifest/Authenticode checks covering 8-entry signed root layout, all 4 `DungeonHelper.dll` security constraint rules, 2-wave async property hydration, 2-hop `Spell_Master`/`Usage_Usable_m_didAction` primer scanning, stance-aware 3-primer Quick Re-Spike, rising-edge hotkeys, per-character profiles & logout isolation, sparse `AutoHideWhenNotAlchemist`, `LiveViewForRender`, and `0.000 px` `TabularMetrics` zero-jitter), plus local `TrustProbe` verification against real DH `5.0.858` `DungeonHelper.dll` (`퉧.퉍.퉧`), `AuthenticodeVerifier.IsSignatureValid`, and `PluginTrustGate`. Live DDO DX10/11 in-game session verification remains a user integration check.
> - **Dungeon Helper 4 (`v1.1.1` / `v1.2.0`):** Dual DH 4 + DH 5 Beta verification covered through `v1.1.1`; `v1.2.0-dh4-plugin.zip` continues to compile cleanly (`0` warnings/errors) and pass `WindowsSmoke` (3-entry runtime ZIP, `SettingsDialog` + 3 themes, 11-tick `0 px` zero-twitch HUD layout, `(1,1)` corner pixel contract, and enlarged `RE-SPIKE` checks), sharing portable `SettingsStore` hardening. Live DDO gameplay and Lossless Scaling WGC/DXGI capture remain user integration checks.
> - **Linux / Wine / Proton:** Full solution cross-compilation (`Debug` + `Release`), `152` C# checks, `32` Python checks, and `Dh5Smoke` run on Ubuntu in GitHub Actions CI. `IsWineRuntime` (`ntdll!wine_get_version`) guards DH 4 capture exclusion and foreground checks; live Linux/Wine DDO gameplay has not been tested.

## DDO Alchemist mechanics & engine telemetry (`v1.2.0`)

Alchemists pair three Spell Primers (**Crimsonite**, **Gildleaf**, **Ceruleite**) into persistent Reactions; transitioning into a different Reaction grants a temporary **12-second Reaction Spike**:

| Reaction Spike | Primers | Primary Role & Buff Focus | CVD Glyph & Tag | Next-Primer Hint |
| --- | --- | --- | --- | --- |
| **Pyrite** | Crimsonite + Gildleaf | DPS burst: elemental/poison Spellpower, Spell Crit, SP cost reduction | `▲ PYR` (Amber-Gold) | Cast **Ceruleite** |
| **Orchidium** | Crimsonite + Ceruleite | Survival burst: PRR + MRR / Elemental Resistance | `◆ ORC` (Arcane Violet) | Cast **Gildleaf** |
| **Verdanite** | Gildleaf + Ceruleite | Healing & CC burst: Positive/Negative Spellpower + Transmutation/Conjuration DCs | `✚ VRD` (Alchemy Emerald) | Cast **Crimsonite** |

- **DDO Alchemist engine property hydration (`v1.2.0`, DH 5):** On every background scan, `Dh5TimerEngine` runs a 2-wave async batch (`InTownAsync()` + `GetCurrentCharacterAsync()` concurrently, then `me.UpdateProperties(...)` for all 8 verified DDO Alchemist properties `0x1000BBE1..0x1000BEE5`: `CharacterAlchemistLevel` `0x1000BBE1`, `CharacterIsAlchemistGreen` `0x1000BD99`, `CharacterIsAlchemistPurple` `0x1000BD9A`, `CharacterIsAlchemistOrange` `0x1000BD9B`, `CharacterMostRecentSpellColor` `0x1000BEE5`, and `AlchemistBlue/Red/YellowCount` `0x1000BD96..0x1000BD98`). Authoritative engine stance takes precedence over string-matched base-stance effects and powers `PredictedNextSpike` + `AutoHideWhenNotAlchemist`.
- **Auto-hide on non-Alchemist characters (`AutoHideWhenNotAlchemist`):** Enabled by default (`true`). When hydrated `AlchemistLevel == 0` and no spike or preview/move mode is active, the idle HUD hides automatically; toggle in the **HUD** tab or via `/alch autohide [on|off]`.
- **Town & shrine pause suppression:** In taverns/airships (`InTown`) or at rest shrines (`IsPaused`), `SuppressAlertsInTown` suppresses `RE-SPIKE` flashing and expiry sound and shows calm `TOWN  PAUSED` / `TOWN  RESTING`.

## Overlay, Quick Re-Spike & persistence features

- **Smooth 60–240 FPS depletion interpolation (`ActiveEndMonotonic`, `v1.2.0`):** `TimerState.Read(now)` publishes `ActiveEndMonotonic`, allowing `HudPresentation.LiveViewForRender` to interpolate remaining spike duration smoothly on every DX10/11 frame between background 10 Hz scans without mutating engine state.
- **Zero-twitch tabular countdown & dynamic text fitting (`DynamicTextFitter` / `BoxWidthRatchet`, `v1.2.3`):** Both DH 4 (`HudWindow.TabularMetrics`) and DH 5 (`Dh5ReactionTimerUi.TabularMetrics` + `font.CalcTextSizeA` 1:1 with `dl.AddText` + fixed header badge column `ComputeHeaderBadgeColumnWidth`) lay out countdown digits (`0–9`), `.`, and `~` in fixed-width tabular cells with constant `>= 2` integer columns (`12.0` -> `0.0`). Shared `DynamicTextFitter` (`src/DynamicTextFit.cs`) uses canonical `'8'` digit templates, `2.5%` downward scale quantization, immediate shrink, a `5%` upward hysteresis deadband, inscribed radial-hole chord bounds (`ComputeRadialInnerFit`), `BoxWidthRatchet` (`1.2s` settle before shrinking), and clip rects (`PushClipRect`/`PopClipRect`) so `CompactPill`, `RadialDonut` (including `primerHint`), and 2-digit `Bar`/`Slot` steppers exhibit `0.000 px` jitter and `0` bounding-box overflow across all DPIs and viewports.
- **Event-driven active effects & cooldown-aware 3-primer Quick Re-Spike (`v1.2.0`–`v1.2.4`, DH 5):** `Dh5TimerEngine` seeds active effects on character attach (`<= 3` empty startup checks) and then tracks `OnEffectExpress` (handling negative `ApplicationTimestamp` elapsed offsets without subtracting `GetServerTimestamp()`), `OnEffectUpdateDuration`, and `OnEffectSuppress` with `0` steady-state `GetActiveEffects()` polling (and `0` steady-state `GetHotbarMap()` polling via `OnHotbarChange`). Quick Re-Spike (`QuickRespikeEnabled = false` by default) configures per-primer **Crimsonite**, **Gildleaf**, and **Ceruleite** hotbar slots (`Bar` `1–20`, `Slot` `1–10`) or direct Spell/SLA DIDs (plus optional generic fallback `QuickRespikeBar`/`QuickRespikeSlot`/`QuickRespikeSpellDid`). **Scan Hotbars & Spellbook for Primers** traverses multi-hop `.dat` links (`0x10001AE9`, `0x100011AF`, `0x10005CFD`/`0x10005CFB`, `0x10001801`, `0x10001809`, `0x1000354D`/`0x100087D6`, `0x100011CB`, `0x100011AD`) across hotbars (including `ItemIid != 0` Alchemist vials verified by `Spell_Modifier2Flags`), spellbooks, `Enhancements`/`DestinyTrees` (preserving outer active SLA Feat DIDs), and `ICharacter.Properties` build-data fallbacks. Before dispatching via `InvokeHotbar` or `InvokeAction`, `ResolveCooldownTimerPropertyIds` + `TryInvokeQuickRespike` evaluate hydrated server-time cooldown timers (`0x10001DCA`/`0x10001DC6`/`0x10001DC7`, preserving active SLA `Timer1` ahead of `GrantedSpell` timers, resolving multi-selector `0x10002CB1 Spell_Selector` & `0x10002CB2 Spell_Choice_Array` chains, resolving hotbar `ItemIid > 0 && ReferenceDid == 0` items/clickies via bounded `GetEntityAsync` caching, and passively learning unmapped cooldown timers via coalesced post-cast `UpdateAsync` probes on Quick Re-Spike / `OnHotbarUsage`) and fall back to a ready generic target when the primary primer is cooling down.
- **Lock-free render & per-character `SettingsStore` (`v1.2.0`):** `Dh5ReactionTimerUi.Render()` is lock-free and performs zero disk I/O per frame (`Volatile.Read` snapshots; drag/resize persists only on mouse release). Saves debounce off-thread (`250 ms`) with synchronous flush on character swap and `Dispose()`. Per-character profiles live under `characters/<server>_<characterName>.json` (sharing `Theme` via root `reaction-timer.json`). Atomic PID+GUID `.tmp` writes prevent torn files, and malformed JSON is quarantined to `.corrupt` (with PID fallback) without silently clobbering user data.
- **Analog depletion bar & 3 shared DDO × Material Design 3 themes (`UiTheme`):** Optional 6px smooth depletion bar (`ShowDepletionBar`) with `WarningSeconds` tick mark, bounded `<= 2 Hz` **RE-SPIKE** alert (`RespikeAlertSeconds`), exact `10–160px` `FontSizePixels`, and 3 shared themes (`Theme` or `/alch theme`):
  - `EberronGold` (*Eberron Obsidian & Gold*, default): `#111318`/`#1A1D24`/`#222630`/`#2C313E`, outline `#4A5368`, primary `#E2B75B`, secondary `#56CCF2`.
  - `CannithArcane` (*House Cannith Arcane Forge*): `#0E141D`/`#151E2B`/`#1D293A`/`#27364B`, outline `#455D7A`, primary `#56CCF2`, secondary `#D4A359`.
  - `FeywildTwilight` (*Feywild Eldritch Twilight*): `#15111E`/`#1E182B`/`#282039`/`#332949`, outline `#584875`, primary `#CDA4FF`, secondary `#6EE7B7`.
- **DH 4 overlay (`net8.0-windows`):** Independent top-level, click-through GDI+ DIB window with `WDA_EXCLUDEFROMCAPTURE` (for Lossless Scaling) and `IsWineRuntime` (`ntdll!wine_get_version`) Wine/Proton fallbacks.
- **DH 5 Beta overlay (`net10.0`, `x64`, `ImGuiNET`):** Renders directly inside DDO's DX10/11 frame (no separate HWND or Lossless Scaling duplication), offering **Compact Pill + Depletion Bar** (`CompactPill`) or **Single-Arc Radial Donut** (`RadialDonut`) via `HudMode`, an Astral Blue Spell Points (`SP`) micro-bar (`ShowSpellPointsBar`), interactive 20s drag/corner-resize/wheel-font/Ctrl+wheel-opacity, and `/alch` chat commands.

## Install or update

Download the runtime archive for your host from [GitHub Releases](https://github.com/Hagaygur/ReactionTimer/releases/latest) (**never** install `ReactionTimer-X.Y.Z-source.zip` into Dungeon Helper):

### Option A: Dungeon Helper 5 Beta (`5.3.0.0`, `x64`)

1. Close DDO. In Dungeon Helper 5 Beta, open **Plugins → Install from zip** and select **`ReactionTimer-X.Y.Z-dh5-plugin.zip`**.
2. The archive is Authenticode- and manifest-signed for plugin **`Alch Reaction Timer`** (`fc0b3f68-e30d-4d1f-b2ac-4e5d62bb1725`, community entitlement by `Warned`) with all 8 canonical files at archive root, and declares `UpdateSource` pointing to the hosted release `plugin.metadata` (SHA-512 verified) for DH 5 in-app auto-updates.
3. Launch DDO in **DX10 or DX11** (`x64`). Shared settings live at `%LocalAppData%\DungeonHelperData\plugins\Alch Reaction Timer\reaction-timer.json` and per-character profiles at `...\characters\<server>_<characterName>.json`.

### Option B: Dungeon Helper 4 (`4.2.1.0`)

1. Close DDO. In Dungeon Helper 4, choose **Settings → Add plugin from zip file** and select **`ReactionTimer-X.Y.Z-dh4-plugin.zip`**.
2. If prompted because `ReactionTimer` already exists, choose **Yes** to overwrite.
3. Fully exit DH from its tray icon, restart it, then launch DDO.
4. Click the amber stopwatch icon. Only `plugins/ReactionTimer/VoK.ReactionTimer.{dll,deps.json,metadata}` are in this ZIP.

If DH 4 refuses the update or a file is locked, fully close DDO and DH, extract the ZIP, and copy the contents of `plugins/ReactionTimer` into `%APPDATA%\Dungeon Helper\plugins\ReactionTimer\` while preserving your settings and logs.

## Configure, play & DH 5 `/alch` commands

- **DH 5 Beta:** Click the toolbar icon to toggle the Material-tabbed config window (`HUD | Spikes | Quick-Cast | Diagnostics`), or use in-game `/alch` chat commands:
  - `/alch status` — prints current spike state, hydrated `Alch Lv`, active stance + next primer, `Engine Stance`, `Next Spike` prediction, and Spell Points.
  - `/alch warn <0-10>` — sets `WarningSeconds`.
  - `/alch hud [on|off|pill|donut]` — toggles HUD visibility or switches between `CompactPill` and `RadialDonut`.
  - `/alch autohide [on|off]` — toggles `AutoHideWhenNotAlchemist` (auto-hides idle HUD on non-Alchemist characters).
  - `/alch town [on|off]` — toggles `SuppressAlertsInTown`.
  - `/alch theme <eberron|cannith|feywild>` — switches `Theme` live across `EberronGold`, `CannithArcane`, and `FeywildTwilight`.
  - `/alch respike` — triggers stance-aware Quick Re-Spike (`InvokeHotbar` or `InvokeAction` fallback; refuses safely while `QuickRespikeEnabled` is off or unconfigured).
  - `/alch reset` — resets `HudX` (`0.5`), `HudY` (`0.72`), `FontSizePixels` (`28`), and `HudOpacity` (`0.90`).
- **DH 4:** Open the stopwatch control panel (`Settings / effects`) to set `FontSizePixels`, `WarningSeconds`, `RespikeAlertSeconds`, `Theme`, `SuppressAlertsInTown`, `ShowDepletionBar`, or DID overrides. Use **Preview** (12s countdown + RE-SPIKE) and **Move (20s)** (click-through restores automatically after 20s).

### Settings reference (`reaction-timer.json` & `characters/<server>_<char>.json`)

All **29** persisted `Settings` properties (validated on load and save):

| Property | Type | Default | Range / Notes |
| --- | --- | --- | --- |
| `WarningSeconds` | `double` | `2` | `0–10` seconds before expiry for warning color |
| `SoundOnExpiry` | `bool` | `false` | Optional chime on expiry (suppressed in town/shrine pause when `SuppressAlertsInTown` is true) |
| `RespikeAlertSeconds` | `int` | `5` | `0–60` seconds for enlarged RE-SPIKE alert (`0` disables) |
| `FontSizePixels` | `int` | `28` | `10–160` exact integer pixels |
| `HudEnabled` | `bool` | `true` | Enables/disables the gameplay HUD (`Preview` and `Move` still show temporarily) |
| `HudX` | `double` | `0.5` | `0–1` normalized horizontal anchor |
| `HudY` | `double` | `0.72` | `0–1` normalized vertical anchor |
| `SuppressAlertsInTown` | `bool` | `true` | Suppresses `RE-SPIKE` flash/sound in taverns/airships and paused shrines |
| `ShowDepletionBar` | `bool` | `true` | Draws the 6px peripheral analog depletion bar + warning tick mark |
| `Theme` | `UiTheme` | `EberronGold` | `EberronGold`, `CannithArcane`, or `FeywildTwilight` (synced across character profiles) |
| `HudMode` | `HudDisplayMode` | `CompactPill` | `CompactPill` or `RadialDonut` (DH 5 ImGui HUD layout) |
| `HudOpacity` | `double` | `0.90` | `0.25–1.00` DH 5 HUD backdrop/card opacity |
| `ShowSpellPointsBar` | `bool` | `true` | Shows Astral Blue Spell Points micro-bar under DH 5 HUD |
| `AutoHideWhenNotAlchemist` | `bool` | `true` | Auto-hides idle DH 5 HUD when hydrated `AlchemistLevel == 0` |
| `QuickRespikeEnabled` | `bool` | `false` | Gates DH 5 Quick Re-Spike (`InvokeHotbar`/`InvokeAction`; off by default for safety) |
| `QuickRespikeHotkey` | `string` | `""` | Optional normalized key chord (e.g., `Alt+R`, `Ctrl+Shift+F5`) for rising-edge Quick Re-Spike |
| `QuickRespikeBar` | `int` | `0` | `0–20` generic fallback hotbar index (`0` = unset) |
| `QuickRespikeSlot` | `int` | `0` | `0–10` generic fallback hotbar slot (`0` = unset) |
| `QuickRespikeSpellDid` | `int` | `0` | `>= 0` generic fallback Spell DID for `InvokeAction` (`0` = unset) |
| `CrimsoniteBar` | `int` | `0` | `0–20` Crimsonite primer hotbar index (`0` = unset; breaks Verdanite) |
| `CrimsoniteSlot` | `int` | `0` | `0–10` Crimsonite primer hotbar slot (`0` = unset) |
| `CrimsoniteSpellDid` | `int` | `0` | `>= 0` Crimsonite primer Spell DID fallback (`0` = unset) |
| `GildleafBar` | `int` | `0` | `0–20` Gildleaf primer hotbar index (`0` = unset; breaks Orchidium) |
| `GildleafSlot` | `int` | `0` | `0–10` Gildleaf primer hotbar slot (`0` = unset) |
| `GildleafSpellDid` | `int` | `0` | `>= 0` Gildleaf primer Spell DID fallback (`0` = unset) |
| `CeruleiteBar` | `int` | `0` | `0–20` Ceruleite primer hotbar index (`0` = unset; breaks Pyrite) |
| `CeruleiteSlot` | `int` | `0` | `0–10` Ceruleite primer hotbar slot (`0` = unset) |
| `CeruleiteSpellDid` | `int` | `0` | `>= 0` Ceruleite primer Spell DID fallback (`0` = unset) |
| `EffectMappings` | `Dictionary<int, Reaction>` | `{}` | Explicit effect DID overrides (`Pyrite`, `Orchidium`, `Verdanite`) |

## If a real spike is not recognized

Automatic detection requires `"spike"` plus `"reaction"`, `"Pyrite"`, `"Orchidium"`, or `"Verdanite"` in the effect name; permanent and long-lived effects (`> 30s`) are excluded from spike tracking (persistent reactions and hydrated engine stance properties are tracked separately for next-primer hints).

- **DH 5 Beta:** Open the **Diagnostics** tab (active effects refresh automatically), trigger a spike, select the temporary effect, choose its reaction, and click **Track Selected** (commits immediately with no separate `Refresh` or `Save` step).
- **DH 4:** Open **Settings / effects**, trigger a spike, click **Refresh**, select the temporary effect, choose its reaction, click **Track selected**, then **Save**.

**Export diagnostics** writes effect names, IDs, durations, and settings to `reaction-timer-effects.json` in the plugin data directory. The plugin makes no network requests and sends no game inputs unless you explicitly configure and trigger DH 5 Quick Re-Spike.

## Lossless Scaling & platform status

- **Windows 11:** Verified locally with .NET 10 SDK compilation (`0` warnings/errors), `152` C# behavioral checks, `32` Python checks, DH 4 `WindowsSmoke`, DH 5 `Dh5Smoke --require-signed` (`82` checks; `60` bare-DLL), and real DH `5.0.858` `DungeonHelper.dll` `퉧.퉍.퉧` / `AuthenticodeVerifier` / `PluginTrustGate` verification. On DH 5 Beta, ImGui renders inside DDO's DX10/11 frame with no separate HWND. On DH 4 with Lossless Scaling, confirm `Capture exclusion: ON` and test Preview in WGC and DXGI with the configuration panel closed (Windows accepting `WDA_EXCLUDEFROMCAPTURE` `0x11` is not proof that every LS backend honors it).
- **Linux / Wine / Proton:** Solution builds (`Debug` + `Release`), portable C# checks, Python policy/SDK/signing/README checks, and `Dh5Smoke` cross-compile and execute on Ubuntu in GitHub Actions CI. `IsWineRuntime` (`ntdll!wine_get_version`) guards DH 4 capture exclusion (`WDA_EXCLUDEFROMCAPTURE`) and foreground checks on Wine/Proton; live Linux/Wine DDO gameplay has not been tested.

## Implementation, research basis & rebuilding

Thin SDK callbacks enqueue work onto non-blocking engines (`Dh5TimerEngine` on DH 5 with batched 2-wave async polling, 8-property Alchemist hydration, lock-free `Volatile.Read` UI snapshots, 250ms debounced per-character `SettingsStore`, and `ImGuiNET` dynamic font sizing; `TimerEngine` on DH 4 with 10 Hz worker + STA GDI+ DIB `HudWindow`). Developer docs live in [docs/README.md](docs/README.md), [GITHUB.md](GITHUB.md), and [AGENTS.md](AGENTS.md).

### Design & academic HCI references

- **Glanceable analog progress & prospective memory offloading:** Myers (1985, [CHI '85](https://doi.org/10.1145/317456.317459)); Risko & Gilbert (2016, [TiCS](https://doi.org/10.1016/j.tics.2016.07.002)); Blascheck et al. (2019, [IEEE TVCG](https://doi.org/10.1109/TVCG.2018.2865142) — single-arc donut `<220 ms` and horizontal bar `<300 ms`, avoiding multi-ring radial gauges).
- **Calm peripheral displays & bounded alarm urgency:** Weiser & Brown (1997, [Springer](https://doi.org/10.1007/978-1-4612-0685-9_6)); Matthews et al. (2004, [UIST '04](https://doi.org/10.1145/1029632.1029676); 2007, [HCI](https://doi.org/10.1080/07370020701307997)); Edworthy, Loxley & Dennis (1991, [Human Factors](https://doi.org/10.1177/001872089103300206)); Edworthy & Hellier (2006, [BJA](https://doi.org/10.1093/bja/ael114)); Sweetser & Wyeth (2005, [GameFlow](https://doi.org/10.1145/1077246.1077253)); Desurvire & Wiberg (2009, [PLAY](https://doi.org/10.1007/978-3-642-02774-1_60)).
- **Colorblind-safe encoding & Material Dark hierarchy:** Okabe & Ito (2008, [CUD](https://jfly.uni-koeln.de/color/)); W3C WCAG 2.2 ([2.3.1 Three Flashes `<=3 Hz`](https://www.w3.org/WAI/WCAG22/Understanding/three-flashes-or-below-threshold.html), [2.5.8 Target Size](https://www.w3.org/WAI/WCAG22/Understanding/target-size-minimum.html)); Google Material Design 3 ([Dark Tonal Elevation](https://m3.material.io/styles/elevation/overview)).

### Rebuilding from source

Extract `ReactionTimer-X.Y.Z-source.zip` and run from the repository root (with .NET 10 SDK, Python 3, OpenSSL/SignTool, and pinned SDKs):

```powershell
./ci/Get-Sdk.ps1
./build.ps1 -DungeonHelperDir $env:DH_SDK_DIR -Dh5SdkDir $env:DH5_SDK_DIR -Version 1.2.0 -AllowUnsigned
# Signed DH 5 bundle (supply your author key path via -KeyFile or DH_AUTHOR_KEY_FILE/DH_AUTHOR_KEY_B64):
./build.ps1 -DungeonHelperDir $env:DH_SDK_DIR -Dh5SdkDir $env:DH5_SDK_DIR -Version 1.2.0 -KeyFile C:\path\to\author.key
```

## Release history

- **`v1.2.4`** — Expanded DH 5 cooldown timer resolution in `Dh5TimerEngine`: added `0x10002CB1` (`Spell_Selector`) and `0x10002CB2` (`Spell_Choice_Array`) traversal so multi-selector spells (`Greater Evolution`, `Resist Energy`, elemental selectors) resolve all 3 cooldown timers (`Timer1..3`); added bounded `_itemActionDidCache` + `GetEntityAsync` resolution for hotbar inventory items/clickies (`ItemIid > 0 && ReferenceDid == 0`, including direct `WeeniePropertyCollection` timer seeding); and added coalesced off-lock post-cast `UpdateAsync` passive cooldown timer learning (`_learnedCooldownTimers`, triggered on Quick Re-Spike / `OnHotbarUsage`) so actions without static `.dat` timers still hydrate and enforce server-time cooldowns.
- **`v1.2.3`** — Added shared anti-jitter `DynamicTextFitter` + `BoxWidthRatchet` (`font.CalcTextSizeA` 1:1 with `dl.AddText`, zero `ImGui.PushFont`, canonical `'8'` digits, `2.5%` quantization, `5%` upward deadband, inscribed `RadialDonut` inner-hole chords, zero-bleed `primerHint`, and DPI-safe 2-digit `Bar`/`Slot` steppers); switched DH 5 active-effect tracking to event-driven seeding (`0` steady-state `GetActiveEffects()` / `GetHotbarMap()` polling via `OnEffectExpress`/`Update`/`Suppress` and `OnHotbarChange`, with `GetServerTimestamp()`-free `ComputeExpressRemaining`); expanded multi-hop `.dat` primer scanning across Alchemist hotbar vials (`ItemIid != 0` with `Spell_Modifier2Flags` verification), Bombardier/Apothecary/Vile Chemist `Enhancements`/`DestinyTrees` SLAs, and `ICharacter.Properties` build-data fallbacks; and added DH 5 server-time cooldown readiness checks (`ResolveCooldownTimerPropertyIds` preserving SLA `Timer1` ahead of spellbook timers) + signed `plugin.metadata.sig` update feed.
- **`v1.2.0`** — DDO Alchemist engine property hydration (`0x1000BBE1..0x1000BEE5`) via batched 2-wave async scan (`AlchemistLevel`, authoritative `EngineStance`, `MostRecentPrimer`, `PredictedNextSpike`); `AutoHideWhenNotAlchemist` + `/alch autohide`; stance-aware 3-primer Quick Re-Spike (`Crimsonite`/`Gildleaf`/`Ceruleite` hotbar or Spell DID fallback, 2-hop `Spell_Master`/`Usage_Usable_m_didAction` `ScanForPrimerSpells` hotbar+spellbook scanner, rising-edge `QuickRespikeHotkey`); smooth 60–240 FPS depletion interpolation (`ActiveEndMonotonic` + `LiveViewForRender`); lock-free `ImGui_Render()` + 250ms debounced off-thread per-character `SettingsStore` (`characters/<server>_<char>.json`, `.corrupt` quarantine, PID+GUID `.tmp` atomic writes); fixed header badge column (`ComputeHeaderBadgeColumnWidth`) eliminating `SameLine()` jitter; expanded `/alch status`; `152` unit checks + `82` signed `Dh5Smoke` checks (`60` bare-DLL).
- **`v1.1.1`** — Eliminated countdown HUD twitching on both DH 4 (`HudWindow.TabularMetrics` + atomic `UpdateLayeredWindow` ordering) and DH 5 Beta (`Dh5ReactionTimerUi.TabularMetrics` across `CompactPill` and `RadialDonut`); added `Dh5Smoke` 4-rule DH 5 security-constraint scanner + `11`-tick zero-jitter checks in `WindowsSmoke` and `Dh5Smoke`; overhauled `README.md` and established the DH 4 + DH 5 Beta testing cutoff through `v1.1.1`.
- **`v1.1.0`** — Dual **Dungeon Helper 4** (`ReactionTimer-1.1.0-dh4-plugin.zip`, `net8.0-windows`, `VoK.Sdk 4.2.1.0`) + **Dungeon Helper 5 Beta** (`ReactionTimer-1.1.0-dh5-plugin.zip`, `net10.0` `x64`, `VoK.Sdk 5.3.0.0`, community-entitlement & Authenticode signed, in-frame `ImGuiNET` Compact Pill / Radial Donut HUD, SP micro-bar, `/alch` commands, optional `InvokeHotbar` Quick Re-Spike); 3 shared DDO × Material Design 3 themes (`EberronGold`, `CannithArcane`, `FeywildTwilight`); `SuppressAlertsInTown`, `ShowDepletionBar`, base-stance next-primer hints, `IsWineRuntime` Wine/Proton fallbacks, `Dh5Smoke`, and orphan-tag CI fix (`--tag-floor`).
- **`v1.0.1`** *(git tag only; no GitHub Release assets published)* — README documentation update.
- **`v1.0.0`** — Initial stable DH 4 release with independent transparent click-through HUD, exact `10–160px` integer font input, `WDA_EXCLUDEFROMCAPTURE`, and effect DID overrides.

References: [SetWindowDisplayAffinity](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setwindowdisplayaffinity), [extended window styles](https://learn.microsoft.com/en-us/windows/win32/winmsg/extended-window-styles), [Dungeon Helper](https://dungeonhelper.com/), [DH 5 SDK 5.3.0](http://sdk.dungeonhelper.com/5.3.0/).

Unofficial community plugin; not an official Dungeon Helper or Standing Stone Games release.
