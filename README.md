# Make FPS Great Again（让帧数再次伟大）

**Formerly Planet Freeze（整星冻结）** — renamed in 1.3.1 because it now does much more than freezing planets
(belts, Dyson spheres, statistics, drawing). Same mod, same plugin GUID, same `PlanetFreeze.dll` and config file:
your settings carry over. On Thunderstore it is a new package; remove the old `PlanetFreeze` package when you install
this one.

A performance mod for very large Dyson Sphere Program saves. A remote planet whose logistics stations take in and
give out steady amounts is **measured, then not simulated at all**: its stations get the measured average flow every
tick instead. When the planet stops being steady (a tower runs dry or full, a technology changes its speed, you
build there, you land on it…) it wakes up, is simulated normally again and measured anew.

> Based on **[SampleAndHoldSim](https://github.com/starfi5h/DSP_Mod/tree/master/SampleAndHoldSim) by starfi5h**
> (MIT, Copyright (c) 2021 starfi5h — see `LICENSE`; its README is kept as `README-upstream.md`). Planet Freeze
> started as a fork of SampleAndHoldSim 0.7.7 and keeps its frame skipping (`UpdatePeriod`), but has its own name,
> plugin GUID (`com.github.jiesiluo.planetfreeze`), assembly (`PlanetFreeze.dll`) and config file (all still named after Planet Freeze, this mod's old name). Do not install it
> together with SampleAndHoldSim — both change the same game code; BepInEx refuses to load Planet Freeze next to it.

**Status: experimental.** Developed and validated on one late-game save (seed 18684627: 63 factory planets, ~2.7
million entities, ~800 000 sorters, ~6000 interstellar stations). It has not been tried on other people's saves yet.

## What it gives

On that save, at the game's speed cap of 60 steps a second:

| | logic steps a second |
|---|---|
| without the mod | 35 |
| with the mod (about 70 % of all entities on frozen planets) | 57 – 59 |

A second, larger save (112 factory planets, 8.7 million buildings, 10 000 stations, 100 000 interstellar vessels),
2026-12-04, version 1.2.0 with its default settings:

| | logic steps a second |
|---|---|
| without the mod | 14 |
| with Planet Freeze 1.0.2 (mecha on an empty planet) | 36 |
| with Planet Freeze 1.2.0, mecha on an empty planet | 51 – 58 |
| with Planet Freeze 1.2.0, mecha on a full planet (plus Render Trim, which cuts the drawing load) | 46 – 52 |

White matrices, critical photons, antimatter, deuterium and hydrogen stayed within 1 % of the unfrozen game
(25-minute runs from the same start).

Production stays within about 1–2 % of the unfrozen game galaxy-wide (white matrices, antimatter, critical photons,
deuterium, hydrogen, ores; compared over 15–25 game minutes against a control run, and in "shadow" runs where the
frozen model runs beside the real simulation on virtual stocks). Known differences: frozen consumers make their
suppliers fly a few percent more vessel trips, and planets that burn coal as station fuel burn a little more.

## How a planet freezes

1. **Measuring.** Each remote planet is watched over windows of `FreezeWindowTicks` (1 game minute). Per item the
   change of all its interstellar stations, the vessel traffic, production and consumption are recorded.
2. **Stable?** When `FreezeStableWindows` (3) windows in a row agree within the tolerances, the planet freezes.
   Planets with almost no flow freeze on a mass-balance test instead. Planets whose windows keep disagreeing even at
   the longest window (lumpy ship deliveries, proliferator swings) freeze on their average if they agree within
   `FreezeNoisyRelTol`, balance and do not rise; the rest stay simulated. Planets in combat (Dark Fog on the ground,
   turrets firing, an assault coming) are never frozen: the game's ground combat only runs on simulated planets.
   A planet whose output is still climbing (research, or one of its three largest products, rising through every
   window by more than `FreezeTrendTol`, 3 %) keeps measuring even when the windows agree: a cold start or a jam just
   cleared is not frozen half way up. Only rising output counts — it cannot rise for ever, so the planet freezes once
   it levels off.
3. **Frozen.** The planet is left out of the game's factory update. Every tick each station slot gets the measured
   average flow (per-item pools: a slot that runs dry or full hands its share to the planet's other slots), statistics
   are registered as measured, research is credited, ray receivers (optional) keep requesting their measured power.
   Storage boxes and fluid tanks are treated like towers: every second each one gets the items it gained or lost at its
   measured rate (stack sizes, automation limit, filters and proliferator points as in the game). Belts and machines
   stand still.
4. **Waking.** A slot running out of room or stock beyond a slack, a change of route / slot / building on the planet,
   a technology that changes the planet's speed, the player arriving, Dark Fog landing or attacking, a box or tank that became full or empty, items taken out of a full
   box from far away (remote storage mods, automatic refills; at most one such wake every `FreezeBoxWakeMinTicks`), or simply
   `FreezeMaxTicks` (30 game minutes) wakes the planet; it is simulated for real and measured again (a quick re-freeze
   after one matching window of the length it was frozen on, when the rates did not change and the output has not risen
   since). Each periodic re-measure that confirms the rates at once doubles the time to the next one, up to
   `FreezeMaxTicksBackoff` x. Tools can also ask for a re-measure
   (`FreezeManager.RequestWake(planetId, note)`, e.g. after clearing a jammed belt on a frozen planet).
5. **Saves.** The frozen state is written next to the config (`BepInEx/config/PlanetFreeze/state-<seed>-<tick>.pfz`)
   whenever the game saves, and restored when that save is loaded, so a reload does not start measuring from zero.
   Nothing is added to the save file itself: remove the mod and the next load simulates every planet normally.

## Compatibility

- **PlanetMiner** (stations mining veins themselves): frozen planets keep mining only with a PlanetMiner that knows
  Planet Freeze (it mines frozen planets on their behalf and leaves those amounts out of the frozen statistics). That
  support is offered to PlanetMiner as a pull request; until it is merged, use the build from
  [luojiesi/PlanetMiner](https://github.com/luojiesi/PlanetMiner). With the stock PlanetMiner, set `FreezeMode = Off`
  or expect frozen planets not to mine.
- Mods that change factory simulation per planet (Weaver, Blackbox) are not compatible.
- Runs in the same game as Nearest Station First, UXAssist, BulletTime and some 40 other mods. CheatEnabler,
  Multifunction and GenesisBook get SampleAndHoldSim's own compatibility code (not tested separately here).

## Settings (`BepInEx/config/com.github.jiesiluo.planetfreeze.cfg`)

| key | default | |
|---|---|---|
| `Freeze / FreezeMode` | Auto | `Off` = plain SampleAndHoldSim behaviour, `Listed` = only `FreezePlanets`, `Auto` = every remote planet |
| `General / UpdatePeriod` | 1 | SampleAndHoldSim's frame skipping; keep 1 with freezing |
| `Freeze / FreezeWindowTicks` | 3600 | length of a measuring window |
| `Freeze / FreezeStableWindows` | 3 | windows that must agree before freezing |
| `Freeze / FreezeTrendTol` | 0.03 | output still rising by more than this through every window: keep measuring (0 = off) |
| `Freeze / FreezeMaxTicks` | 108000 | a frozen planet is re-measured after this long (30 game minutes) |
| `Freeze / FreezeRayReceivers` | true | let planets with ray receivers freeze |
| `Freeze / FreezeLaunchers` | true | let planets with EM-rail ejectors / vertical launching silos freeze: their measured sails (per swarm orbit) and rockets go straight into the swarm / sphere, no flight simulated |
| `Freeze / FreezeKeepCombatAwake` | true | planets in combat never freeze: Dark Fog bases or units on the ground (a Dark Fog farm), or for `FreezeCombatHoldTicks` after its turrets fired, an assault was launched at it or something on it lost / regained hit points |
| `Freeze / FreezeCombatHoldTicks` | 18000 | how long a planet stays awake after the last sign of a fight (5 game minutes) |
| `Freeze / FreezeMaxTicksBackoff` | 4 | a periodic re-measure that confirms the frozen rates at once doubles the next interval, up to this x `FreezeMaxTicks` (1 = always `FreezeMaxTicks`) |
| `Freeze / FreezeExcludePlanets` | (empty) | planets never frozen: names as the game shows them or planet ids, comma-separated |
| `Freeze / FreezeRecoverWake` | true | a planet frozen while an input was starved (or an output blocked) re-measures once that input stays full (or the output empty) |
| `Freeze / FreezeBoxes` | true | storage boxes and fluid tanks of frozen planets keep filling / emptying at their measured rate (off: they stand still, as before 1.4.0) |
| `Freeze / FreezeBoxWakeMinTicks` | 18000 | a planet stays frozen at least this long (5 game minutes) before a box makes it re-measure |
| `Freeze / FreezeNoisyRelTol` | 0.3 | planets whose windows still disagree at the longest window but agree within this share, are steady and not rising, freeze on their average (0 = off) |
| `Freeze / FreezeDysonTol` | 100 | frozen ray-receiver planets wake when the sphere's response ratio changes by more than this share (100 = never; they re-measure at `FreezeMaxTicks`) |
| `Freeze / FreezeUnstableAfter`, `FreezeUnstableN2` | 0, 5 | measuring planets are simulated 1 tick in 5 from their first window (3 before 1.3.0) |
| `Freeze / FreezeMineEveryTicks` | 10 | frozen planets call PlanetMiner once every this many ticks |
| `Performance / SplitShipTicks` | true | vessels of planets with many ships in flight are moved by all worker threads |
| `Performance / SphereRecalcTicks` | 30 | a Dyson sphere's power is recalculated at most once every this many ticks while it keeps changing (1 = every tick, as the game) |
| `Performance / BeltStackCheckFirst` | true | sorters stacking onto a belt look whether the neighbouring item can take more before taking the planet's belt-item lock (same result, no queue on jammed belts) |
| `Performance / TrimEmptyBulletPools` | true | every 60 ticks a star's sail-bullet pool with no bullet in flight is set back to empty, so the game stops walking its empty slots every tick |
| `Render / Enabled` | true | the drawing part (was the separate mod Render Trim); drawing only, nothing simulated or saved changes |
| `Render / ShipMode`, `NearDistance` | View, 20000 | interstellar vessels drawn only when they can be seen: flying ones in view at any distance, docked ones within `NearDistance` metres (`All` = the game's way) |
| `Render / ShipShadows`, `CargoShadows`, `BeltShadows`, `DroneShadows` | false | shadows of vessels, belt items, belts, drones (buildings keep theirs) |
| `Render / TrimUploads` | true | the local planet's animation data sent to the graphics card only up to its used length |
| `Render / LazySphereUpload` | true | only the Dyson sphere being drawn updates its node drawing data each tick |
| `Render / SwarmDrawnOnly` | true | only the swarm being drawn moves its sails on the graphics card; other swarms' sails hold still until drawn |

If the separate mod Render Trim is still installed, the `[Render]` part stays off and the log says so: remove Render
Trim (its settings were the same and are now in this mod's config file).

Settings changed defaults in 1.2.0; a config file written by an older version keeps its old values (delete it to get
the new ones).

The other `Freeze*` entries are tolerances and debugging switches; their descriptions are in the config file.
`docs/development-notes.md` records how the model was built and checked.

## Building

`build/PlanetFreeze/PlanetFreeze.csproj` (net472). It needs, outside this repository:

- the game's `DSPGAME_Data/Managed` folder and a BepInEx 5 core folder (paths in `build/Directory.Build.props`);
- a publicized `Assembly-CSharp.dll` (made with BepInEx.AssemblyPublicizer; path `PublicizedDir` in the csproj);
- reference-only (NStrip) copies of CheatEnabler and UXAssist in `reference/` for the compatibility code (not in git).

`tests/Offline` holds the offline tests (decision logic against the publicized assembly, every Harmony patch target
against the real game assembly, alone and with the PlanetMiner fork).

## Licence

MIT — see `LICENSE` (starfi5h's notice for SampleAndHoldSim, plus the notice for the Planet Freeze / Make FPS Great Again changes).
