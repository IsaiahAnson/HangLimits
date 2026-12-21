# Changelog

## 0.1.0 (2026-12-06)

**Public beta.** The date above records the first standalone build. Host-only multiplayer remains unverified.

- First standalone build, split out of CompatShield: the nested-hit queue, the Gasoline chain queue, the blast chain cap, the hard enemy cap, and the Overloading stake limit, with the same code and defaults.
- Settings live in `Mentalize.HangLimits.cfg`. Copies matching values from `local.compatshield.cfg` on first launch when present and skips any entry already enabled in CompatShield to prevent double-patching.
- Tested in single player on Risk of Rain 2 `1.5.1.1` with minimal and modded profiles. Tests covered nested damage, Gasoline, blast and enemy caps, and Overloading stakes with EliteReworks `2.2.1`.
