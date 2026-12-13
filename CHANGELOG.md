## Make FPS Great Again 1.4.0 (2026-12-13)
Measured on the same 112-planet save as 1.3.3, both versions on the same night (2026-12-13, 30 min after loading each):
51.6 steps a second with 1.4.0, 50.5 with 1.3.3 (same within noise); frozen share, frame rate and galaxy totals the same.
On a frozen mall planet with 395 boxes every item fills at its fully simulated rate (e.g. 1621 a minute against 1623); with
1.3.3 those boxes did not move for 30 minutes. Reading the boxes cost 2.3 s of main-thread time in 35 minutes.
- **Storage boxes and fluid tanks of frozen planets keep filling and emptying** (`FreezeBoxes`, default on). Before, only
  logistics stations moved on a frozen planet: a box that was still filling stopped (and filled at 1/5 speed while the planet
  was measured), and a full box emptied from far away (remote storage mods, automatic refills of the logistics slots) was not
  filled again until you landed there. Boxes and tanks are now measured and replayed like towers. A planet re-measures when a
  box becomes full or empty, or when items are taken from a full box, at most once every `FreezeBoxWakeMinTicks` (5 game
  minutes). Planets without boxes are not affected.

## Make FPS Great Again 1.3.3 (2026-12-10)
Measured on the same 112-planet save and lab conditions as 1.3.2 (30 min after loading): steps a second, frozen share
and galaxy totals the same as 1.3.2 (white matrices 237.2 万 a minute at 30 min); the new wake fired 0 times there,
so it costs nothing on a planet set whose supply is steady.
- **Planets that are never frozen** (`FreezeExcludePlanets`): planet names as the game shows them (or planet ids),
  comma-separated, e.g. `毕宿六 - 5号星, 103`; spaces, case and full-width commas do not matter. Works in every
  `FreezeMode`; a frozen planet added to the list wakes at once, one taken off may freeze again.
- **A planet frozen while short of supply re-measures once the supply is back** (`FreezeRecoverWake`, default on).
  An input that was starved while measured (empty at least 2 % of the ticks, under 30 % full on average) and now stays
  at least 90 % full for 2 x `FreezeRegimeTicks`, or an output that was blocked (full at least 2 % of the time, over
  70 % full on average) and now stays under 10 %, wakes the planet (`Regime`, "supply recovered" / "demand rose").
  Before, only slots that stayed low / high through every measured sample did this; with lumpy ship deliveries a
  starved input never qualified, so a planet frozen while starved kept its low rate until `FreezeMaxTicks` (and with
  1.3.2's backoff up to 4 x longer).

## Make FPS Great Again 1.3.2 (2026-12-07)
Measured on the 112-planet save (37 white-matrix planets, same save, frozen state and lab conditions as the 1.3.0
numbers): 5 - 30 min after loading the same as 1.3.0 (none of the changes below has acted yet then); 45 - 85 min:
55.5 / 57.2 / 55.7 / 59.0 / 59.7 steps a second, measuring planets down to 5 - 8 (1.3.0 had 12 - 19 at 30 min),
65 planets at 2 x FreezeMaxTicks, 3 noisy freezes (one of them woke again on a short input, as it should); galaxy
totals within 1 % (white matrices 238.3 / 236.7 万 a minute at 35 / 65 min; 1.3.0 236.4 / 239.4 at 15 / 30 min).
- **Dark Fog farms no longer stop.** A planet with Dark Fog on its ground was frozen like any other: the game runs
  Dark Fog bases, turrets, shields, battlefield analysis bases (drop pickup) and combat drones only for simulated
  planets, so a frozen farm stood still (and a measuring one ran at 1 tick in 5). Such planets are now never frozen
  (`FreezeKeepCombatAwake`, default on): Dark Fog bases / turrets / units on the ground, and for
  `FreezeCombatHoldTicks` (default 18000 = 5 game minutes) after the planet's turrets fired, a Dark Fog lancer assault
  was launched at it, or anything on it lost / regained hit points. A relay landing on a frozen planet or an assault
  sent at one wakes it on the next tick (wake reason `Combat`). Sandbox test (new combat game): a remote planet with a
  Dark Fog base was frozen by 1.3.1 and its base stopped growing; now it stays awake and grows at the local rate; an
  empty frozen planet woke the tick an assault was launched at it and refroze 5 game minutes later.
- **Quick re-freeze also for planets frozen on long windows.** A planet that needed longer windows to settle
  (`FreezeMaxWindowMult`) could never quick-refreeze: every wake started again at 1-minute windows, so each periodic
  re-measure cost a full measurement (up to ~100 000 ticks at 1 tick in 5). Wakes that may quick-refreeze now
  re-measure with the window length the planet was frozen on.
- **Periodic re-measures back off** (`FreezeMaxTicksBackoff`, default 4): when a `FreezeMaxTicks` re-measure confirms
  the frozen rates at once, the next one waits twice as long (up to 4 x); any freeze that needed a full measurement
  goes back to 1 x. Not kept in the state file (1 x after a load).
- **Noisy but steady planets freeze** (`FreezeNoisyRelTol`, default 0.3): windows that still disagree at the longest
  window but agree within 30 %, pass the mass-balance test and do not rise are frozen on their average (lumpy ship
  deliveries and proliferator swings kept a few big planets measuring for ever). Their quick re-freeze uses the same
  tolerance.

## Make FPS Great Again 1.3.1 (2026-12-05)
- **Renamed from Planet Freeze**（整星冻结 → 让帧数再次伟大）. On Thunderstore this is the new package
  `DSPCraftingSpeed-Make_FPS_Great_Again`; the old `DSPCraftingSpeed-PlanetFreeze` is deprecated. Nothing else changed:
  same code as 1.3.0, same plugin GUID `com.github.jiesiluo.planetfreeze`, same `PlanetFreeze.dll`, config file and
  `BepInEx/config/PlanetFreeze/` state files, so settings and frozen states carry over. If both packages are installed,
  BepInEx loads only one of them (same GUID); remove the old one.

## Planet Freeze 1.3.0 (2026-12-05)
- **Render Trim is now part of Planet Freeze** (section `[Render]` of this mod's config; it was the separate mod
  DSPCraftingSpeed-RenderTrim 1.1.0). Drawing only: logistics vessels drawn only when they can be seen (flying ones in
  view at any distance, docked ones within `NearDistance`), no shadows for vessels / belt items / belts / drones, the
  local planet's animation pools uploaded only up to their used length, and (new) only the Dyson sphere being drawn
  updates its node drawing data each tick. A station with no vessel at work far from the camera is skipped whole when
  choosing the vessels (2.3 → 1.15 ms a frame). If the separate Render Trim is still installed, Planet Freeze's copy
  stays off and says so in the log: remove Render Trim. Settings: `Enabled`, `ShipMode` (View / Near / All),
  `NearDistance`, `ShipShadows`, `CargoShadows`, `BeltShadows`, `DroneShadows`, `TrimUploads`, `LazySphereUpload`.
- A Dyson sphere's power is recalculated at most once every `SphereRecalcTicks` ticks (new, `[Performance]`, default 30;
  1 = the game's way). The game sums every node, shell and sail of a sphere on every tick its power may have changed;
  a sphere still absorbing sails into its shells, or whose swarm loses expiring sails, asks for that every tick (15
  spheres of 900 nodes / 650 shells: 1.0 ms of main-thread time a tick). The first change after a quiet spell still
  applies at once; while changes keep coming the sphere's power follows them every half second.
- Measured together with the lazy sphere upload above (112-planet save, mecha on a full planet, four
  20-second on / off pairs): 38.4 → 40.6 logic steps a second (+5.5 %); recalculations served 3 249, skipped 92 096.
- **Empty sail-bullet pools are no longer walked every tick** (`[Performance] TrimEmptyBulletPools`, default on). The
  game walks every star's sail-bullet pool up to the highest slot ever used, on every tick, whether bullets are in
  flight or not, and that mark never comes down. A launch planet that was awake once (measuring, or before launch
  freezing) leaves 20 000 - 110 000 empty slots behind; with the planet frozen (sails go straight into the swarm) they
  stay empty and are still walked. Every 60 ticks a pool with no bullet in flight is now set back to empty. Same
  bullets, same sails. Lab 2026-12-05 (37 white-matrix planets, full planet): 15 pools, 959 900 empty slots, 45 CPU-ms a
  frame on the worker threads → gone from the profile. Worker time only: two labs side by side showed no change in
  steps or frames a second beyond the noise (the workers did it while otherwise idle).
- Slow measuring now simulates a measuring planet 1 tick in **5** (`FreezeUnstableN2`, default 5, was 3). Same save
  and freeze state, two labs side by side, 5 - 30 min after loading: 54.7 → 57.3 steps a second, 27.1 → 29.2 frames;
  galaxy totals within 0.6 % (宇宙矩阵 −0.6 % / −0.5 %, 临界光子 −0.3 % / +0.0 %). A config file written by an older
  version keeps its value: set it to 5 by hand.
- **Sorters stacking onto a backed-up belt no longer queue on one lock** (`[Performance] BeltStackCheckFirst`, default
  on). A sorter that stacks onto a belt (mostly two-way sorters next to stations) tries every tick to add its items to
  the item next to it on the belt, and the game takes the planet's single belt-item lock before looking whether that
  item can take more. On a jammed belt it almost never can, so thousands of sorters on all threads waited on that one
  lock: 15 800 such tries a tick at 4.8 µs each on one stalled 45 000-sorter planet (75 CPU-ms a tick, sorter phase 9 ms
  on its ticks). The same test is now made before the lock (same result: the belt's own lock, which the caller holds,
  already keeps everything that could change that item away). Tries 6.3 → 0.6 µs, sorter phase 1.90 → 0.34 ms a tick.
- **Only the swarm being drawn moves its sails on the graphics card** (`[Render] SwarmDrawnOnly`, default on). The game
  runs two compute passes over every sail of every star's swarm on every logic tick, also for stars nobody looks at
  (43 million sails in the test save: the 4090 at 95 % and the frame waiting for it). Sails of other swarms hold still
  until that swarm is drawn again; sail lifetime, absorption into the shell, sail count and power are kept by the game
  on the CPU and do not use these positions. GPU 95 % → 52 %, 223 → 150 W.
- Production statistics use as many threads as without this mod. The game picks the number of statistics threads from
  the number of factories it simulates; with most planets frozen that number dropped below 40 and the statistics of all
  planets ran on 7 threads instead of 20 (0.91 → 0.61 ms a tick).

## Planet Freeze 1.2.0 (2026-12-04)
Measured on a 112-planet save (8.7 million buildings, 10 000 stations, 100 000 interstellar vessels): without the mod
14 logic steps a second; with 1.0.2 about 36 (mecha on an empty planet); with 1.2.0 about 47 with the mecha on a full
planet (with the drawing-only mod Render Trim; the full planet is otherwise limited by drawing) and 51–58 on an
empty one. Galaxy totals (white matrices, critical photons, antimatter, deuterium, hydrogen)
within 1 % of the unfrozen game over 25-minute runs from the same start.
- **Ships of busy planets are moved by every worker.** The game moves all interstellar vessels of one planet on one
  worker thread; a planet with 622 interstellar stations and 5 000 vessels in flight took 2.8 ms there while the other
  workers waited. Planets with more than max(256, all ships / 2 / workers) vessels in flight now have their stations'
  vessel step run in chunks of ~160 vessels by all workers, each chunk after its planet's own station step (same game
  code; such a planet's stations see this tick's arrivals one tick later in their demand). Transport phase 3.0 → 1.6 ms.
  Option `[Performance] SplitShipTicks` (default on).
- The transport phase's planet order (largest first) now sorts only the planets that are really simulated; frozen
  planets used to be sorted in and taken last.
- **Planets with EM-rail ejectors / vertical launching silos may freeze** (`FreezeLaunchers`, now on by default): while
  measured, sails are counted per swarm orbit and rockets per window; frozen, the sails go straight into the swarm
  every tick (no bullet flight) and rockets into the sphere's next node. They wake when swarm orbits, sphere layers or
  ejector orbit settings change, or the sphere has nothing left to build. State file version 10.
- Frozen planets mine in batches: PlanetMiner is called for a frozen planet once every `FreezeMineEveryTicks` ticks
  (new, default 10; rounded down to a multiple of PlanetMiner's pass interval, planets take turns by factory index)
  instead of on every pass tick. With mining speed research above 60x the interval is 1 tick, so 40 frozen planets
  meant 40 walks over every station every tick (3.4 ms of main-thread time measured in a real game). A PlanetMiner
  build with batched passes (option `BatchFrozenPasses`) mines all passes due since the last call in one walk: same
  ore, energy, fuel and vein depletion, about 1/10 of the CPU. An older PlanetMiner build mines the passes one by one
  (same ore, no saving). `FreezeMineEveryTicks = 1` = the 1.0.2 behaviour; `FreezeSlowPath` calls every tick, unbatched.
- `FreezeUnstableAfter = 0` means: every measuring planet is simulated 1 tick in `FreezeUnstableN2` from its first
  window.
- **New defaults** (the settings the numbers above were measured with; an existing config file keeps its old values —
  delete the file or change them by hand to get these): `FreezeRayReceivers` true, `FreezeLaunchers` true,
  `FreezeDysonTol` 100 (was 0.05: the sphere's response ratio jumps whenever towers elsewhere fill up and woke all
  ray-receiver planets at once; they are re-measured at `FreezeMaxTicks` instead), `FreezeMaxTicks` 108000 (30 game
  minutes, was 10), `FreezePlanetRelTol` 0.04 (was 0.01), `FreezeUnstableAfter` 0 and `FreezeUnstableN2` 3 (measuring
  planets simulated 1 tick in 3; was off).
- Frozen planets mine in batches: PlanetMiner is called for a frozen planet once every `FreezeMineEveryTicks` ticks
  (new, default 10; rounded down to a multiple of PlanetMiner's pass interval, planets take turns by factory index)
  instead of on every pass tick. With mining speed research above 60x the interval is 1 tick, so 40 frozen planets
  meant 40 walks over every station every tick (3.4 ms of main-thread time measured in a real game). A PlanetMiner
  build with batched passes (option `BatchFrozenPasses`) mines all passes due since the last call in one walk: same
  ore, energy, fuel and vein depletion, about 1/10 of the CPU. An older PlanetMiner build mines the passes one by one
  (same ore, no saving). `FreezeMineEveryTicks = 1` = the 1.0.2 behaviour; `FreezeSlowPath` calls every tick, unbatched.
## Planet Freeze 1.0.2 (2026-12-02)
- Planets still ramping up are no longer frozen half way up. Seen in a real game: a new white-matrix planet was frozen
  while its research climbed 221 → 231 → 243 M a window (+4.7 % a window — inside the 15 % window tolerance), then
  replayed that rate for 10–20 minutes, woke, climbed a little and was frozen again. Now the research hash and the three
  largest production registers must not rise through all windows by more than `FreezeTrendTol` (new, default 0.03;
  0 = off); the same check refuses a quick re-freeze when the first window after a wake is that much above the frozen
  rates. Only rising output is held back (a ramp ends); falling output, typical of planets whose products back up,
  is left to the normal rule. Checked against the windows of the 40 frozen planets of that game: 4 are held, all
  really rising; the other 36 freeze as before.
- New `FreezeManager.RequestWake(planetId, note)`: a tool that changed a planet without building anything (clearing a
  jammed belt) asks for a re-measure; a frozen planet wakes at its next tick (as a Layout wake, no quick re-freeze on
  the old rates), a measuring one restarts its windows.
- Offline tests 239 / 239.

## Planet Freeze 1.0.1 (2026-12-02)
- Bug (seen in a real game): proliferator points of station slots drifted on frozen planets. Two fuel towers of one planet
  feeding the same stars ended at 0 points and at 30–39 points an item (a sprayed item has 4); supply towers fed only by
  4-point items held 1.8–3.8 an item. Measured on one tower: running, 59 items left with 1888 points (32 an item, its own
  stock ratio); frozen, 151 items left with 198 points.
  - Items that leave a tower in the frozen replay now take that tower's own points, as the game's `split_inc` gives them
    (before: the measured window's ratio, for pools the whole pool's ratio, so a low tower went below 0, was clamped to 0 -
    points made from nothing - and its twin kept piling up).
  - Items that arrive now get the points of the measured ARRIVALS (ticks whose count rose), when that differs from the net
    ratio: a supply tower that ships of other planets also emptied while it was measured had a net ratio of nothing in
    particular (2.5 replayed for 4).
  - Pools: the points of arriving items had their own carry, apart from the items'. A tick whose points came due
    while no item did put them all on the pool's FIRST tower, and every split's remainder went to the first towers
    (seen: the first 奇异湮灭燃料棒 supply tower at 6.6–7.8 points an item, its nine twins at 1.8–3.8, although the
    measured flow was exactly 4). Now each tower's arriving items bring the measured points per item, carried per tower.
- Bug: warpers fed by belt were replayed without the station's limit. A frozen tower whose vessels flew less than while
  measured piled up warpers from nothing (seen: 64 interstellar stations holding 51–132 of 50). The replay now keeps
  the count within [0, warperMaxCount], as the game's belt does.
- Bug: statistics of a pooled item follow what really moved once a tower of the pool is full or dry, but moves were
  counted by each tower's own measured sign: a tower that joined the pool by its ports (rate 0 while measured) was not
  counted, a tower in both pools could be counted backwards. Moves are now counted in the pool's direction.
- Smaller: a slot's replayed points never go below 0 without items any more (the clamp to 0 would have made points);
  `ActiveEnd`'s ±64 count limit now cuts the points in the same proportion; `IdleEnd` (UpdatePeriod > 1) keeps points
  at 0 or above.
- State file core version 9 (arrival counts per slot and window): a 1.0.0 state file's planets are not restored, they
  measure again after the first load.
- First release on Thunderstore; own icon (the SampleAndHoldSim icon is no longer used).
- Offline tests: 237 (TakePoints, ArrivalPoints, PoolStatsDirection new).

## Planet Freeze 1.0.0 (2026-11-30)
- Own identity: plugin GUID `com.github.jiesiluo.planetfreeze`, name "Planet Freeze", assembly and namespace
  `PlanetFreeze`, config file `com.github.jiesiluo.planetfreeze.cfg` (until now the fork used SampleAndHoldSim's).
  Based on starfi5h's SampleAndHoldSim 0.7.7 (MIT); declared incompatible with it, since both patch the same code.
- Defaults for a freeze mod: `FreezeMode = Auto`, `UpdatePeriod = 1`.
- Freezing itself unchanged from fork 0.9.3; the state files (`BepInEx/config/PlanetFreeze/`) are read as before.
  Moving from the fork: copy the settings of `starfi5h.plugin.SampleAndHoldSim.cfg` into the new config file.
- PlanetMiner support needs a PlanetMiner that looks for the assembly `PlanetFreeze` as well as `SampleAndHoldSim`.

## PlanetFreeze fork 0.9.3 (2026-11-29, release candidate 4)
- Bug (seen in a real game on 0.9.2): a dark planet frozen at zero flow had its fuel slot changed; the tower pushed the arriving rods onto the empty belts, a one-way transient (−3191 … −1796 a window, nothing consumed). The low-flow rule froze it anyway at −2423 a minute, and the frozen replay then removed 2423 rods a minute from the tower into nothing (a second, powered planet got −893 a minute the same way; the quick low-flow refreeze had the same hole).
- Fix: a steady-state (mass balance) test of the windows: per item, taken from the towers + produced − consumed (vein-collector ore counted as arriving; warpers, Dyson statistics ids and PlanetMiner's mined items left out) must stay within `FreezeBalanceAbsPerMin` (120 a minute of window, per window) + `FreezeBalanceRelTol` (0.25) x max(|tower flow|, produced, consumed). The low-flow rule and the quick low-flow refreeze freeze only steady windows; otherwise the planet keeps measuring ("low flow (…/min) but not steady: item … left towers …, consumed …, produced …"). A low-flow freeze in a state file whose windows are not steady is not restored.
- Freezes by the normal stability rule are unchanged (same rates, carries, state file version); the balance is only recorded (`BalanceWorst` / `BalanceOk` in `GetDiagnostics`, "balance …" in the report). New option `FreezeBalanceGate` (default false) makes an unsteady normal freeze fail like an unstable one, for a later lab run.

## PlanetFreeze fork 0.9.2 (2026-11-28, release candidate 3)
- Model H is the default: each pooled slot first gets its own measured share (as E), the pool only carries the shortfall (a dry / full tower's share goes to the others, the pool bank last). G's draw-by-stock put an order on every demand slot. Lab: shadow accuracy equal to G, big planets frozen 81 % vs 83 %; in a real run fewer extra ships than G (铜矿 in transit +24 % vs live instead of +54 %). Option renamed FreezeDebugModel3 (an old G is not carried over); G and E still selectable.
- Blocked pools (0.9.0) also for model H: the Bank-wake pool key was only set for G, so a stuck H pool woke again and again.
- Pool ledger counters (applied, transport into members, ticks) for the lab ledger (freeze-audit).
- State restore: research speed is compared only for factories with research hash and speed-limited labs (0.9.1 rejected 15 of 22 after a research-speed level-up).

## PlanetFreeze fork 0.9.1 (2026-11-28, freeze-next, from the lab checks)
- Layout changes (entity removed / built, prebuild added / removed, station slot set) wake a frozen planet at the next tick start (postfixes), not at the 60-tick signature check.
- Restored planets simulate one real tick before the frozen replay (power satisfaction of station charging is not in the save; it was 0 after a load and ships stopped).
- State file version 9: blocked-pool counts saved; whole-file checksum (a damaged file is ignored, not partly restored).
- Slow measuring off by default (FreezeUnstableN2 = 1): it overstated a planet whose inputs swing.

## PlanetFreeze fork 0.9.0 (2026-11-28, freeze-next, release candidate 2)
- Default model G (per-item pools over the towers belts can feed / take from); option renamed FreezeDebugModel2 (an old E is not carried over), E still selectable for comparison.
- A pool whose Bank wake is followed by a quick refreeze with unchanged rates more than twice in a row is blocked: no more Bank wakes, its output dropped at the cap, statistics follow what moved; any other wake gives it a new chance. Bank wakes of pools now arm the quick refreeze.
- FreezeRead summary names the model and the blocked pools.

## PlanetFreeze fork 0.8.5 (2026-11-28, freeze-next)
- Shadow: the virtual slots get everything that is not belt flow (the whole tick's real change minus the belt deltas), so a supplier's own vessels loaded at dispatch (task 701) are included; the share outside the 1700-1800 window is reported.

## PlanetFreeze fork 0.8.4 (2026-11-28, freeze-next)
- Model G: pool Bank wake when the pool bank stays above half its cap for FreezeRegimeTicks (the at-cap-in-a-row rule never fired while flow was dropped).
- Shadow diagnostics per pool (zero-room ticks, dropped at cap, virtual / real level, transport, over max / below 0, bank, residual) and per item outside the pools. State file version 8 (unchanged).

## PlanetFreeze fork 0.8.3 (2026-11-28, freeze-next)
- Model G: pool membership by belt ports (a slot of a station with an input belt port is in the item's output pool, a slot an output port takes from is in its input pool; a measured flow also counts); a slot can be in both pools.
- Shadow: per pool measured / real / model flow a minute next to the worst items.
- Receivers: the response and generation are sampled where the receivers read them (start of task 1301), for measuring, frozen checks and the shadow. State file version 8.

## PlanetFreeze fork 0.8.2 (2026-11-28, freeze-next)
- Model G (candidate): E with per-item pooling (one output pool and one input pool per item, handed out by room / stock, pool banks, pool Bank and Regime wakes, per-slot bounds).
- Shadow: default variants E,G (F rejected by shadow run 2, code kept); big-planet lines name the worst station flows with split error; receiver lines (Dyson would-be wakes, response range, reference); a would-be Dyson wake now takes the new sphere conditions as its reference. State file version 7.

## PlanetFreeze fork 0.8.1 (2026-11-28, freeze-next)
- Model F (debug / shadow, candidate default): E plus a slow activity factor a (FreezeAdaptStep / Ticks / Max / WakeLow); Bank wake only when a stays below FreezeAdaptWakeLow.
- Shadow report: per big planet would-be wakes and would-be frozen share, time-weighted share of big planets, absolute numbers a minute (hash, 6006, 1122, 1208, 1121, 1120). Default variants A-F.
- Dyson log prints the game's own per-planet request (idle planets: what is replayed after the log, and the star total including it).
- Slow measuring of receiver planets: idle ticks take the last captured request (they read the response-scaled one before). State file version 6.

## PlanetFreeze fork 0.8.0 (2026-11-28, freeze-next, release candidate)
- Model E (no throttle) is the default; A-D only for the shadow tool (option renamed FreezeDebugModel). Catch-up stays off.
- Bank wake: a slot whose bank stays at its cap for FreezeRegimeTicks (output undeliverable / input missing) wakes the planet, detail names item, station and slot; until then that item's statistics register only what moved.
- Mined ore counted once: PlanetMiner's registrations are left out of the measured average (TakeMined) and registered live while frozen (StatDivisor 1); needs the PlanetMiner fork with TakeMined (older: as before).
- State file version 5. README rewritten.

## PlanetFreeze fork 0.7.8.4 (2026-11-28, freeze-next)
- Receiver request captured before the response scaling (task 1301); FreezeModel A-E (default B), FreezeCatchUp; shadow validation mode; throttle causes named; Dyson log.

## PlanetFreeze fork 0.7.8.3 (2026-11-28, freeze-next)
- Cheaper per tick: mining only on pass ticks, no station snapshots for Normal N = 1 factories, active-slot FrozenEnd, cached statistics factors; FreezeSlowPath debug switch.

## PlanetFreeze fork 0.7.8.2 (2026-11-28, freeze-next)
- Receiver request from the receivers; techSpeed wake only speed-limited; availability-based throttle and per-item statistics; catch-up for planets measured while pinned; state file v3; no state read for the menu demo.

## PlanetFreeze fork 0.7.8.1 (2026-11-27, freeze-next)
- Banked (unbiased) throttle; quick refreeze by the low-flow rule; slow re-measure of low-flow planets; active reasons.

## PlanetFreeze fork 0.7.8.0 (2026-11-27, built into PerfLab\variants\freeze-next)
- Frozen state kept across save / load (state file per galaxy seed and tick); ray-receiver planets can freeze (FreezeRayReceivers, averaged Dyson request, Dyson wake).

## PlanetFreeze fork 0.7.7.7 (2026-11-27)
- Research in matrix points (no wake on a tech switch for matrix-limited labs); staggered MaxTicks; quick refreeze counters; big-planet frozen share.

## PlanetFreeze fork 0.7.7.6 (2026-11-27)
- Throttle wakes off by default; quick refreeze after Tech / MaxTicks / Config wakes; Bounds only for slots the freeze moved out; UnstableN 5, UnstableAfter 4.

## PlanetFreeze fork 0.7.7.5 (2026-11-27)
- Throttle shares weighted by flow over all items; research counts as an unblockable output; richer throttle wake details.

## PlanetFreeze fork 0.7.7.4 (2026-11-27)
- Back-pressure throttle (blocked outputs / starved inputs) instead of the Bounds wake; Throttle wake; slow measuring 1 tick in N for factories that keep failing.

## PlanetFreeze fork 0.7.7.3 (2026-11-27)
- Mining wake only for vanilla miners; slack 3600; regime persistence; adaptive window; low-flow rule; sorter counts.

## PlanetFreeze fork 0.7.7.2 (2026-11-27)
- Defaults W 3600 / RelTol 0.15, PlanetRelTol 0.01; tech wake by history signature; min/max slot classes; wake details, worst items, entity share.

## PlanetFreeze fork 0.7.7.1 (2026-11-27, prototype, not published)
- Whole-planet freezing (FreezeMode Off / Listed / Auto, default Off = upstream). See README.md.

## Changelog

#### v0.7.7
- Fix errors in game main menu.  

#### v0.7.6 (DSP-0.10.34.28396)
Thanks FyisFe for the following fixes:  
- Fix lab tower produce / consume rates drop on focus local planet.  
- Fix ray recivers don't receive lens on focus local planet.

#### v0.7.5 (DSP-0.10.34.28326)
- Fix UI in new game version.  

#### v0.7.4
- Fix solar sails disappear.  
- Fix ILS import and export stats.  
- Fix attack drone doesn't attack enemies.  
- Known issue: Patrolling Dark Fog ground units animation is discontinuous.  

#### v0.7.3
- Fix space warper count change abnormal in stations.  

#### v0.7.2
- Fix error when building new stations.  
- Add GenesisBook compat v3.1.4 for dyson sail ejectors.  

#### v0.7.1
- Fix a bug that sails cannot be absorbed.  

#### v0.7.0 (DSP-0.10.33.27026)
- Adapt to game new multithreading system version.  

<details>
<summary>Previous Changelog</summary>

#### v0.6.21
\- Fix Advance Miner sometimes buffer overflow when cargo is exceed the limit.  
\- The miner will have buffer item set to normal range (0-50) when the game loads.  

#### v0.6.20
\- Update CheatEnabler compat to v2.3.31  

#### v0.6.19
\- Fix that Advance Miners sometimes have negative number in temp storage.  

#### v0.6.18
\- Fix Weaver warning detection.  

#### v0.6.17
\- Add config `EnableKillStatsFuzze` to switch kill count algorithm.  
\- Add Weaver incompatible warning.  

#### v0.6.16
\- Scale Dark Fog drop lifetime on remote planets in order to fix Dark Fog farm production lower issue.  

#### v0.6.15
\- Fix ejectors don't auto retarget orbit on remote plaents.  

#### v0.6.14
\- Update PlanetMiner compat to v3.1.1  

#### v0.6.13
\- Adapt item transition across levels in stacked Labs changes for DSP-0.10.31.24646  

#### v0.6.12
\- Update CheatEnabler compat to v2.3.36  

#### v0.6.11
\- Scale kill stats for remote slowed planets.  

#### v0.6.10
\- Fix UI change for DSP-0.10.30.23430  

#### v0.6.9
\- Update for DSP-0.10.30.23292  
\- Remove Multfuntion_mod compat as the compat patch is outdated.  

#### v0.6.8
\- Fix IndexOutOfRangeException in `PowerExchangerComponent.CalculateActualEnergyPerTick`.  

#### v0.6.7
\- Add config `Combat` - `EnableRelayLanding` to enable/disable Dark Fog relay from landing.  
\- Add Auxilaryfunction compat for its stop factory feature.  

#### v0.6.6
\- Fix IndexOutOfRangeException in FactoryManager.SetMineral.   

#### v0.6.5
\- Add config `UI`:`WarnIncompat` to stop mod incompatibility warning showing up in the future.  

#### v0.6.4
\- Missiles and plasma cannons now have damage sclae up on remote planets.  
\- Relay will not land on planets with shield on remote star systems.  

#### v0.6.3
\- Discard the change to hives ticks. Now all space hives will not be affected and run in normal speed.  
\- Remote systems now have Lancers damage scale down to the ratio.  

#### v0.6.2
\- Bugfixes for index out of range error in UpdateHives and MainManager.TryGet.  

#### v0.6.1
\- Focus local now will focus on local star system, including every hives and planets in the system.  
\- Player space fleet now always run in normal speed.  
\- Fix time value error in enemy tick logic take make enemy behave abnormally.  

#### v0.6.0 (DSP-0.10.28.21014)
\- Adapt to game Dark Fog version. (The battle part still needs testing)  
\- `UpdatePeriod` default value is not set to 5.  
\- Remove TCFV and Multfuntion compat support.  

#### v0.5.7  
\- Remove vein logic.  
\- Update CheatEnabler compat to v2.3.1  
\- Update Multfuntion mod compat to v2.8.6  

#### v0.5.6  
\- Add CheatEnabler 2.2.0 compat.  
\- Fix PlanetMiner 3.0.7 compat.  

#### v0.5.5
\- Fix stats incorrect for Multfuntion mod planet miners.  

#### v0.5.4
\- Fix len consumption rate abnormal on idle factories.  
\- Fix IsNextIdle value of focus factories.  
\- Add PlanetMiner 3.0.7 compat.  

#### v0.5.3
\- Fix TCFV compat: fix that sheild doesn't regenerate on some planets.  

#### v0.5.2
\- Add Blackbox compat  
\- Hide station UI when flow rate = 0.  

#### v0.5.1
\- Fix error when player land on an unexplored planet.  
\- Reduce memory allocation to fix stuttering.  

#### v0.5.0 (DSP-0.9.27.15466)
\- Rework: Change logic from MaxFactoryCount to UpdatePeriod, add related config.    
\- Remove vein comsumption rate UI.  
\- Enable station storage to have negative values to prevent generating extra item.  
\- Fix compat with Auxilaryfunction. Add guard to prevent all vein disappear.  
\- Add compat with Multfuntion mod, TheyComeFromVoid.  

#### v0.4.2
\- Fix error when NebulaAPI is not enabled.  

#### v0.4.1
\- Fix vein UI errors cause by vein manipulation.  
\- Improve compatible with Nebula.  

#### v0.4.0
\- Fix ship delivery from other stations sometimes gets multiplied.  
\- Change UI settings to let users customize monitor time.  

#### v0.3.3
\- Fix compatibility for game version 0.9.26.13026  
\- Fix Advance Miner mining amount.  

#### v0.3.2
\- Fix compatibility for game version 0.9.26.12900

#### v0.3.1
\- Fix warper consume stat.  
\- Fix vein amount decrease in InfiniteResource.  
\- Copied rockets now find new target when the node is full.  

#### v0.3.0
\- Add a config option to switch display unit (/s or /min)
\- Fix game crash when unlocking tech background.  

#### v0.2.1
\- Fix a bug that sometimes switching game with veinUI enable will get errors.  

#### v0.2.0  
\- Add EnableVeinConsumptionUI option.  
\- Fix error when removing stations.  

#### v0.1.1  
\- Fix veinGroup value changes.  

#### v0.1.0  
\- Initial release.  

</details>











