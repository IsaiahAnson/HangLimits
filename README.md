# Hang Limits

**Status:** private test build (0.1.0). Not published anywhere.

Limits for very busy Risk of Rain 2 fights: hits nested inside hits, blasts set off inside blasts, summons past the game's team limit, and Overloading stakes. Each one stops a pile-up that closed or froze the game in our runs.

It was made for one large pack (about 190 mods) and our runs on game 1.5.1. It may not apply to another pack.

Hang Limits is one piece of the author's earlier patcher CompatShield, split out on its own. The code is the same code CompatShield ran in our runs up to 2026-12-05.

## What it changes

Everything happens in memory while the game runs; no file on disk changes apart from its own settings file, `BepInEx\config\Mentalize.HangLimits.cfg`.

**Hits nested inside hits**
What we saw: in October 2026 the game closed with a stack overflow, during hits whose on-hit and on-death effects dealt damage from inside the hit they reacted to, many levels deep.
What this changes: a hit nested more than 3 deep waits in line and runs right after the outer hit, instead of deeper on the stack. A very long line is spread over the next physics ticks (4 ms of waiting hits per tick by default), and past 256 waiting hits the deepest ones are dropped. Direct hits and the first 3 links always land.
Who needs it: the host, where damage runs. Tested: offline checks; ran in CompatShield through 2026-12-05. This piece is not tested in game yet.
Turn it off: `DamageChainGuard = false`.

**Fire blasts set off inside fire blasts**
What we saw: a burning kill sets off a fire blast, whose kills set off more blasts inside it, until the stack overflows.
What this changes: those blasts run one at a time instead of inside each other. It goes with `DamageChainGuard` and turns off with it.
Who needs it: the host. Tested: offline checks; ran in CompatShield through 2026-12-05. This piece is not tested in game yet.

**Exploding on-hit effects setting each other off**
What we saw: in November 2026 the game stopped responding when two exploding on-hit effects kept setting each other off in one fight.
What this changes: a blast set off inside 4 other blasts deals no damage and sets off nothing. Elapsed time only counts after 32 nested blasts, with a 2 second hard ceiling. A blast that isn't inside another one always fires.
Who needs it: the host. Tested: offline checks; ran in CompatShield through 2026-12-05. This piece is not tested in game yet.
Turn it off: `BlastChainCap = false`.

**Summons past the team limit**
What we saw: in November 2026 one stage reached 319 enemies, well past the game's own limit, because some summons (death effects, clones, other mods' minions) skip that limit.
What this changes: no new hostile character spawns while `HardEnemyCap` of them are alive (80 by default). Projectiles don't count, bosses and scripted boss parts still spawn, and nothing already alive is removed. While the cap is reached it logs one line a second with the most common enemies.
Who needs it: the host. Tested: offline checks; ran in CompatShield through 2026-12-05. This piece is not tested in game yet.
Turn it off: `HardEnemyCap = 0`.

**Overloading stakes**
What we saw: on 2026-11-22 the game froze for up to 16 seconds in busy fights. One elite type spawned a stake on every hit, and attack speed and proc items made hits very frequent.
What this changes: one owner can have at most 12 live Overloading stakes at once, at least 0.1 s apart. It only does something when the mod that adds Overloading stakes is installed.
Who needs it: the host. Tested: offline checks; ran in CompatShield through 2026-12-05. This piece is not tested in game yet.
Turn it off: `OverloadingStakeCap = 0` and `OverloadingStakeCooldown = 0`.

## Settings

| Setting | Default | What it does |
|---|---|---|
| `DamageChainGuard` | true | Hits nested more than 3 deep, and fire blasts inside fire blasts, wait in line. |
| `DamageChainQueueLimit` | 256 | How many hits may wait in line at once. |
| `DamageChainDrainMs` | 4 | Milliseconds of waiting hits that may run per physics tick. 0 = no limit. |
| `BlastChainCap` | true | Stops blasts set off inside too many other blasts. |
| `BlastChainMaxDepth` | 4 | How many blasts may run inside each other. Minimum 1. |
| `BlastChainBudgetMs` | 100 | Elapsed milliseconds before the nested-blast count can stop a chain. |
| `HardEnemyCap` | 80 | Most hostile characters alive at once, summons included. 0 = off. |
| `OverloadingStakeCap` | 12 | Most live Overloading stakes per owner. 0 = no cap. |
| `OverloadingStakeCooldown` | 0.1 | Shortest time between one owner's stakes, in seconds. 0 = no gap. |

**First launch.** When `Mentalize.HangLimits.cfg` doesn't exist yet and CompatShield's `local.compatshield.cfg` does, Hang Limits copies these nine settings from it, so your values carry over. It logs one line saying how many it copied, and a warning naming any value it couldn't read (that one keeps its default). If `local.compatshield.cfg` is there but can't be read (another program has it open), the defaults are used for that launch, nothing is written, and the copy is tried again next launch.

## With CompatShield installed

While CompatShield is installed with its copy of a limit on, Hang Limits leaves that limit to CompatShield and logs one line for it, so nothing runs twice. To hand a limit over, turn it off in `local.compatshield.cfg` (the log line names the setting).

Do that only after Hang Limits' first launch. Its first launch copies the values from `local.compatshield.cfg`, so a limit turned off there beforehand comes over off and runs nowhere. If that happens, the log says so in a `First launch: ... came over off` line; turn the limit back on in `Mentalize.HangLimits.cfg`.

## What it doesn't do

- It doesn't change any file on disk, apart from its own settings file.
- It doesn't remove anything already alive, and it doesn't change damage numbers, items or drop rates.
- It makes no network requests and collects no data.

## Install

- Put `HangLimits.dll` in `BepInEx\patchers\` (a mod manager does this from a release zip). It's a preloader patcher, not a plugin, so each limit goes in before any plugin loads.
- Only the host needs it. Players who join don't.
- To remove it, delete the DLL. Nothing is left behind except its settings file.

## Problems

Say your game version and attach `BepInEx\LogOutput.log`. In the log, look for `[HangLimits]`. When it works, you'll see:

- `Settings: ...`, and on the first launch `First launch: ...`
- `Damage chain: hits nested more than 3 deep ...`
- `Gasoline: chain reactions now run one blast at a time instead of nesting`
- `Blast chain cap: stops blasts deeper than 4 ...`, at the first run start
- `Enemy cap: at most 80 enemies alive at once ...`, at the first run start
- `EliteReworks Overloading stakes: per-owner live cap 12 ...`, at the first run start, when that mod is installed
- `<limit>: CompatShield's copy is on, skipped ...`, once for each limit left to CompatShield

A line with "not applied" means the game isn't the version this piece expects, and it left that limit alone.

It's free and comes as is, without warranty.

## License

PolyForm Noncommercial License 1.0.0, the same as CompatShield.

## Credits

- This piece's code was written with AI assistance (Claude, by Anthropic).

Not affiliated with, endorsed by or sponsored by Gearbox, Take-Two or Hopoo Games. Risk of Rain 2 belongs to its owners.
