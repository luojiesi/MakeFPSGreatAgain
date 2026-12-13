# Development notes (0.7.8 – 0.9.3, written while the mod was still a fork named SampleAndHoldSim)

A fork of [starfi5h's SampleAndHoldSim](https://github.com/starfi5h/DSP_Mod/tree/master/SampleAndHoldSim) 0.7.7
(MIT, see `LICENSE`, Copyright (c) 2021 starfi5h; the upstream README is kept as `README-upstream.md`) that adds
**whole-planet freezing**: a remote planet whose station flows are steady is measured, then not simulated at all, and
its stations get the measured average flow every tick. A planet that stops being steady wakes and is measured again.

Same assembly name (`SampleAndHoldSim`), namespace, plugin GUID (`starfi5h.plugin.SampleAndHoldSim`) and config file as
upstream, so mods and scripts that look for SampleAndHoldSim by reflection keep working. Plugin name
`SampleAndHoldSim (PlanetFreeze fork)`.

**Off by default.** With `FreezeMode = Off` the fork decides exactly as upstream does (offline test: `SetFactories`
compared with upstream 0.7.7 for N = 1..10). Switch it on with `FreezeMode = Auto`. Use `UpdatePeriod` 1 with freezing.

## What was measured

- Speed, the user's late-game save (seed 18684627): **35 → 57–59 game steps a second** with `Auto`, about 70 % of all
  entities on frozen planets.
- Accuracy, shadow validation on the same save (planets that would freeze kept simulated, the model run beside them
  on virtual stocks): model E within about **1.5 %** of the real game galaxy-wide for the research hash (0.9994), the
  sphere request (0.9956) and every item. Its worst planets were an output that got pinned after measuring and ore
  planets with 2x ore statistics; 0.8.0 fixes both (Bank wake, mined ore), not yet re-run in shadow. Every throttle
  model (A–D) was worse than none (E): see `PerfLab\variants\freeze-next\NOTES.md`.

## Shadow validation of 0.9.0 (run 6, the user's save, 1.24 million factory ticks)

Model G against the real simulation: hash 1.0007; a minute real / model: 宇宙矩阵 357 809 / 357 717, 反物质 286 467 / 286 513, 临界光子 339 581 / 338 560, 重氢 made 572 890 / 574 120, 氢 used 3 386 829 / 3 388 010, 增产剂 1.022, ores 1.000. Big planets (≥ 10 000 sorters) would be frozen 88 % of the time (E: 72 %).

Lesson: a supplier's own vessels are loaded at dispatch in task 701 (GalacticTransport), before the factory frame. Anything that compares station stocks has to count that as transport. Earlier shadow runs missed it and blamed the model; the real freeze path was never affected.
## How a planet freezes

A factory is a **candidate** when `FreezeMode` allows it (`Listed`: its planet id is in `FreezePlanets`; `Auto`: any)
and it is not the local planet, not a gas giant, and has no EM-rail ejector or vertical launching silo (since 1.2.0 they
may with `FreezeLaunchers`; ray receivers only with `FreezeRayReceivers`). A candidate is **Measuring**: simulated every tick in real time, its station changes
(not ships / drones, which keep running) and statistics summed per window of `FreezeWindowTicks` ticks.

It **freezes** when the last `FreezeStableWindows` (K) windows agree: every item (summed over the planet's stations) and
the research hash differ pairwise by at most `FreezeAbsTol + FreezeRelTol x max(|a|, |b|) + FreezePlanetRelTol x
(largest item sum of the planet)`. Windows double after `FreezeGrowAfter` failures (up to `FreezeMaxWindowMult`); a
planet whose every item flow is below `FreezeLowFlowPerMin` freezes after K windows anyway **if the windows are
steady** (below); one that keeps failing is simulated 1 tick in `FreezeUnstableN` while it keeps measuring.

**Steady (mass balance, 0.9.3).** Per item over the windows: taken from the towers (non-transport, vein-collector ore
counted as arriving) + produced − consumed (the measured statistics) = what piled up inside the planet (belts, buffers,
boxes) or vanished unregistered. Steady when for every item `|piled up| <= FreezeBalanceAbsPerMin x window minutes x
windows + FreezeBalanceRelTol x max(|tower flow|, produced, consumed)`. Left out: warpers (1210), the Dyson statistics
ids, and whatever our PlanetMiner fork mined. The low-flow rule (K windows, and the quick refreeze on one window) needs
it, so a one-way transient — a tower filling empty belts, e.g. fuel rods after the fuel slot of a dark planet was
changed — is no longer frozen as a flow (0.9.2 replayed it: rods taken from the tower into nothing). A freeze by the
normal rule only records it (`BalanceWorst` in the diagnostics) unless `FreezeBalanceGate` is on. A low-flow freeze in
a state file whose windows are not steady is not restored (it measures again).

| Rule | Freezes when | 0.9.3 |
|---|---|---|
| normal | K windows agree | balance recorded (`BalanceWorst`); with `FreezeBalanceGate` an unsteady set counts as unstable |
| low flow | K windows disagree, every item below `FreezeLowFlowPerMin` | only if steady; else "low flow (…/min) but not steady: item …", keeps measuring |
| quick (Tech / MaxTicks / Config / Bank wake) | the new window agrees with the frozen ones | unchanged (gate: also steady) |
| quick low flow | the new window alone, every item below `FreezeLowFlowPerMin` | only if that window is steady; else the quick refreeze is refused |

**Frozen**: never simulated. Every station slot gets its average change each tick (exact integer carry for count,
proliferator points, warpers, vein-collector minerals), clamped to [0, max]; what a full / empty slot could not take
is kept in a bank of up to `|rate| x FreezeSlackTicks` items. Statistics registers are set to the measured average;
research is replayed in matrix points.

## Launchers (1.2.0, `FreezeLaunchers`, off by default)

Planets with EM-rail ejectors / vertical launching silos may freeze. **Measuring**: the ejector / silo transpilers
(`DysonLogic.cs`, the call sites upstream already used for its idle replay) call `LaunchHooks.OnEjectorFired` /
`OnSiloFired`; a Measuring factory counts sails per swarm orbit (the orbit the bullet flies to, `runtimeOrbitId`) and
rockets per window (`WindowRecord.Sails` / `Rockets`; slow measuring's idle ticks count what `DysonIdleTick` replays).
They take part in the stability test like an item flow (sails per orbit and rockets compared pairwise, abs + rel
tolerance, no planet term; also the low-flow and quick-refreeze tests). **Frozen** (frame begin, main thread):
- sails: exact carry per orbit, handed to `DysonSwarm.AddSolarSailList`, the game's own deferred insertion of an arriving
  bullet; task 3321 adds them with the normal sail life, orbit count and 11901 statistics. No bullet is simulated (that
  is the DysonSwarmBullet cost); the flight (a few seconds) is skipped: sails reach the swarm that much earlier at the
  freeze and that much later after the wake (real ejectors start again), which cancels over a frozen period.
  Position: the orbit point the planet's ejectors aim at, with AddBullet's and the arrival's scatter.
- rockets: per rocket `OrderConstructSp` + `ConstructSp` on the sphere's auto node (what `AddDysonRocket` does at launch
  and `RocketGameTick` at arrival: same structure point, 11902 statistics; dark-fog hatred as the silo); the flight is
  skipped. Only while the sphere has an auto node; otherwise they wait and the factory wakes after 60 ticks (Dyson).
- statistics: the sails / rockets the launchers took are the factory's measured consumption and the towers' measured
  flow (as before); 11901 / 11902 / 11903 are registered live by the swarm / sphere, never by the frozen average.

Wakes: swarm orbits changed (Dyson), an orbit gone / disabled that sails go to (Dyson, at once), sphere layers changed
(silos, Dyson), the sphere has nothing to build (Dyson) or something again after the silos idled while measured
(Dyson), an ejector's orbit setting changed (Layout; part of the 60-tick signature). The state file (version 10)
keeps the launch rates, carries and the signatures; a load whose swarm / layers / ejector settings differ measures.

## Wakes (back to Measuring)

| Reason | When |
|---|---|
| Bank | a slot's bank stays at its cap for `FreezeRegimeTicks` ticks: the output cannot be delivered any more, or the input does not arrive any more. Until then that item's statistics register only what really moved. |
| Regime | a slot that was low while measured is above half its max (or a high one below half) for `FreezeRegimeTicks` ticks |
| Bounds | safety net: a slot outside `[-slack, max + slack]` that the average pushes further out |
| Local | the player arrives on the planet |
| Layout | buildings, prebuilds, stations or slot settings changed |
| Tech | a tech changed something this planet's simulation reads (sorter stacks, piler, research speed of speed-limited labs, current tech for a different matrix pattern, mining speed for vanilla miners, receiver techs) |
| Dyson | (receivers) the sphere's response ratio or generation moved by more than `FreezeDysonTol` |
| MaxTicks | `FreezeMaxTicks` elapsed (staggered); after Tech / MaxTicks / Config one agreeing window refreezes it (a low-flow planet: one steady window below `FreezeLowFlowPerMin`) |
| Config | an option changed or the planet stopped being a candidate |

## Options (`[Freeze]` in `starfi5h.plugin.SampleAndHoldSim.cfg`)

| Option | Default | |
|---|---|---|
| `FreezeMode` | `Off` | `Off`, `Listed`, `Auto` |
| `FreezePlanets` | empty | planet ids for `Listed` |
| `FreezeWindowTicks` / `FreezeStableWindows` | 3600 / 3 | window length, windows that must agree |
| `FreezeAbsTol` / `FreezeRelTol` / `FreezePlanetRelTol` | 30 / 0.15 / 0.01 | stability tolerances |
| `FreezeSlackTicks` | 3600 | bank and bounds slack in ticks of the slot's rate |
| `FreezeRegimeTicks` | 1800 | persistence of Regime and Bank wakes |
| `FreezeMaxTicks` | 36000 | re-measure after this long |
| `FreezeGrowAfter` / `FreezeMaxWindowMult` | 4 / 4 | adaptive window |
| `FreezeLowFlowPerMin` | 30000 | low-flow rule (needs steady windows since 0.9.3) |
| `FreezeBalanceRelTol` / `FreezeBalanceAbsPerMin` | 0.25 / 120 | steady-state (mass balance) tolerances: fraction of the item's largest of tower flow / produced / consumed, plus items a minute of window length per window |
| `FreezeBalanceGate` | false | also a freeze by the normal rule must be steady (for a lab run; off = diagnostic only) |
| `FreezeUnstableAfter` / `FreezeUnstableN2` | 4 / 1 | slow measuring (1 tick in N plus upstream replay for a planet that keeps failing); **off by default since 0.9.1**: it overstated a planet whose inputs swing (lab: 毕宿六 - 5号星 反物质 8.4 a minute under slow measuring against 4.9–6.6 simulated, 6.8 in the unfrozen control) |
| `FreezeQuickRefreeze` | true | one agreeing window after Tech / MaxTicks / Config |
| `FreezeRayReceivers` | false | let receiver planets freeze (fixed in 0.7.8.4, not yet confirmed in a real run) |
| `FreezeLaunchers` | false | let planets with EM-rail ejectors / silos freeze (1.2.0, see Launchers) |
| `FreezeDysonTol` | 0.05 | receiver wake |
| `FreezeShadow` / `FreezeShadowVariants` | false / `E,G` | shadow validation (slow: nothing is frozen) |
| `FreezeAdaptStep` / `FreezeAdaptTicks` / `FreezeAdaptMax` / `FreezeAdaptWakeLow` | 0.02 / 600 / 1.5 / 0.5 | model F only (see below) |
| debug | | `FreezeDebugModel3` (H; G and E for comparison; A–D, F only for the shadow tool), `FreezeCatchUp` (false: keep off), `FreezeThrottleWake` / `FreezeThrottleAvgWake` (2 = off), `FreezeDSigma`, `FreezeCriticalMinShare`, `FreezeDysonLog`, `FreezeSlowPath`, `FreezeStateFile`, `FreezeStateIgnoreTick` |

**Model H** (default since 0.9.2): the pools of G, but each slot first moves its own measured share (as E); the pool
only carries the shortfall when a slot is dry / full (its share goes to the other members by room / stock, then to the
pool bank). G spread an input pool's draw over every member by stock, so every demand slot kept an order open and more
ships flew; H keeps the towers that were not drawn from full, as in the real game.

**Model G** (default 0.9.0–0.9.1): E with per-item pooling. The planet's belts and drones share an item over its towers,
so G keeps one averaged flow per item for all slots a belt can feed (station with an input belt port; an input port fills the first storage slot of the arriving item that is not full) and one for all slots an output belt port takes from (an item collected
and handed out has both). Each tick the pool's amount (exact carry) goes to its slots by free room (outputs) or stock
(inputs), proliferator points in the pool's measured ratio; what no slot can take / give is banked per pool (cap =
pool rate × `FreezeSlackTicks`). Bank and Regime wakes work on the pool, the bounds safety net per slot.

**Model F** (0.8.1, rejected by shadow run 2, kept for the tool): E plus one activity factor a per frozen planet (start 1) that scales all its
flows, statistics and hash. a falls by `FreezeAdaptStep` per `FreezeAdaptTicks` ticks with an output or input bank at
its cap (counted since the last rising tick), and rises by the same step after `FreezeAdaptTicks` consecutive ticks
with every output bank empty and room in an output that was pinned while measured, up to min(`FreezeAdaptMax`,
1 / (1 − largest measured full share of an output)). The Bank wake then fires only when a stays below
`FreezeAdaptWakeLow` for `FreezeRegimeTicks`.

`FreezeModel` of 0.7.8.x was renamed `FreezeDebugModel`, so an old `B` is not carried over; 0.9.0 used `FreezeDebugModel2`, 0.9.2 `FreezeDebugModel3`.

## PlanetMiner

Use our PlanetMiner fork (3.1.8 + `MineFrozenFactory` / `TakeMined`). The fork calls `MineFrozenFactory` for frozen
planets on their mining ticks, so they keep mining (veins, energy, fuel as vanilla). Mining is left out of the
measured average (`TakeMined`) and registered live while frozen (`StatDivisor` 1), so mined ore counts once and stops
counting when the slots are full. An unmodified PlanetMiner does not mine on frozen planets.

## Save / load

After every save the frozen state is written to `BepInEx\config\PlanetFreeze\state-<seed>-<tick>.pfz` (newest 20);
loading that save restores the planets that still match, the rest measure again. Other versions' files are ignored.

## Runtime API and tools

`SampleAndHoldSim.FreezeManager` (public static): `SetMode`, `SetPlanets`, `SetOption`, `SetModel`, `SetShadow`,
`RemeasureAll`, `Report`, `GetDiagnostics`, `ShadowReport`, `ShadowReset`, `StatDivisor`, `GetFactoryMode`,
`WriteStateNow`. LiveControl script `FreezeRead` (actions read / set / shadow) uses them.

## Storage boxes and tanks (1.4.0, `FreezeBoxes`)

`FreezeBoxes.cs` (game side, `BoxSet`) and `FreezeBoxCore.cs` (rates, carry, state file). Unit = a box stack (bottom box and
its `nextStorage` chain) or one tank; one flow per (unit, item), never pooled with the towers.

- **Measuring**: boxes are read at the start (`StationBeforeTick`, main thread) and end (`StationAfterTick`) of every
  simulated tick; only that difference counts, so what players and mods take between ticks stays out of the rate. The window
  sums join `ItemTotals`: stability test and mass balance see boxes like towers. Slow measuring counts the last simulated
  tick's change on skipped ticks and pays it into the boxes every 60 ticks (before 1.4.0 boxes filled at 1/5 speed).
- **Frozen**: every 60 ticks (main thread, the game may tell an open storage window) `ticks x sum / den` with exact carry goes
  through `StorageComponent.AddItem(useBan)` / `TakeItem`. Nothing is owed: what does not fit is dropped, as a full box blocks.
- **Wake `Box`**: a flow that has not fitted for `FreezeRegimeTicks` (only if no window moved the box the other way, and not
  after 3 such wakes in a row for the same box); any loss of a box at rest that was full; a nearly full box with a flow below
  half; items put into an empty box; a changed automation limit. Not before the planet was frozen `FreezeBoxWakeMinTicks`.
- State file version 11 (boxes appended). Version 10 files are still read; planets with boxes in them measure again.
- Cost: `BoxSet.CostTicks` / `Scans`, last lines of `Report()`. Left out: battlefield analysis bases.
- Until the wake, statistics still show the measured production of a box that has just become full.

## Limits

- Inside a frozen planet only stations and, since 1.4.0 (`FreezeBoxes`, below), storage boxes and tanks change: belts and buildings stay as they were; power is not
  simulated (stations charge at the last satisfaction); a power shortage that starts while frozen is not seen.
- Dark fog, turrets, shields on frozen planets; gas giants never freeze; EM-rail ejectors / silos only with `FreezeLaunchers`
  (not in shadow mode: a Shadow launcher planet is simulated, its launches are not modelled).
- `GameLogic.timei` is one value a frame: with `UpdatePeriod` > 1 Measuring planets see upstream's focus time; use 1.
- Needs ≥ 2 worker threads (as upstream). Changing N in the UI resets all freeze state.
- A frozen slot's proliferator points are clamped at 0.

## What changed against upstream 0.7.7

`src/Freeze/` (new: core, per-factory logic, manager, state file, shadow); `MainManager.SetFactories` (modes);
`GameLogic_Patch` (work array also with N = 1); `StationLogic` (frozen station step, snapshots skipped for N = 1);
`ManagerLogic` (frozen registers, measuring, shadow, Dyson request); `ThreadManager_Patch` (PlanetMiner call, receiver
request capture); `GameTick_Patch` (real time for Measuring); `Compatibility.PlanetMiner` (skip for PlanetMiner forks);
`Plugin` (name, version, `[Freeze]` section).
