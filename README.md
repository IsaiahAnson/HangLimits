<p align="center">
  <img src="icon.png" alt="Hang Limits Icon" width="128" height="128" />
</p>

<h1 align="center">Hang Limits</h1>

<p align="center">
  <strong>Five configurable limits for damage chains, blasts, enemy spawns and Overloading stakes in Risk of Rain 2.</strong>
</p>

<p align="center">
  <img alt="Game" src="https://img.shields.io/badge/Game-Risk%20of%20Rain%202%201.5.1.1-0f766e?style=flat-square" />
  <img alt="Framework" src="https://img.shields.io/badge/Framework-BepInEx%205%20Preloader-1e3a5f?style=flat-square" />
  <img alt="Scope" src="https://img.shields.io/badge/Scope-Host--Only%20%C2%B7%205%20Limits-10b981?style=flat-square" />
  <a href="https://github.com/IsaiahAnson/HangLimits/blob/main/LICENSE"><img alt="License" src="https://img.shields.io/badge/License-PolyForm%20Noncommercial%201.0.0-d97706?style=flat-square" /></a>
  <br />
  <img alt=".NET" src="https://img.shields.io/badge/.NET-%235C2D91.svg?style=flat-square&logo=.net&logoColor=white" />
  <img alt="Unity" src="https://img.shields.io/badge/unity-%23000000.svg?style=flat-square&logo=unity&logoColor=white" />
  <img alt="Steam" src="https://img.shields.io/badge/steam-%23000000.svg?style=flat-square&logo=steam&logoColor=white" />
  <a href="https://github.com/IsaiahAnson/HangLimits"><img alt="GitHub" src="https://img.shields.io/badge/github-%23121011.svg?style=flat-square&logo=github&logoColor=white" /></a>
</p>

---

## 0.1.0 public beta

**Hang Limits** reduces the risk of freezes and stack overflows in busy fights. It queues deeply nested damage and Gasoline reactions, caps runaway blasts and limits hostile spawns. It also limits Overloading stakes with EliteReworks installed.

> **Tested in single player on Risk of Rain 2 1.5.1.1.** The limits are designed to run on the host. Multiplayer remains unverified.
>
> **Gameplay changes.** The default enemy cap can reduce the number of enemies in a fight. The blast and stake limits can prevent extra attacks. Review the defaults below if your build depends on long chains.

## What to expect

- At the default `HardEnemyCap = 80`, new ordinary hostile spawns stop at 80 living enemies. Existing enemies stay alive. Bosses, scripted boss parts and projectiles are exempt. Set `HardEnemyCap = 0` to disable the cap.
- With EliteReworks installed, each owner can have up to 12 live stakes and must wait 0.1 seconds between spawns. Tests triggered both limits with EliteReworks 2.2.1. Set either value to zero to disable that limit.
- Single-player tests exercised all five limits. When four shields broke in a chain, the deepest damage call went from five levels to three. Each of the four targets finished at the same health it had in the control run.
- Hang Limits makes no network requests and collects no player data. It writes its own configuration and leaves game and mod files alone.

---

## What It Changes

| Situation | What the limit does | Setting |
| --- | --- | --- |
| Hits nested inside hits overflow the stack and close the game | Queues hits nested more than 3 deep and runs them one at a time after the outer hit, capped at 256 waiting hits (1,024 per backlog) and 4 ms per physics tick | `DamageChainGuard`, `DamageChainQueueLimit`, `DamageChainDrainMs` |
| Chained Gasoline fire blasts nest on kill until the stack overflows | Queues nested `ProcIgniteOnKill` calls and runs them one blast at a time (up to 2,048 queued) | `DamageChainGuard` |
| Exploding on-hit effects trigger each other recursively until the game freezes | Stops nested blasts past depth 4, past 32 nested blasts in one chain, or past a 2,000 ms hard ceiling (outer blasts always run) | `BlastChainCap`, `BlastChainMaxDepth`, `BlastChainBudgetMs` |
| Summons that bypass the team limit pile up until a stage stalls | Stops new hostile character spawns once `HardEnemyCap` hostile characters with live masters are alive (bosses, scripted parts, and projectiles are exempt; nothing already alive is removed) | `HardEnemyCap` |
| Overloading stakes (when `EliteReworks` is installed) stack up rapidly under very high hit rates | Caps live stakes at 12 per owner with a 0.1 s cooldown between spawns. Does nothing when that projectile isn't present | `OverloadingStakeCap`, `OverloadingStakeCooldown` |

---

## Install

We recommend testing in a copy of your mod manager profile. Try the same setup with this patcher enabled and disabled.

- Install with r2modman, Thunderstore Mod Manager or Gale. This BepInEx 5 preloader patcher belongs under `BepInEx\patchers\`. Look for `HangLimits.dll` there after installation.
- **Multiplayer remains unverified.** For a private test, install Hang Limits on the host only. Record which other mods each player has installed.
- **To roll back**, close the game, disable or remove Hang Limits in your mod manager, then restart. The settings file `BepInEx\config\Mentalize.HangLimits.cfg` stays in your profile.

### Compatibility with Similar Mods

All limits check for their expected game code before patching and log `not applied` if the game changes.

- **BaseGameFixes (`CharacterDeathRecursionFix`):** Different hook targets — `HangLimits` patches `HealthComponent.TakeDamage`, `GlobalEventManager.OnHitEnemy`, and `GlobalEventManager.ProcIgniteOnKill`; `BaseGameFixes` patches `GlobalEventManager.TriggerCharacterDeathProc`. The single-player test with BaseGameFixes 1.0.19 showed no conflict. `BaseGameFixes`'s death-proc queue is unbounded and drains synchronously, while `HangLimits` enforces its queue cap and 4 ms/tick budget on nested hits.
- **ProcChainNerf:** Different goal — `ProcChainNerf` lowers proc-chain damage scaling, whereas `HangLimits` queues deep call stacks and caps runaway blasts without changing normal damage formulas.

---

## Settings

All 9 settings live in `BepInEx\config\Mentalize.HangLimits.cfg`.

<details>
<summary><strong>Full settings table</strong></summary>

| Setting | Default | What it does |
| --- | --- | --- |
| `DamageChainGuard` | `true` | Queues hits nested more than 3 deep and chained Gasoline blasts so they run one at a time. |
| `DamageChainQueueLimit` | `256` | Most waiting hits allowed in line at once (also capped at 1,024 accepted per backlog). |
| `DamageChainDrainMs` | `4` | Milliseconds of waiting hits allowed per physics tick (`0` = drain all at once). |
| `BlastChainCap` | `true` | Stops blasts nested too deeply inside other blasts. |
| `BlastChainMaxDepth` | `4` | Maximum nested blast depth (minimum `1`). |
| `BlastChainBudgetMs` | `100` | Kept for config compatibility; currently superseded because the 32-blast per-chain count cap triggers before this timer is evaluated (the 2,000 ms hard ceiling still applies). |
| `HardEnemyCap` | `80` | Maximum live hostile characters with a body and live master, including summons that bypass the team limit. `0` = off. |
| `OverloadingStakeCap` | `12` | Most live Overloading stakes per owner when `EliteReworks` is installed (also recognizes vanilla `LightningStake`). `0` = no cap. |
| `OverloadingStakeCooldown` | `0.1` | Shortest gap in seconds between one owner's Overloading stakes. `0` = no gap. |

</details>

---

## Troubleshooting

Use the [bug report form](https://github.com/IsaiahAnson/HangLimits/issues/new?template=bug.yml). Include the game and patcher versions, your role, changed settings and steps to reproduce. If possible, compare with the patcher disabled in a duplicate profile. Share only relevant lines from `BepInEx\LogOutput.log` after removing names, account IDs and local paths.

In the log, look for `[HangLimits]`.

<details>
<summary><strong>Log check reference</strong></summary>

| Log message | Meaning |
| --- | --- |
| `Settings: ...` | Prints every active limit and its configured values at launch. |
| `Damage chain: ...` / `Gasoline: ...` | Confirmed active at startup. |
| `Blast chain cap: ...` / `Enemy cap: ...` | Confirmed active at the first run start. |
| `EliteReworks Overloading stakes: ...` | Confirmed active at the first run start when `EliteReworks` is installed. |
| `Enemy cap: N enemies alive ...` | The host checks once a second. It logs the first count at or above the cap each stage and logs again when the count reaches twice the last reported value. |
| `not applied` | Your game version didn't match what that limit expects, so it left that path alone. |

</details>

*(Legacy note: if the older private all-in-one patcher `CompatShield` is also installed with a matching setting enabled, Hang Limits skips that entry to avoid double-patching and copies values from `local.compatshield.cfg` on first launch only.)*

---

## Documentation

- **[Changelog](https://github.com/IsaiahAnson/HangLimits/blob/main/CHANGELOG.md):** Release history and build notes.
- [Testing history and offline checks](https://github.com/IsaiahAnson/HangLimits/blob/main/TESTING.md). See the beta notes above for current coverage.
- **[Contributing](https://github.com/IsaiahAnson/HangLimits/blob/main/CONTRIBUTING.md):** Rules for bug reports and pull requests.

---

## License

Licensed under the **[PolyForm Noncommercial License 1.0.0](https://github.com/IsaiahAnson/HangLimits/blob/main/LICENSE)** ([`LICENSE`](https://github.com/IsaiahAnson/HangLimits/blob/main/LICENSE)).

- **Permitted:** Use, change, and share Hang Limits for free for any noncommercial purpose.
- **Not Permitted:** Selling it or using it in paid work without prior written permission.

`Copyright (c) 2026 Isaiah Anson (Mentalize)`

---

## Credits

- **AI Assistance:** The patcher was written with Claude by Anthropic under the author's direction. OpenAI Codex assisted with verification and documentation.

<img alt="Claude" src="https://img.shields.io/badge/claude-%23D97757.svg?style=flat-square&logo=claude&logoColor=white" />

Not affiliated with, endorsed by, or sponsored by Gearbox, Take-Two, or Hopoo Games. Risk of Rain 2 belongs to its owners.
