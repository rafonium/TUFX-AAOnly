# TUFX-AAOnly

ModuleManager patch and lightweight save-sync plugin for Kerbal Space Program 1.12.5 that configures clean HDR-off, no-post-processing anti-aliasing profiles for TUFX:

- **`Agent-AA-Only-Flight`** — Temporal Anti-Aliasing (TAA) on the primary Flight camera (`Camera 00`, compatible with `WaterfallTaaFix`) and SMAA (High) on the secondary camera (`ScaledCamera`), assigned to **Flight**.
- **`Agent-AA-Only`** — SMAA (High) on both primary and secondary cameras, assigned to all other scenes (**Main Menu, Space Center, Editor, Map, IVA, and Tracking Station**).

## Automatic Existing-Save Sync (`TUFXAAOnlySync.dll`)

TUFX persists per-scene profile names in each save's `TUFXGameSettings` block (`persistent.sfs` / `quicksave.sfs`), which otherwise causes existing saves to ignore updates to `TUFX_CONFIGURATION[Default]`.

`TUFXAAOnlySync.dll` soft-binds to TUFX via reflection (zero hard assembly dependency, zero per-frame `Update` overhead) and automatically:

1. Migrates existing saves, quicksaves, and reverts on load so `FlightSceneProfile` switches from legacy `Agent-AA-Only` (or stock `Default-*`) to `Agent-AA-Only-Flight` (TAA), while keeping Map, Editor, Space Center, Tracking Station, and IVA on `Agent-AA-Only` (SMAA High).
2. Verifies active camera `PostProcessLayer` anti-aliasing modes across scene loads and Flight/Map/IVA camera transitions, resetting TAA history when returning to Flight to avoid stale-frame ghosting.
3. Preserves deliberate third-party custom profiles (such as `RSSVE-ACES`) if manually chosen.

## Requirements

- Kerbal Space Program 1.12.5
- ModuleManager
- TUFX

## Installation

Copy `GameData/TUFX-AAOnly/` into `<KSP>/GameData/`.

## Building from Source

From `D:\Game\ksp-mod-dev`:

```powershell
.\ksp-dev.cmd build TUFX-AAOnly -Configuration Release
```

## License

MIT License. See [LICENSE](LICENSE).
