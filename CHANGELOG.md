# Changelog

## 0.1.0 (2026-12-06)

- First build, split out of CompatShield: the nested-hit line, the fire-blast part, the blast chain cap, the enemy cap and the Overloading stake limit, with the same code and defaults.
- Settings live in `Mentalize.HangLimits.cfg`. At the first launch the nine values are copied from `local.compatshield.cfg` when it exists. A value it can't read keeps its default and is named in a warning; a limit that comes over off gets a warning too, in case it was turned off there to hand it over.
- While CompatShield is installed with its copy of a limit on, that limit is left to CompatShield and one line is logged.
- Not tested in game yet.
