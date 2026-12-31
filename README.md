<div align="center">

<h1>TUFX-AAOnly</h1>

<p>Clean HDR-off, post-processing-free TUFX anti-aliasing profiles and an event-driven save-profile synchronizer for Kerbal Space Program 1.12.5.</p>

<p>
  <img src="https://img.shields.io/badge/KSP-1.12.5-0f172a?style=flat-square" alt="KSP 1.12.5">
  <img src="https://img.shields.io/badge/version-1.2.0-0284c7?style=flat-square" alt="Version 1.2.0">
  <img src="https://img.shields.io/badge/.NET-4.7.2-1e293b?style=flat-square" alt=".NET 4.7.2">
  <img src="https://img.shields.io/badge/TUFX-soft%20bound-334155?style=flat-square" alt="TUFX soft bound">
  <img src="https://img.shields.io/badge/license-MIT-15803d?style=flat-square" alt="License MIT">
</p>

</div>

## Overview

TUFX-AAOnly supplies two HDR-off, zero-color-grading `TUFX_PROFILE` configs plus `TUFXAAOnlySync.dll`, a zero-`Update` reflection plugin that keeps existing saves and active cameras synchronized without breaking deliberate custom profiles.

| Profile | Primary camera AA | Secondary `ScaledCamera` AA | Assigned scenes |
|---|---|---|---|
| `Agent-AA-Only-Flight` | Temporal Anti-Aliasing `TAA`, `jitterSpread = 0.75`, `sharpness = 0.25`, `stationaryBlending = 0.95`, `motionBlending = 0.85` | SMAA High | Flight `Camera 00`, compatible with `WaterfallTaaFix` |
| `Agent-AA-Only` | SMAA High | SMAA High | Main Menu, Space Center, Editor, Map View, IVA, Tracking Station |

Both `TUFX_PROFILE` nodes intentionally omit `:NEEDS[TUFX]` on the root node so TUFX's in-game config exporter matches `urlConfig.type == "TUFX_PROFILE"` on disk. Default scene assignments apply via `@TUFX_CONFIGURATION[Default]:NEEDS[TUFX]:AFTER[TUFX]`.

## Automatic existing-save sync (`TUFXAAOnlySync.dll`)

TUFX writes per-scene profile names into each save's `TUFXGameSettings` block inside `persistent.sfs` and `quicksave.sfs`, so existing saves normally ignore updates to `TUFX_CONFIGURATION[Default]`. `TUFXAAOnlySync` binds to `TUFX.TexturesUnlimitedFXLoader`, `TUFX.TUFXGameSettings`, and Unity `PostProcessLayer` through reflection with zero hard TUFX DLL reference and zero `Update`, `FixedUpdate`, or `LateUpdate` methods.

Listening to eight `GameEvents` callbacks including `onGameStateCreated`, `onGameStateLoad`, `onGameStatePostLoad`, `onLevelWasLoaded`, `onLevelWasLoadedGUIReady`, `OnCameraChange`, `OnMapEntered`, and `OnMapExited`, the plugin performs three tasks:

1. **Save migration without overriding custom setups.** Replaces blank entries, missing profile names, swapped `Agent-AA-Only` scenes, and the seven stock `Default-*` profiles with `Agent-AA-Only-Flight` in Flight and `Agent-AA-Only` in all other scenes. Any other valid third-party profile present in `loader.Profiles`, such as `RSSVE-ACES`, stays untouched.
2. **Active camera verification.** Confirms `PostProcessLayer.antialiasingMode` on the active primary camera, `Camera.main`, and `ScaledCamera`, re-applying the expected profile or calling `ApplyProfileToCamera` directly if Flight `Camera 00` differs from `Camera.main`.
3. **TAA history reset on Flight transitions.** Calls `PostProcessLayer.ResetHistory()` on Flight loads, Map exits, and returns from IVA so stale temporal buffers never ghost onto the first Flight frame.

## Requirements

- Kerbal Space Program 1.12.5
- ModuleManager
- TUFX, soft-bound at runtime

## Installation

1. Download the release package from [GitHub Releases](https://github.com/rafonium/TUFX-AAOnly/releases) or compile `src/TUFXAAOnlySync.csproj` for `.NET Framework 4.7.2`.
2. Copy `GameData/TUFX-AAOnly/` into `<KSP>/GameData/`.

```text
GameData/
└── TUFX-AAOnly/
    ├── Plugins/
    │   └── TUFXAAOnlySync.dll
    ├── tufx-aa-only-all-scenes.cfg
    └── TUFX-AAOnly.version
```

## Building from source

From the `ksp-mod-dev` workspace root:

```powershell
.\ksp-dev.cmd build TUFX-AAOnly -Configuration Release
```

## License

Released under the [MIT License](LICENSE). Copyright 2026 rafonium.
