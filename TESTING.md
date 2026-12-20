# Testing

## Offline checks

Run after building `HangLimits.csproj` in Release:

```powershell
dotnet build HangLimits.csproj -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File tools\run_tests.ps1
```

Checks exit `0` only with zero failures. `SKIP` lines mean a referenced real DLL wasn't found locally.

## In-game runs

| Date | Build | Profile / Mode | Result |
|---|---|---|---|
| `2026-12-06` | `0.1.0` | Game `1.5.1`, single player, large modded profile (round 2) | **Pass.** All startup lines present, no `not applied`. Triggered in play: `OverloadingStakeLimit` cooldown held back a stake on Verdant Falls; `DamageChainGuard` spread 6 hit backlogs over later ticks and queued a nested hit; `HardEnemyCap` and `GasolineChainFix` loaded cleanly. |

## Pending checks before public upload

- Minimal profile (BepInExPack + HangLimits only) smoke test
- Compatibility run alongside `Phreel-BaseGameFixes` (verifying `DamageChainGuard` / `GasolineChainFix` + `CharacterDeathRecursionFix`)
- Re-check `OverloadingStakeLimit` on `EliteReworks 2.2.1` (RunPilot)
- Multiplayer host-only run
