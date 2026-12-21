<p align="center">
  <img src="icon.png" alt="Hang Limits Icon" width="128" height="128" />
</p>

<h1 align="center">Hang Limits</h1>

<p align="center">
  <strong>Host-only BepInEx 5 preloader limits for very busy Risk of Rain 2 fights: nested hit queues, blast caps, enemy caps, and Overloading stake limits.</strong>
</p>

<p align="center">
  <img alt="Game" src="https://img.shields.io/badge/Game-Risk%20of%20Rain%202%201.5.x-0f766e?style=flat-square" />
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

**Hang Limits** puts configurable safety caps on runaway chains and pile-ups in very busy Risk of Rain 2 fights, keeping the game from closing with a stack overflow or freezing. **Host only** â€” joining players don't need it.

## Overview

- **5 Configurable Limits:** Queues nested hits and Gasoline blasts, caps recursive blast chains, limits runaway hostile summons, and caps Overloading stakes when `EliteReworks` is installed.
- **In-Memory Only:** Never edits game files or other mods' files on disk; removing it undoes everything.
- **Host Only:** Damage, blast chains, spawns, and stakes run on the host; clients don't need to install it.
- **Zero Side Effects:** Makes no network requests, collects no data, and never removes enemies that are already alive.

> **Gameplay note:** By default, `HardEnemyCap = 80` stops new ordinary hostile spawns once 80 hostile characters with live masters are alive at once (bosses, scripted boss parts, and projectiles are exempt). Set `HardEnemyCap = 0` to turn it off.
>
> **Test status:** Single-player testing on Risk of Rain 2 `1.5.1.1` covered all five limits. A shield chain reached five nested damage calls with Hang Limits off and three with it on. Each target's final health matched its result in the other test. Tests also triggered the stake cooldown and live cap with EliteReworks `2.2.1`. Host-only multiplayer remains unverified.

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

- **Mod Manager (Recommended):** Install with r2modman, Thunderstore Mod Manager, or Gale. This is a **BepInEx 5 preloader patcher**, so `HangLimits.dll` lands under `BepInEx\patchers\`, not `BepInEx\plugins\`.
- **Multiplayer:** Only the **host** needs it. Joining players don't.
- **Uninstall:** Remove it in your mod manager (or delete the DLL). Nothing is left behind except `BepInEx\config\Mentalize.HangLimits.cfg`.

### Compatibility with Similar Mods

All limits check for their expected game code before patching and log `not applied` if the game changes.

- **BaseGameFixes (`CharacterDeathRecursionFix`):** Different hook targets â€” `HangLimits` patches `HealthComponent.TakeDamage`, `GlobalEventManager.OnHitEnemy`, and `GlobalEventManager.ProcIgniteOnKill`; `BaseGameFixes` patches `GlobalEventManager.TriggerCharacterDeathProc`. No hook conflict. `BaseGameFixes`'s death-proc queue is unbounded and drains synchronously, while `HangLimits` enforces its queue cap and 4 ms/tick budget on nested hits.
- **ProcChainNerf:** Different goal â€” `ProcChainNerf` lowers proc-chain damage scaling, whereas `HangLimits` queues deep call stacks and caps runaway blasts without changing normal damage formulas.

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

Report problems on [Hang Limits' GitHub issues page](https://github.com/IsaiahAnson/HangLimits/issues). Include your game version, whether you were hosting, and attach `BepInEx\LogOutput.log`.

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
- **[Testing](https://github.com/IsaiahAnson/HangLimits/blob/main/TESTING.md):** Offline checks, in-game runs, and pending test items.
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
