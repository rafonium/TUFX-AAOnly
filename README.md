# TUFX-AAOnly

ModuleManager patch for Kerbal Space Program 1.12.5 that defines clean HDR-off, no-post-processing anti-aliasing profiles for TUFX:

- **`Agent-AA-Only-Flight`** — Temporal Anti-Aliasing (TAA) on the primary Flight camera (`Camera 00`) and SMAA (High) on the secondary camera (`ScaledCamera`), assigned to **Flight**.
- **`Agent-AA-Only`** — SMAA (High) on both primary and secondary cameras, assigned to all other scenes (**Main Menu, Space Center, Editor, Map, IVA, and Tracking Station**).

## Note on Existing Saves

`TUFX_CONFIGURATION[Default]` configures the Main Menu and all new saves automatically. Existing saves store their per-scene profiles in `persistent.sfs` (`TUFXGameSettings`): non-flight scenes remain on `Agent-AA-Only` (SMAA), and Flight only needs a one-time switch to `Agent-AA-Only-Flight` in the TUFX toolbar menu (or Difficulty Settings → TUFX → Scene Profiles).

## Requirements

- Kerbal Space Program 1.12.5
- ModuleManager
- TUFX

## Installation

Copy `GameData/TUFX-AAOnly/` into `<KSP>/GameData/`.

## License

MIT License. See [LICENSE](LICENSE).
