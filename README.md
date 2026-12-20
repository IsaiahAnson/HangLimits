# Hang Limits

BepInEx 5 preloader patcher for Risk of Rain 2 that puts safety caps on runaway chains and pile-ups in very busy fights, keeping the game from closing with a stack overflow or freezing. **Host only** — clients don't need it.

Everything runs in memory and leaves game and mod files untouched apart from its settings file, `BepInEx\config\Mentalize.HangLimits.cfg`. Every limit can be configured or turned off individually.

> **Gameplay note:** By default, `HardEnemyCap = 80` stops new ordinary hostile spawns once 80 hostile characters with live masters are alive at once (bosses, scripted boss parts, and projectiles are exempt). Set `HardEnemyCap = 0` to turn it off.
>
> **Test status:** Tested in single player on Risk of Rain 2 `1.5.1` (`2026-12-06`, round 2 in a large modded profile: all startup checks passed with no `not applied` lines; the hit-chain backlog drain and Overloading stake cooldown both triggered cleanly in play). Minimal-profile, `EliteReworks 2.2.1`, and multiplayer checks are still pending.

## What it changes

| Situation | What the limit does | Setting |
|---|---|---|
| Hits nested inside hits overflow the stack and close the game | Queues hits nested more than 3 deep and runs them one at a time after the outer hit, capped at 256 waiting hits (1,024 per backlog) and 4 ms per physics tick | `DamageChainGuard`, `DamageChainQueueLimit`, `DamageChainDrainMs` |
| Chained Gasoline fire blasts nest on kill until the stack overflows | Queues nested `ProcIgniteOnKill` calls and runs them one blast at a time (up to 2,048 queued) | `DamageChainGuard` |
| Exploding on-hit effects trigger each other recursively until the game freezes | Stops nested blasts past depth 4, past 32 nested blasts in one chain, or past a 2,000 ms hard ceiling (outer blasts always run) | `BlastChainCap`, `BlastChainMaxDepth`, `BlastChainBudgetMs` |
| Summons that bypass the team limit pile up until a stage stalls | Stops new hostile character spawns once `HardEnemyCap` hostile characters with live masters are alive (bosses, scripted parts, and projectiles are exempt; nothing already alive is removed) | `HardEnemyCap` |
| Overloading stakes (when `EliteReworks` is installed) stack up rapidly under very high hit rates | Caps live stakes at 12 per owner with a 0.1 s cooldown between spawns. Does nothing when that projectile isn't present | `OverloadingStakeCap`, `OverloadingStakeCooldown` |

## Compatibility with similar mods

- **BaseGameFixes (`CharacterDeathRecursionFix`):** Different hook targets — `HangLimits` patches `HealthComponent.TakeDamage`, `GlobalEventManager.OnHitEnemy`, and `GlobalEventManager.ProcIgniteOnKill`; `BaseGameFixes` patches `GlobalEventManager.TriggerCharacterDeathProc`. No hook conflict. `BaseGameFixes`'s death-proc queue is unbounded and drains synchronously, while `HangLimits` enforces its queue cap and 4 ms/tick budget on nested hits.
- **ProcChainNerf:** Different goal — `ProcChainNerf` lowers proc-chain damage scaling, whereas `HangLimits` queues deep call stacks and caps runaway blasts without changing normal damage formulas.

## Settings

Lives in `BepInEx\config\Mentalize.HangLimits.cfg`:

| Setting | Default | What it does |
|---|---|---|
| `DamageChainGuard` | `true` | Queues hits nested more than 3 deep and chained Gasoline blasts so they run one at a time. |
| `DamageChainQueueLimit` | `256` | Most waiting hits allowed in line at once (also capped at 1,024 accepted per backlog). |
| `DamageChainDrainMs` | `4` | Milliseconds of waiting hits allowed per physics tick (`0` = drain all at once). |
| `BlastChainCap` | `true` | Stops blasts nested too deeply inside other blasts. |
| `BlastChainMaxDepth` | `4` | Maximum nested blast depth (minimum `1`). |
| `BlastChainBudgetMs` | `100` | Kept for config compatibility; currently superseded because the 32-blast per-chain count cap triggers before this timer is evaluated (the 2,000 ms hard ceiling still applies). |
| `HardEnemyCap` | `80` | Maximum live hostile characters with a body and live master, including summons that bypass the team limit. `0` = off. |
| `OverloadingStakeCap` | `12` | Most live Overloading stakes per owner when `EliteReworks` is installed (also recognizes vanilla `LightningStake`). `0` = no cap. |
| `OverloadingStakeCooldown` | `0.1` | Shortest gap in seconds between one owner's Overloading stakes. `0` = no gap. |

## Install

- **Mod manager (recommended):** Install with r2modman, Thunderstore Mod Manager, or Gale. This is a **BepInEx 5 preloader patcher**, so the DLL installs under `BepInEx\patchers\`, not `BepInEx\plugins\`.
- **Multiplayer:** Only the **host** needs it. Joining players don't.
- **Uninstall:** Remove it in your mod manager (or delete the DLL). Nothing is left behind except the config file.

## Troubleshooting

In `BepInEx\LogOutput.log`, look for `[HangLimits]`.

- Startup prints `Settings: ...`, `Damage chain: ...`, and `Gasoline: ...`.
- At the first run start, it prints `Blast chain cap: ...`, `Enemy cap: ...`, and `EliteReworks Overloading stakes: ...` (when that mod is installed).
- While the enemy cap is active, it logs a summary once a second naming the most common enemies.
- A line with `not applied` means the game version didn't match what that limit expects, and it left that path alone.

Report issues on [GitHub Issues](https://github.com/IsaiahAnson/HangLimits/issues) with your game version and `BepInEx\LogOutput.log`.

## What it doesn't do

- Doesn't edit game or mod files on disk (apart from its own config file).
- Doesn't remove enemies that are already alive.
- Doesn't change damage numbers, items, or drop rates on normal hits (only hits, blasts, or excess stakes stopped by the safety caps are held back or dropped).
- Doesn't make network requests or collect data.

*(Legacy note: if the older private all-in-one patcher `CompatShield` is also present with a matching setting enabled, Hang Limits skips that entry to avoid double-patching and copies values from `local.compatshield.cfg` on first launch only.)*

## License

[PolyForm Noncommercial License 1.0.0](LICENSE).

## Credits

- Written with AI assistance (Claude, by Anthropic) under the author's direction.

Not affiliated with, endorsed by, or sponsored by Gearbox, Take-Two, or Hopoo Games. Risk of Rain 2 belongs to its owners.
