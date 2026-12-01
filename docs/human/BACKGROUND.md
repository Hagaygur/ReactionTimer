# Background and requirements

The timer tracks DDO Alchemist Reaction Spikes (**Pyrite**, **Orchidium**, **Verdanite**) and tells the player when a spike is expiring, predicts the next spike from DDO engine stance + primer properties, and optionally dispatches the opposing Spell Primer (**Crimsonite**, **Gildleaf**, **Ceruleite**) to re-spike.

## Why dual DH 4 + DH 5 Beta builds exist

| Observed boundary | Resulting design decision |
| --- | --- |
| DH 4 uses `.NET 8 Windows` + WinForms (`IDdoPlugin`/`IPluginUI`) and `plugins/ReactionTimer/` ZIPs | Keep `src/` (`net8.0-windows`) targeting pinned `VoK.Sdk 4.2.1.0`, packaged as `*-dh4-plugin.zip` |
| DH 5 Beta injects `.NET 10 x64` in-process into DX10/11 DDO (`VoK.Sdk.IPlugin` + `ImGuiNET`), drops WinForms, and enforces `PluginTrustGate` | Maintain `src-dh5/` (`net10.0`, `x64`) sharing portable core logic (`src/*.cs`) packaged & signed at archive root as `*-dh5-plugin.zip` |
| Orphan `v1.0.1` tag lacked release assets and broke CI baseline download | Scan released tags descending for `contracts.json` while bumping above `--tag-floor` (`v1.1.0`) |
| Bare countdown digits force foveal saccades; proportional digits twitch horizontally/vertically as tenths change; towns/shrines triggered false `RE-SPIKE` flashes | Add analog 6px depletion bar (`ShowDepletionBar`), cached `TabularMetrics` + atomic presentation (`v1.1.1`), `SuppressAlertsInTown`, base-stance next-primer hints, and 3 CVD-safe M3 themes (`UiTheme`) |
| String-only stance detection missed engine state; single-slot Quick Re-Spike couldn't pick the opposing primer; non-Alchemist alts showed idle HUD; 10 Hz steps looked choppy at 60–240 FPS | In `v1.2.0`, hydrate all 8 DDO Alchemist engine properties (`0x1000BBE1..0x1000BEE5`), add stance-aware 3-primer Quick Re-Spike + hotbar/spellbook scanner + rising-edge hotkey, add `AutoHideWhenNotAlchemist`, interpolate depletion smoothly via `ActiveEndMonotonic`, and move `SettingsStore` to lock-free render + 250ms debounced per-character profiles with `.corrupt` quarantine |

## Support policy & evidence scope

**Support & testing policy:** Dual Dungeon Helper 4 + Dungeon Helper 5 Beta testing covered releases through `v1.1.1`. Starting in `v1.2.0`, new runtime testing focuses on Dungeon Helper 5 Beta (`ReactionTimer-1.1.1-dh4-plugin.zip` and `ReactionTimer-1.2.0-dh4-plugin.zip` remain available on Releases, with `v1.2.0-dh4-plugin.zip` inheriting portable core & `SettingsStore` hardening).

Automated verification covers compilation with `TreatWarningsAsErrors=true`, `152` portable C# behavioral/contract checks, `32` Python policy/SDK/signing/README sync tests, DH 4 `WindowsSmoke` (including 11-tick zero-twitch check), DH 5 `Dh5Smoke --require-signed` (`82` checks: `60` DLL/engine/UI/security checks + `22` signed archive/trust checks covering 4-rule security constraint verification, 2-wave property hydration, 2-hop primer scanning, 3-primer Quick Re-Spike, hotkeys, per-character profiles & logout isolation, and `0.000 px` `CompactPill`/`RadialDonut` zero-jitter checks), local `TrustProbe` against real `DungeonHelper.dll` (`5.0.858`) `퉧.퉍.퉧` / `AuthenticodeVerifier` / `PluginTrustGate`, and Ubuntu cross-compilation/smoke checks in GitHub Actions CI. Live DDO gameplay on Windows, Lossless Scaling WGC/DXGI matrices, and live Linux Wine/Proton gameplay remain separate user integration checks.

See [Operations](OPERATIONS.md) for verification commands and [References](REFERENCES.md) for academic and SDK sources. Agent counterpart: [Context](../agents/CONTEXT.md).
