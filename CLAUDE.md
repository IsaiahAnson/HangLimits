# Hang Limits

Hang Limits is a BepInEx 5 preloader patcher for Risk of Rain 2 by Mentalize, split out of CompatShield with
the same code. It limits pile-ups in very busy fights: hits nested inside hits, fire blasts inside fire blasts,
blast chains, summons past the team limit and Overloading stakes. Host only. Version 0.1.0 is a public beta.
`GUIDE.md` says what each limit changes and which log lines show it working.

## Parts

- `src/Patcher.cs`: the patcher contract and the assembly-load dispatch. `src/Settings.cs`: every setting.
- `src/` other files: one file per limit, plus `CallerNames.cs`.
- `shared/`: helpers compiled in as source. The same files are in the other CompatShield split pieces.
- `tests/hltest/`: offline checks (stand-ins for game types, Cecil reads of the real DLLs).
- `tools/install_on_close.ps1`: installs into a mod manager profile after the game closes.

## Commands

- Build: `dotnet build HangLimits.csproj -c Release` (references come from a mod manager profile).
- Tests: `powershell -NoProfile -ExecutionPolicy Bypass -File tools\run_tests.ps1` (exit 0 only with no FAIL).
  SKIP lines are checks whose real DLL wasn't found; compare their count with the last run.

## Rules for every change

1. **Nothing on disk changes** except `BepInEx\config\Mentalize.HangLimits.cfg`. Another mod's files are never
   edited; every change is made in memory.
2. **No double patching.** While CompatShield's copy of a limit is on, Hang Limits skips that limit and logs
   one line (`CompatShieldCheck`). A CompatShield setting that can't be read counts as on.
3. **Settings carry over.** Keys must keep CompatShield's names, so the first launch can copy them from
   `local.compatshield.cfg`. That file is only read, never written. A locked file means defaults for that
   launch and nothing written. Each `Settings.All` entry has a field of the same name (the settings check).
4. **The load path stays safe.** Code that runs while an assembly loads uses only Harmony, reflection and
   event subscriptions. It must not create or call Unity objects; the `loadpath` mode checks the built DLL.
5. **Limits stay narrow.** Nothing already alive is removed. Damage numbers, items and drop rates stay as they
   are. Direct hits and the first 3 links always land; a blast not inside another blast always fires; bosses
   still spawn and projectiles don't count toward the enemy cap.
6. **A wrong game version is left alone.** If the target code doesn't match, the limit logs "not applied" and
   changes nothing. Each limit keeps its one startup line, and repeat warnings go through `WarnOnce`.
7. **Every limit can be turned off** with its documented setting, and the GUIDE.md settings table matches
   `Settings.All`.
8. **No network requests and no data collected.** Keep `Deterministic`, `PathMap` and the AI disclosure metadata.

## Working rules

- Never commit to `main`. One topic per branch and pull request.
- A change in behaviour comes with an hltest check that fails without it.
- Nothing is installed or swapped while the game runs; `install_on_close.ps1` waits for it to close.
- A release bumps the csproj `Version` and `manifest.json` together, with a `CHANGELOG.md` entry.

## Reviewing a pull request

- Check the change against the rules above first, then look for bugs.
- Name the rule a finding breaks, with the file and line.
- Flag a behaviour change with no hltest check, and a check that was loosened or turned into a SKIP.
- Skip style and naming, and problems that were there before the pull request.
