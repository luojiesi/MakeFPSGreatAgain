using System;
using System.Collections.Generic;

// PlanetFreeze fork: per-factory freeze state machine and the station / statistics bookkeeping (game glue).
namespace PlanetFreeze
{
    public partial class FactoryManager
    {
        public FactoryMode Mode = FactoryMode.Normal;
        public FreezeCore Core;
        public long TicksNormal, TicksMeasuring, TicksFrozen;
        public int Freezes, MeasureRestarts, QuickFreezes;
        public readonly int[] Wakes = new int[WakeReasons.Count];
        public long ModeSince;
        public string LastWake = "";

        internal volatile int PendingWake = -1;    // set by the statistics task (bounds / regime / layout), applied next tick
        internal volatile bool PendingFreeze;      // set when a window closed stable, applied next tick
        internal volatile bool PendingRestart;     // layout no longer matches the measurement
        /// <summary>The next frozen mining call is made whatever the tick (catches up passes from before the freeze / load).</summary>
        internal bool MinerCatchUp = true;
        int configSerialSeen = int.MinValue;
        int techAtFreeze;
        int[] ptsAtFreeze;          // ItemPoints per matrix kind of the tech current at freeze time
        int noTechRun;              // consecutive ticks with no tech being researched while frozen
        /// <summary>Frozen: the labs were matrix-limited in the measured windows (hash follows the tech's points per matrix).</summary>
        public bool MatrixLimited;
        public int QuickTried, QuickFailed;
        /// <summary>Per pool key: Bank wakes in a row followed by a quick refreeze with unchanged rates; above 2 the pool is blocked.</summary>
        public readonly Dictionary<long, int> BankRefreezeRun = new Dictionary<long, int>();
        long bankWakePool = -1, pendingBankPool = -1;
        public const int BlockAfterRefreezes = 3;

        public HashSet<long> BlockedPools()
        {
            var h = new HashSet<long>();
            foreach (var kv in BankRefreezeRun) if (kv.Value >= BlockAfterRefreezes) h.Add(kv.Key);
            return h;
        }

        /// <summary>FreezeRead: "pool blocked, not waking" with item and direction, ticks it would have woken.</summary>
        public string BlockedPoolsText()
        {
            var c = Core;
            var parts = new List<string>();
            foreach (var kv in BankRefreezeRun)
            {
                if (kv.Value < BlockAfterRefreezes) continue;
                long ticks = 0;
                if (c?.PoolSlots != null && c.PoolBlocked != null) for (int p = 0; p < c.PoolSlots.Length; p++) if (c.PoolKey(p) == kv.Key) ticks = c.PoolBlockedTicks[p];
                parts.Add($"item {kv.Key / 2} {(kv.Key % 2 == 1 ? "out" : "in")} ({kv.Value} refreezes, {ticks} ticks over half its cap)");
            }
            return string.Join("; ", parts.ToArray());
        }
        public string LastQuickFail = "";
        long baseSigAtFreeze, researchSigAtFreeze, miningSigAtFreeze;
        bool miningSensitive;
        /// <summary>The last few wakes with what caused them (newest last).</summary>
        public readonly List<WakeDetail> LastWakes = new List<WakeDetail>();
        public const int WakeHistory = 5;
        internal volatile WakeDetail PendingDetail;
        int sigEntity, sigPrebuild;
        long sigStations;
        int buildingsEntity = int.MinValue;
        bool hasExcludedBuildings;
        /// <summary>The factory has ray receivers (only frozen when FreezeRayReceivers is on).</summary>
        public bool HasReceivers;
        long receiverSigAtFreeze;
        /// <summary>Set by the layout postfixes (FreezeLayoutPatch): a building / prebuild / station slot changed on this planet.</summary>
        internal volatile string LayoutChanged;
        /// <summary>Restored from a state file: ticks to simulate for real before the frozen replay starts (power satisfaction).</summary>
        public int PowerWarmup;
        /// <summary>Frozen state restored from a state file after a load.</summary>
        public int RestoredFromFile;
        bool lastFailBuildings, lastFailCombat;

        /// <summary>The checks done every 60 ticks run on ticks where (gameTick + index) % 60 == 0.</summary>
        public const int SignaturePeriod = 60;

        // ------------------------------------------------------------------ mode decision (main thread, start of tick)

        internal void DecideMode(long time, bool isLocal)
        {
            bool configChanged = configSerialSeen != FreezeManager.ConfigSerial;
            configSerialSeen = FreezeManager.ConfigSerial;
            if (configChanged) buildingsEntity = int.MinValue;   // FreezeRayReceivers may have changed
            bool sigDue = (time + Index) % SignaturePeriod == 0;
            bool cand = IsCandidate(isLocal, sigDue || configChanged, time);
            string wakeRequest = FreezeManager.TakeWakeRequest(factory.planetId);   // 1.0.2: e.g. a jammed belt was cleared

            switch (Mode)
            {
                case FactoryMode.Normal:
                    if (cand) StartMeasuring(time);
                    break;

                case FactoryMode.Measuring:
                    if (!cand) { ToNormal(time); break; }
                    if (sigDue) Boxes?.PayOwed();   // 1.4.0: slow measuring: what the skipped ticks would have moved
                    if (configChanged) { WindowMult = 1; SlowPeriod = 0; UnstableFails = 0; }
                    if (LayoutChanged != null) { LayoutChanged = null; PendingRestart = true; }
                    if (configChanged || PendingRestart || wakeRequest != null) { MeasureRestarts++; StartMeasuring(time); break; }
                    if (PendingFreeze)
                    {
                        PendingFreeze = false;
                        if (SignatureChanged()) { MeasureRestarts++; StartMeasuring(time); }
                        else DoFreeze(time);
                        break;
                    }
                    if (sigDue && SignatureChanged()) { MeasureRestarts++; StartMeasuring(time); }
                    break;

                case FactoryMode.Frozen:
                case FactoryMode.Shadow:
                    if (!cand)
                    {
                        Wake(isLocal ? WakeReason.Local : lastFailCombat ? WakeReason.Combat : lastFailBuildings ? WakeReason.Layout : WakeReason.Config, time, toNormal: true,
                            new WakeDetail { Note = isLocal ? "local planet" : lastFailCombat ? NotCandidateReason : lastFailBuildings ? "ejector / silo / ray receiver built" : "no longer a candidate" });
                        break;
                    }
                    if (sigDue) BoxFrozenStep(time);   // 1.4.0
                    WakeReason? r = null;
                    int pending = Mode == FactoryMode.Shadow ? -1 : PendingWake;
                    string note = "";
                    string layoutNow = LayoutChanged;
                    LayoutChanged = null;
                    if (wakeRequest != null) { r = WakeReason.Layout; note = wakeRequest; pending = -1; }   // first: never a quick refreeze on the old rates
                    else if (configChanged) r = WakeReason.Config;
                    else if (pending >= 0) r = (WakeReason)pending;
                    // a removal / build / slot change on this planet: wake at the next tick start, not at the 60-tick check
                    else if (layoutNow != null) { r = WakeReason.Layout; note = layoutNow; }
                    // tech: only what the factory simulation reads (see FreezeManager.UpdateHistorySignature)
                    else if (FreezeManager.BaseSig != baseSigAtFreeze) { r = WakeReason.Tech; note = "sorter stack / station piler level changed"; }
                    else if (Core.MeasuredHash > 0 && TechWake(out string tnote)) { r = WakeReason.Tech; note = tnote; }
                    else if (Core.MeasuredHash > 0 && !MatrixLimited && FreezeManager.ResearchSig != researchSigAtFreeze) { r = WakeReason.Tech; note = "research speed changed (labs speed-limited)"; }
                    else if (miningSensitive && FreezeManager.MiningSig != miningSigAtFreeze) { r = WakeReason.Tech; note = "mining speed / cost changed"; }
                    else if (HasReceivers && FreezeManager.ReceiverSig != receiverSigAtFreeze) { r = WakeReason.Tech; note = "ray receiver tech (solar energy loss / ion layer) changed"; }
                    // 1.2.0: launchers: the star's swarm orbits / sphere layers changed, or the sphere has something to build again
                    else if (sigDue && LauncherChanged(out string lnote)) { r = WakeReason.Dyson; note = lnote; }
                    else if (time - ModeSince >= MaxTicksDeadline(Core.Opt.MaxTicks * (long)MaxTicksMult)) r = WakeReason.MaxTicks;
                    else if (sigDue && SignatureChanged()) { r = WakeReason.Layout; note = lastSigEjectors ? "ejector orbit setting changed" : "entity / prebuild / station signature changed"; }
                    else if (boxWake != null && time - ModeSince >= Core.Opt.BoxWakeMinTicks) { r = WakeReason.Box; note = boxWake; }
                    if (r.HasValue)
                    {
                        var d = pending >= 0 && !configChanged ? PendingDetail : null;
                        Wake(r.Value, time, toNormal: false, d ?? new WakeDetail { Note = note });
                    }
                    break;
            }
        }

        /// <summary>
        /// FreezeMaxTicks plus a per-factory offset spread evenly over one FreezeMaxTicks (by factory index), so that the
        /// periodic re-measures of factories frozen on the same tick come one at a time.
        /// </summary>
        public long MaxTicksDeadline(long maxTicks)
        {
            int n = Math.Max(1, MainManager.Factories.Count);
            return maxTicks + maxTicks * (Index % n) / n;
        }

        /// <summary>1.3.2: x MaxTicks until the next periodic re-measure (doubles after each confirming quick refreeze, up to MaxTicksBackoff).</summary>
        public int MaxTicksMult = 1;
        /// <summary>1.3.2: freezes by the noisy rule (diagnostics).</summary>
        public int NoisyFreezes;
        WakeReason lastWakeReason = WakeReason.Config;

        /// <summary>
        /// Current tech vs the tech at freeze, for a factory with research hash. Matrix-limited labs: hash = matrix points
        /// consumed / points per hash of the current tech, so a new tech with the same matrix kinds and proportional
        /// ItemPoints changes nothing on the stations: no wake (the frozen hash is converted each tick). A different kind
        /// set or point pattern changes the matrix flows: wake. Speed-limited labs: wake on every change (as before).
        /// No tech at all: no hash; wake only if that lasts FreezeRegimeTicks (AutoQueueTech refills the queue).
        /// </summary>
        bool TechWake(out string note)
        {
            note = "";
            int cur = CurrentTech();
            if (cur == techAtFreeze) { noTechRun = 0; return false; }
            if (cur == 0)
            {
                if (++noTechRun < Core.Opt.RegimeTicks) return false;
                note = $"no tech researched for {noTechRun} ticks";
                return true;
            }
            noTechRun = 0;
            if (!MatrixLimited) { note = $"current tech {techAtFreeze} -> {cur} (labs speed-limited)"; return true; }
            if (!FreezeManager.SamePattern(ptsAtFreeze, FreezeManager.CurrentPts)) { note = $"current tech {techAtFreeze} -> {cur}: matrix kinds / point pattern differ"; return true; }
            return false;
        }

        /// <summary>Research labs of the factory and whether the measured hash is below what techSpeed would give (matrix-limited).</summary>
        static bool IsMatrixLimited(PlanetFactory f, double hashPerTick)
        {
            var fs = f.factorySystem;
            if (fs?.labPool == null) return false;
            int labs = 0;
            for (int i = 1; i < fs.labCursor; i++) if (fs.labPool[i].id == i && fs.labPool[i].researchMode) labs++;
            double speedLimited = labs * (double)(GameMain.history?.techSpeed ?? 0);   // hash a tick at full power without proliferator
            return labs > 0 && hashPerTick < 0.9 * speedLimited;
        }

        /// <summary>FreezeMode switched Off (or the manager is dropped): back to upstream behaviour.</summary>
        internal void LeaveFreezeForOff(long time)
        {
            if (Mode == FactoryMode.Frozen || Mode == FactoryMode.Shadow) Wake(WakeReason.Config, time, toNormal: true, new WakeDetail { Note = "FreezeMode Off" });
            else if (Mode == FactoryMode.Measuring) ToNormal(time);
        }

        static int CurrentTech() => GameMain.history?.currentTech ?? 0;

        /// <summary>Why the factory is not a freeze candidate (empty = it is).</summary>
        public string NotCandidateReason = "";

        bool IsCandidate(bool isLocal, bool recheckBuildings, long time = 0)
        {
            bool ok = IsCandidateCore(isLocal, recheckBuildings, time);
            if (ok) NotCandidateReason = "";
            return ok;
        }

        bool IsCandidateCore(bool isLocal, bool recheckBuildings, long time)
        {
            lastFailBuildings = false;
            lastFailCombat = false;
            if (isLocal) { NotCandidateReason = "local planet"; return false; }
            if (factory?.planet == null || factory.transport == null) { NotCandidateReason = "no factory data"; return false; }
            if (factory.planet.type == EPlanetType.Gas) { NotCandidateReason = "gas giant"; return false; } // orbital collectors register statistics in the transport step
            if (FreezeManager.Mode == FreezeMode.Listed && !FreezeManager.Planets.Contains(factory.planetId)) { NotCandidateReason = "not in FreezePlanets"; return false; }
            if (FreezeManager.IsExcluded(factory.planet)) { NotCandidateReason = "in FreezeExcludePlanets"; return false; }   // 1.3.3
            // 1.3.2: Dark Fog on the ground / a fight on the planet: the whole ground combat runs only for awake factories
            string combat = FreezeCombat.Blocker(factory, time);
            if (combat != null) { lastFailCombat = true; NotCandidateReason = combat; return false; }
            if (buildingsEntity == int.MinValue || (recheckBuildings && factory.entityCount != buildingsEntity)) RecheckBuildings();
            if (hasExcludedBuildings)
            {
                lastFailBuildings = true;
                NotCandidateReason = launcherBlock ?? (HasReceivers && !FreezeManager.Options.RayReceivers ? "ray receivers (FreezeRayReceivers off) or ejector / silo" : "EM-rail ejector / vertical launching silo");
                return false;
            }
            return true;
        }

        /// <summary>EM-rail ejectors, vertical launching silos (unless FreezeLaunchers) and ray receivers (unless FreezeRayReceivers) keep a factory Normal.</summary>
        void RecheckBuildings()
        {
            buildingsEntity = factory.entityCount;
            var o = FreezeManager.Options;
            hasExcludedBuildings = HasExcludedBuildings(factory, o.RayReceivers, o.Launchers, out HasReceivers, out HasEjectors, out HasSilos);
            launcherBlock = null;
            if (hasExcludedBuildings && o.Launchers && (HasEjectors || HasSilos))
            {
                if (LaunchHooks.ReplayBroken != null) launcherBlock = "launch replay failed: " + LaunchHooks.ReplayBroken;
                else if (HasEjectors && !LaunchHooks.EjectorHooked) launcherBlock = "EM-rail ejector: launch hook not installed (another mod changes EjectorComponent.InternalUpdate)";
                else if (HasSilos && !LaunchHooks.SiloHooked) launcherBlock = "vertical launching silo: launch hook not installed";
            }
        }

        public static bool HasExcludedBuildings(PlanetFactory f) => HasExcludedBuildings(f, false, out _);

        /// <summary>EM-rail ejectors and silos always exclude; ray receivers unless <paramref name="allowReceivers"/>.</summary>
        public static bool HasExcludedBuildings(PlanetFactory f, bool allowReceivers, out bool hasReceivers) => HasExcludedBuildings(f, allowReceivers, false, out hasReceivers, out _, out _);

        /// <summary>
        /// 1.2.0: ejectors / silos exclude unless <paramref name="allowLaunchers"/> and their launch hook is in place (and the
        /// replay never failed). An excluding launcher returns before the receivers are looked at (as before: hasReceivers false).
        /// </summary>
        public static bool HasExcludedBuildings(PlanetFactory f, bool allowReceivers, bool allowLaunchers, out bool hasReceivers, out bool hasEjectors, out bool hasSilos)
        {
            hasReceivers = false; hasEjectors = false; hasSilos = false;
            var fs = f.factorySystem;
            if (fs != null)
            {
                for (int i = 1; i < fs.ejectorCursor; i++) if (fs.ejectorPool[i].id == i) { hasEjectors = true; break; }
                for (int i = 1; i < fs.siloCursor; i++) if (fs.siloPool[i].id == i) { hasSilos = true; break; }
                bool launchersOk = allowLaunchers && LaunchHooks.ReplayBroken == null;
                if (hasEjectors && !(launchersOk && LaunchHooks.EjectorHooked)) return true;
                if (hasSilos && !(launchersOk && LaunchHooks.SiloHooked)) return true;
            }
            var ps = f.powerSystem;
            if (ps != null && ps.genPool != null)
            {
                for (int i = 1; i < ps.genCursor; i++) if (ps.genPool[i].id == i && ps.genPool[i].gamma) { hasReceivers = true; break; }
            }
            return hasReceivers && !allowReceivers;
        }

        /// <summary>Request of the receivers captured at the start of task 1301 (before EnergyCap_Gamma scales capacityCurrentTick by the response).</summary>
        public long MeasuredReceiverReq = -1;
        /// <summary>The last captured request (what an idle tick of slow measuring replays).</summary>
        public long LastReceiverReq = -1;
        /// <summary>
        /// The sphere's response and generation at the start of task 1301, where the receivers read them (energyRespCoef is
        /// computed live from the request summed so far; at the statistics step idle planets' replays may or may not be in).
        /// </summary>
        public double RespAt1301 = -1, GenAt1301;
        public long RespTick = -1;

        bool SphereNow(DysonSphere sph, out double coef, out double gen)
        {
            if (RespTick == GameMain.gameTick && RespAt1301 >= 0) { coef = RespAt1301; gen = GenAt1301; return true; }
            if (sph == null) { coef = 0; gen = 0; return false; }
            coef = sph.energyRespCoef; gen = sph.energyGenCurrentTick; return true;
        }
        long[] measEmptyRun;

        /// <summary>
        /// The request of this factory's ray receivers this tick, as GameLogic._power_gen_gamma_parallel adds it to the sphere.
        /// Valid only between task 1201 and 1301: PowerSystem.GameTick (1301) multiplies capacityCurrentTick by the response
        /// (PowerGeneratorComponent.EnergyCap_Gamma), so read later it gives request x response (the 0.7.8.2 bug):
        /// sum of capacityCurrentTick / EtaCurrent_Gamma(1 - solarEnergyLossRate) (PowerGeneratorComponent.EnergyCap_Gamma_Req).
        /// </summary>
        public long ReceiverRequest()
        {
            var ps = factory.powerSystem;
            if (ps?.genPool == null) return 0;
            float eta = 1f - (GameMain.history?.solarEnergyLossRate ?? 0f);
            long sum = 0;
            for (int i = 1; i < ps.genCursor; i++)
            {
                ref var g = ref ps.genPool[i];
                if (g.id != i || !g.gamma) continue;
                sum += (long)((double)g.capacityCurrentTick / (double)g.EtaCurrent_Gamma(eta) + 0.49999999);
            }
            return sum;
        }

        DysonSphere SafeSphere()
        {
            try { return factory.dysonSphere; } catch { return null; }
        }

        /// <summary>Frozen receivers: the window-averaged energy request goes to the sphere every tick, at frame begin (task 1001:
        /// after DysonSphere.BeforeGameTick cleared it at 801, before the receivers' power phase reads energyRespCoef at 1301).</summary>
        internal void AddFrozenDysonRequest()
        {
            var core = Core;
            if (core == null || core.NumDysonReq == 0) return;
            var sph = SafeSphere();
            if (sph == null) return;
            long q = FreezeCore.Carry(ref core.AccDysonReq, core.NumDysonReq, core.Den);
            sph.energyReqCurrentTick += q;
        }

        /// <summary>Frozen receivers (every 60 ticks): the sphere's response ratio or (below 1) its generation moved by more than DysonTol.</summary>
        internal void FrozenDysonCheck(long time)
        {
            var core = Core;
            if (!HasReceivers || core == null || core.DysonSamples == 0 || (time + Index) % SignaturePeriod != 0 || PendingWake >= 0) return;
            var sph = SafeSphere();
            if (sph == null) return;
            SphereNow(sph, out double coef, out double gen);
            double tol = core.Opt.DysonTol;
            bool coefMoved = Math.Abs(coef - core.AvgDysonCoef) > tol * Math.Max(core.AvgDysonCoef, 0.01);
            bool genMoved = core.AvgDysonCoef < 0.999 && core.AvgDysonGen > 0 && Math.Abs(gen / core.AvgDysonGen - 1) > tol;
            if (coefMoved || genMoved)
            {
                PendingDetail = new WakeDetail { Note = $"sphere response {coef:0.####} (frozen at {core.AvgDysonCoef:0.####}), generation {gen:0} (frozen at {core.AvgDysonGen:0})" };
                PendingWake = (int)WakeReason.Dyson;
            }
        }

        // ------------------------------------------------------------------ state file (FreezeState.cs)

        internal void WriteState(System.IO.BinaryWriter w, long tick)
        {
            w.Write(factory.planetId); w.Write(sigEntity); w.Write(sigPrebuild); w.Write(sigStations);
            w.Write(baseSigAtFreeze); w.Write(researchSigAtFreeze); w.Write(miningSigAtFreeze); w.Write(receiverSigAtFreeze);
            w.Write(miningSensitive); w.Write(HasReceivers); w.Write(techAtFreeze);
            w.Write(ptsAtFreeze?.Length ?? -1); if (ptsAtFreeze != null) foreach (int v in ptsAtFreeze) w.Write(v);
            w.Write(MatrixLimited); w.Write(tick - ModeSince); w.Write(noTechRun);
            w.Write(Freezes); w.Write(QuickFreezes); w.Write(WindowMult);
            Core.WriteFrozen(w);
            w.Write(BankRefreezeRun.Count);
            foreach (var kv in BankRefreezeRun) { w.Write(kv.Key); w.Write(kv.Value); }
            // 1.2.0 (state version 10): launchers
            w.Write(HasEjectors); w.Write(HasSilos); w.Write(sigEjectors); w.Write(orbitSigAtFreeze); w.Write(layerSigAtFreeze); w.Write(targetsAtFreeze); w.Write(rocketIndex);
            w.Write(Boxes?.Pending(tick) ?? 0L);   // 1.4.0 (version 11)
        }

        /// <summary>Restores a frozen state written by <see cref="WriteState"/> if everything it was frozen under still holds.</summary>
        internal bool TryRestore(byte[] blob, long time, long tickShift, out string why)
        {
            why = "";
            try
            {
                if (Mode != FactoryMode.Normal || Core != null) { why = "not fresh"; return false; }
                var r = new System.IO.BinaryReader(new System.IO.MemoryStream(blob));
                int planetId = r.ReadInt32(); int ent = r.ReadInt32(); int pre = r.ReadInt32(); long st = r.ReadInt64();
                long bs = r.ReadInt64(), rs = r.ReadInt64(), ms = r.ReadInt64(), recs = r.ReadInt64();
                bool minSens = r.ReadBoolean(), hasRec = r.ReadBoolean(); int tech = r.ReadInt32();
                int np = r.ReadInt32();
                if (np < -1 || np > 64) throw new System.IO.InvalidDataException("points");
                int[] pts = null; if (np >= 0) { pts = new int[np]; for (int i = 0; i < np; i++) pts[i] = r.ReadInt32(); }
                bool matrixLimited = r.ReadBoolean(); long frozenFor = r.ReadInt64(); int noTech = r.ReadInt32();
                int freezes = r.ReadInt32(), quick = r.ReadInt32(), mult = r.ReadInt32();
                var core = FreezeCore.ReadFrozen(r, FreezeManager.Options);
                int nb = r.ReadInt32();
                if (nb < 0 || nb > 10000) throw new System.IO.InvalidDataException("bank refreeze runs");
                var runs = new Dictionary<long, int>();
                for (int i = 0; i < nb; i++) { long k = r.ReadInt64(); runs[k] = r.ReadInt32(); }
                bool hasEj = r.ReadBoolean(), hasSi = r.ReadBoolean(); long sigEj = r.ReadInt64(), orbSig = r.ReadInt64(), laySig = r.ReadInt64(); bool targets = r.ReadBoolean(); int rIdx = r.ReadInt32();
                long boxPending = core.FileVersion >= 11 ? r.ReadInt64() : 0;
                if (planetId != factory.planetId) { why = "other planet"; return false; }
                if (factory.entityCount != ent || factory.prebuildCount != pre) { why = $"entities {factory.entityCount}/{ent}, prebuilds {factory.prebuildCount}/{pre}"; return false; }
                if (StationSignature(factory.transport) != st) { why = "station signature"; return false; }
                if (!FreezeCore.SameLayout(core.Layout, BuildLayout(), out string lw)) { why = "layout: " + lw; return false; }
                // the same conditions as the Tech wake in DecideMode: research speed matters only to a factory with research hash whose
                // labs are speed-limited (0.9.1 rejected every factory after any research-speed level-up since it froze)
                if (FreezeManager.BaseSig != bs) { why = "history signature (sorter stack / piler)"; return false; }
                if (core.MeasuredHash > 0 && !matrixLimited && FreezeManager.ResearchSig != rs) { why = "history signature (research speed, labs speed-limited)"; return false; }
                if (minSens && FreezeManager.MiningSig != ms) { why = "mining signature"; return false; }
                if (hasRec && FreezeManager.ReceiverSig != recs) { why = "receiver signature"; return false; }
                bool isLocal = GameMain.localPlanet?.factory == factory;
                if (!IsCandidate(isLocal, true)) { why = "not a candidate"; return false; }
                if (hasRec != HasReceivers) { why = "receivers"; return false; }
                if (hasEj != HasEjectors || hasSi != HasSilos) { why = "ejectors / silos"; return false; }
                if (LauncherFactory)
                {   // the swarm / sphere / ejector settings it was frozen under (a change would have woken it)
                    var sph = SafeSphere();
                    if (HasEjectors && EjectorSignature(factory) != sigEj) { why = "ejector orbit settings"; return false; }
                    if (HasEjectors && OrbitSignature(sph?.swarm) != orbSig) { why = "swarm orbits"; return false; }
                    if (HasSilos && LayerSignature(sph) != laySig) { why = "sphere layers"; return false; }
                    if (HasSilos && core.NumRockets == 0 && !targets && HasRocketTarget(sph)) { why = "sphere has something to build again"; return false; }
                }
                // 0.9.3: a low-flow freeze written by 0.9.2 may be a one-way transient replayed as a flow: restore it only
                // if its windows are steady (the same balance test the low-flow rule now needs); others: diagnostic only
                core.MinedItems = minedSeen;
                if (!core.WindowsBalanced(core.Recent, out string bwhy) && (core.LowFlowFreeze || core.Opt.BalanceGate))
                { why = (core.LowFlowFreeze ? "low-flow freeze" : "freeze") + " not steady: " + bwhy; return false; }
                var boxes = FreezeManager.Options.Boxes ? BoxSet.Create(factory) : null;
                if (boxes != null && core.FileVersion < 11) { why = "written before boxes were measured"; return false; }
                Core = core;
                Boxes = boxes; boxWake = null; boxWakeKey = 0; boxWakeRun.Clear();
                Boxes?.StartFrozen(core, time - boxPending, restored: true);
                Mode = FactoryMode.Frozen;
                ModeSince = time - 1 - frozenFor;
                baseSigAtFreeze = bs; researchSigAtFreeze = rs; miningSigAtFreeze = ms; receiverSigAtFreeze = recs;
                miningSensitive = minSens; techAtFreeze = tech; ptsAtFreeze = pts; MatrixLimited = matrixLimited; noTechRun = noTech;
                Freezes = freezes; QuickFreezes = quick; WindowMult = mult;
                BankRefreezeRun.Clear(); foreach (var kv in runs) BankRefreezeRun[kv.Key] = kv.Value;
                Core.BlockedPoolKeys = BlockedPools();
                TakeSignature();
                orbitSigAtFreeze = orbSig; layerSigAtFreeze = laySig; targetsAtFreeze = targets; rocketIndex = rIdx;
                configSerialSeen = FreezeManager.ConfigSerial;
                PendingWake = -1; PendingFreeze = false; PendingRestart = false; PendingDetail = null;
                EnsureStationDataPoolSize(factory.transport.stationCursor);
                RestoredFromFile++;
                PowerWarmup = 1;
                MinerCatchUp = true;
                return true;
            }
            catch (Exception e)
            {
                why = "unreadable: " + e.Message;
                return false;
            }
        }

        void StartMeasuring(long time)
        {
            SettleBoxes(time);
            Boxes = FreezeManager.Options.Boxes ? BoxSet.Create(factory) : null;   // 1.4.0
            Core = new FreezeCore(BuildLayout(), FreezeManager.Options, WindowMult);
            Core.MinedItems = minedSeen;
            measEmptyRun = new long[Core.Layout.SlotCount];
            StopShadows();
            Mode = FactoryMode.Measuring;
            ModeSince = time;
            PendingFreeze = false;
            PendingRestart = false;
            PendingWake = -1;
            FreezeManager.TakeMined(factory.index, null);   // forget what PlanetMiner mined before this window
            ResetLaunchCounters();                          // 1.2.0: launches before this window
            // 1.1.0: UnstableAfter = 0 -> every measurement runs 1 tick in N from its first window (user 2026-12-03:
            // "测量的这个阶段最好也变成平均数"); the measured rates are the sample-and-hold replay's, as with slow measuring
            if (Core.Opt.UnstableAfter == 0 && SlowPeriod <= 1 && SlowPeriodSetting(Core.Opt) > 1) SlowPeriod = SlowPeriodSetting(Core.Opt);
            TakeSignature();
            EnsureStationDataPoolSize(factory.transport.stationCursor);
        }

        void ToNormal(long time)
        {
            SettleBoxes(time);
            Boxes = null;
            StopShadows();
            SlowPeriod = 0; UnstableFails = 0;
            Mode = FactoryMode.Normal;
            ModeSince = time;
            Core = null;
            PendingFreeze = false;
            PendingRestart = false;
            PendingWake = -1;
        }

        void DoFreeze(long time)
        {
            SettleBoxes(time);
            SlowPeriod = 0; UnstableFails = 0;
            int[] items = new int[1];
            var pool = GameMain.data?.statistics?.production?.factoryStatPool;
            if (pool != null && Index < pool.Length && pool[Index] != null)
            {
                var st = pool[Index];
                items = new int[Math.Max(1, st.productCursor)];
                for (int i = 1; i < st.productCursor; i++) items[i] = st.productPool[i]?.itemId ?? 0;
            }
            Core.Freeze(items);
            MinerCatchUp = true;
            if (Core.QuickFrozen) QuickFreezes++;
            if (Core.NoisyFreeze) NoisyFreezes++;
            // 1.3.2: MaxTicks backoff: the periodic re-measure confirmed the rates -> wait twice as long next time
            if (!Core.QuickFrozen) MaxTicksMult = 1;
            else if (lastWakeReason == WakeReason.MaxTicks) MaxTicksMult = Math.Min(MaxTicksMult * 2, Math.Max(1, Core.Opt.MaxTicksBackoff));
            if (bankWakePool >= 0)
            {   // the pool's Bank wake re-measured to the same rates (quick refreeze) or not
                BankRefreezeRun.TryGetValue(bankWakePool, out int run);
                BankRefreezeRun[bankWakePool] = Core.QuickFrozen ? run + 1 : 0;
                bankWakePool = -1;
            }
            Core.BlockedPoolKeys = BlockedPools();
            Mode = FactoryMode.Frozen;
            if (FreezeManager.Shadow) { Mode = FactoryMode.Shadow; StartShadows(); }   // simulated for real, the model runs alongside
            ModeSince = time;
            boxWake = null; boxWakeKey = 0;
            if (Mode == FactoryMode.Shadow) Boxes = null;   // simulated for real
            else Boxes?.StartFrozen(Core, time);
            Freezes++;
            techAtFreeze = CurrentTech();
            ptsAtFreeze = FreezeManager.CurrentPts;
            receiverSigAtFreeze = FreezeManager.ReceiverSig;
            noTechRun = 0;
            MatrixLimited = Core.MeasuredHash > 0 && FreezeManager.CurrentRefPts > 0
                && IsMatrixLimited(factory, (double)Core.MeasuredHash / Core.Den / FreezeManager.CurrentRefPts);
            baseSigAtFreeze = FreezeManager.BaseSig;
            researchSigAtFreeze = FreezeManager.ResearchSig;
            miningSigAtFreeze = FreezeManager.MiningSig;
            miningSensitive = IsMiningSensitive(factory);
            TakeLauncherFreezeState();   // 1.2.0
            if (Core.HasLaunches) Log.Info($"PlanetFreeze: {factory.planetId} frozen with launches: {Core.LaunchText()}");
            PendingWake = -1;
            PendingDetail = null;
        }

        /// <summary>
        /// Mining speed / cost matter only where they change the MEASURED flow: vanilla miner components (mining machines,
        /// advanced mining machines = vein-collector stations, oil extractors, water pumps). PlanetMiner is not part of the
        /// measured flow (it mines in the transport window, and frozen planets are mined live with the current values).
        /// </summary>
        public static bool IsMiningSensitive(PlanetFactory f)
        {
            var fs = f.factorySystem;
            if (fs != null) for (int i = 1; i < fs.minerCursor; i++) if (fs.minerPool[i].id == i) return true;
            return false;
        }

        /// <summary>Slow measuring: period (> 1) at which this Measuring factory is simulated, 0 = every tick.</summary>
        public int SlowPeriod;
        /// <summary>Failed comparisons in a row since this factory started measuring (survives window growth).</summary>
        public int UnstableFails;

        /// <summary>The slow-measuring period: UpdatePeriod if it is > 1 (upstream's schedule and scaled timei), else UnstableN.</summary>
        public static int SlowPeriodSetting(FreezeOptions o) => MainManager.UpdatePeriod > 1 ? MainManager.UpdatePeriod : o.UnstableN;

        /// <summary>Adaptive window: multiplier of this factory's window (doubles after GrowAfter failed comparisons).</summary>
        public int WindowMult = 1;

        void Wake(WakeReason reason, long time, bool toNormal, WakeDetail detail = null)
        {
            SettleBoxes(time);   // 1.4.0: the averaged flow up to now
            NoteBoxWake(reason);
            Boxes = null;
            Wakes[(int)reason]++;
            LastWake = reason + " @" + time;
            lastWakeReason = reason;
            detail = detail ?? new WakeDetail();
            detail.Reason = reason;
            detail.Tick = time;
            LastWakes.Add(detail);
            if (LastWakes.Count > WakeHistory) LastWakes.RemoveAt(0);
            PendingDetail = null;
            SlowPeriod = 0; UnstableFails = 0;
            ClearStationDeltas(); // nothing stale may be replayed if the factory goes back to upstream's idle replay
            var old = Core;
            bool wasFrozen = (Mode == FactoryMode.Frozen || Mode == FactoryMode.Shadow) && old?.NumCount != null;
            // 1.3.2: a wake that may end in a quick refreeze re-measures with the window length the factory was frozen on
            // (SetQuickRef needs the same length: a factory frozen on grown windows could never quick-refreeze and re-measured
            // from 3600-tick windows up at every MaxTicks); anything else starts again at W
            bool quickReason = wasFrozen && !toNormal && (reason == WakeReason.Tech || reason == WakeReason.MaxTicks || reason == WakeReason.Config || reason == WakeReason.Bank);
            WindowMult = quickReason ? Math.Max(1, Math.Min(old.WindowMult, FreezeManager.Options.MaxWindowMult)) : 1;
            if (wasFrozen && old.HasLaunches) Log.Info($"PlanetFreeze: {factory.planetId} (launches) woke: {detail}; replayed so far sails {SailsReplayed}, rockets {RocketsReplayed}");   // 1.2.0
            bankWakePool = reason == WakeReason.Bank ? pendingBankPool : -1;
            pendingBankPool = -1;
            if (reason != WakeReason.Bank) BankRefreezeRun.Clear();   // anything else changed: blocked pools get a new chance
            StopShadows();
            if (toNormal) ToNormal(time);
            else
            {
                StartMeasuring(time);
                if (wasFrozen && Core.Opt.QuickRefreeze && (reason == WakeReason.Tech || reason == WakeReason.MaxTicks || reason == WakeReason.Config || bankWakePool >= 0)
                    && Core.SetQuickRef(old, hashExempt: reason == WakeReason.Tech))
                {
                    QuickTried++;
                    // a low-flow (standby) planet re-measures 1 tick in N: it is cheap and mostly idle
                    if (old.LowFlowFreeze && SlowPeriodSetting(Core.Opt) > 1) SlowPeriod = SlowPeriodSetting(Core.Opt);
                }
            }
        }

        // ------------------------------------------------------------------ layout and signature

        SlotLayout BuildLayout()
        {
            var t = factory.transport;
            var ids = new List<int>(); var vein = new List<bool>(); var items = new List<int[]>(); var max = new List<int[]>();
            var inPort = new List<bool>(); var outAt = new List<bool[]>();
            for (int id = 1; id < t.stationCursor; id++)
            {
                var st = t.stationPool[id];
                if (st == null || st.id != id || st.storage == null) continue;
                ids.Add(id);
                vein.Add(st.isVeinCollector);
                var it = new int[st.storage.Length]; var mx = new int[st.storage.Length];
                for (int k = 0; k < it.Length; k++) { it[k] = st.storage[k].itemId; mx[k] = st.storage[k].max; }
                items.Add(it); max.Add(mx);
                bool hasIn = false; var oa = new bool[st.storage.Length];
                if (st.slots != null)
                    foreach (var sd in st.slots)
                    {
                        if (sd.beltId <= 0) continue;
                        if (sd.dir == IODir.Input) hasIn = true;
                        else if (sd.dir == IODir.Output && sd.storageIdx >= 1 && sd.storageIdx - 1 < oa.Length) oa[sd.storageIdx - 1] = true;
                    }
                inPort.Add(hasIn); outAt.Add(oa);
            }
            var l = SlotLayout.Build(ids, vein, items, max);
            l.SetPorts(inPort, outAt);
            return l;
        }

        public static long StationSignature(PlanetTransport t)
        {
            unchecked
            {
                long h = t.stationCursor * 1000003L;
                for (int id = 1; id < t.stationCursor; id++)
                {
                    var st = t.stationPool[id];
                    if (st == null || st.id != id || st.storage == null) { h = h * 31 + 7; continue; }
                    h = h * 31 + id;
                    h = h * 31 + (st.isVeinCollector ? 1 : 0);
                    for (int k = 0; k < st.storage.Length; k++)
                    {
                        h = h * 1000003L + st.storage[k].itemId;
                        h = h * 31 + st.storage[k].max;
                        h = h * 31 + (int)st.storage[k].localLogic * 4 + (int)st.storage[k].remoteLogic;
                    }
                }
                return h;
            }
        }

        void TakeSignature()
        {
            sigEntity = factory.entityCount;
            sigPrebuild = factory.prebuildCount;
            sigStations = StationSignature(factory.transport);
            sigEjectors = HasEjectors && LauncherFactory ? EjectorSignature(factory) : 0;   // 1.2.0: ejector orbit settings are no layout event
        }

        bool lastSigEjectors;

        bool SignatureChanged()
        {
            lastSigEjectors = false;
            if (factory.entityCount != sigEntity || factory.prebuildCount != sigPrebuild || StationSignature(factory.transport) != sigStations) return true;
            if (HasEjectors && LauncherFactory && EjectorSignature(factory) != sigEjectors) { lastSigEjectors = true; return true; }
            return false;
        }

        void ClearStationDeltas()
        {
            if (stationDataPool == null) return;
            foreach (var d in stationDataPool) d?.ClearDelta();
        }

        // ------------------------------------------------------------------ per tick (statistics task, may run on a worker)

        StationComponent[] fzStations;
        StationData[] fzDatas;
        StationComponent[] StationBuffer(int n) => fzStations != null && fzStations.Length == n ? fzStations : (fzStations = new StationComponent[n]);
        StationData[] DataBuffer(int n) => fzDatas != null && fzDatas.Length == n ? fzDatas : (fzDatas = new StationData[n]);

        static bool ExcludedProd(int id) => id == 11901 || id == 11902 || id == 11903;
        static bool ExcludedCons(int id) => id == 1210 || id == 11901;

        /// <summary>Measuring: add this tick's station deltas and statistics registers to the current window.</summary>
        internal void MeasureEnd(FactoryProductionStat stat, bool idle = false)
        {
            var core = Core;
            if (core == null || PendingRestart) return;
            var l = core.Layout;
            var cur = core.Current;
            var t = factory.transport;
            var stations = StationBuffer(l.StationCount);
            var datas = DataBuffer(l.StationCount);
            for (int s = 0; s < l.StationCount; s++)
            {
                int id = l.StationIds[s];
                var st = id < t.stationCursor ? t.stationPool[id] : null;
                var d = stationDataPool != null && id < stationDataPool.Length ? stationDataPool[id] : null;
                if (st == null || st.storage == null || d == null) { PendingRestart = true; return; }
                stations[s] = st; datas[s] = d;
                if (!idle) { cur.Warp[s] += d.deltaWarperCount; if (l.VeinCollector[s]) cur.Mineral[s] += d.MineralCount; }
                else if (st.isVeinCollector && d.MineralCount > 0) cur.Mineral[s] += d.MineralCount;   // as StationData.IdleEnd replays
                else cur.Warp[s] += d.deltaWarperCount;
            }
            for (int s = 0; s < l.SlotCount; s++)
            {
                var st = stations[l.SlotStation[s]];
                var d = datas[l.SlotStation[s]];
                int k = l.StoreIndex[s];
                if (k >= st.storage.Length || k >= d.deltaCount.Length) { PendingRestart = true; return; }
                cur.Count[s] += d.deltaCount[k];
                cur.Inc[s] += d.deltaInc[k];
                if (d.deltaCount[k] > 0) { cur.InCount[s] += d.deltaCount[k]; cur.InInc[s] += d.deltaInc[k]; }
                long cnt = st.storage[k].count;
                cur.Sample(s, cnt);
                if (cnt >= l.Max[s]) cur.FullTicks[s]++;
                if (cnt <= 0) cur.EmptyTicks[s]++;
                if (measEmptyRun != null && s < measEmptyRun.Length)
                {
                    measEmptyRun[s] = cnt <= 0 ? measEmptyRun[s] + 1 : 0;
                    if (measEmptyRun[s] > cur.MaxEmptyRun[s]) cur.MaxEmptyRun[s] = measEmptyRun[s];
                }
            }
            if (stat != null)
            {
                int n = stat.productCursor;
                cur.EnsureStat(n);
                var pool = stat.productPool;
                if (core.StatItemIds == null || core.StatItemIds.Length != n)
                {   // stat index -> item id for the balance test (indices are only appended: rebuilt when the pool grows)
                    var ids = new int[n];
                    for (int i = 1; i < n; i++) ids[i] = pool[i]?.itemId ?? 0;
                    core.StatItemIds = ids;
                }
                int[] pr = stat.productRegister, cr = stat.consumeRegister;
                for (int i = 1; i < n; i++)
                {
                    int id = pool[i].itemId;
                    if (!ExcludedProd(id)) cur.Prod[i] += pr[id];
                    if (!ExcludedCons(id)) cur.Cons[i] += cr[id];
                }
                // PlanetMiner registers its mining itself, also while frozen (live, so it stops when the slots are full):
                // leave it out of the measured average
                if (FreezeManager.TakeMined(factory.index, minedBuf))
                {
                    var ix = stat.productIndices;
                    foreach (var kv in minedBuf)
                    {
                        minedSeen.Add(kv.Key);   // exempt from the balance test (FreezeCore.BalanceExempt)
                        int i = ix != null && kv.Key > 0 && kv.Key < ix.Length ? ix[kv.Key] : 0;
                        if (i > 0 && i < n && !ExcludedProd(kv.Key)) cur.Prod[i] -= kv.Value;
                    }
                    minedBuf.Clear();
                }
                cur.Power[0] += stat.powerGenRegister;
                cur.Power[1] += stat.powerConRegister;
                cur.Power[2] += stat.powerChaRegister;
                cur.Power[3] += stat.powerDisRegister;
                cur.Power[4] += stat.hashRegister * FreezeManager.CurrentRefPts;   // research in matrix points (tech independent)
                cur.Power[5] += stat.powerExpRegister;
            }
            // this tick's request of the receivers: computed from the receivers themselves (as _power_gen_gamma_parallel does),
            // not from upstream's transpiler record, which silently records nothing if that transpiler did not apply
            // slow measuring, idle tick: the game replays the last simulated tick's request (DysonIdleTick); the receivers'
            // capacityCurrentTick then still holds that tick's value x its response, so take the captured request instead
            long req;
            if (!HasReceivers) req = EnergyReqCurrentTick;
            else if (MeasuredReceiverReq >= 0) { req = MeasuredReceiverReq; LastReceiverReq = req; }
            else if (idle) req = LastReceiverReq >= 0 ? LastReceiverReq : EnergyReqCurrentTick;
            else req = ReceiverRequest();
            cur.DysonReq += req;
            MeasuredReceiverReq = -1;
            if (HasReceivers)
            {
                var sph = SafeSphere();
                if (SphereNow(sph, out double rc, out double rg)) { cur.DysonCoefSum += rc; cur.DysonGenSum += rg; cur.DysonSamples++; }
            }
            TakeLaunches(cur);   // 1.2.0: what the ejectors / silos launched this tick (hooks; on idle ticks DysonIdleTick's replay)
            bool closing = core.TickInWindow == core.Window - 1;
            if (Boxes != null) { Boxes.Add(idle); if (closing) Boxes.CloseWindow(cur); }   // 1.4.0
            bool armed = core.QuickRef != null;
            bool ended = core.EndTick();
            if (armed && core.QuickRef == null && core.QuickRefusedWhy != null) { QuickFailed++; LastQuickFail = core.QuickRefusedWhy; }
            if (ended) { PendingFreeze = true; UnstableFails = 0; }
            else if (closing && core.Recent.Count >= core.Opt.StableWindows)
            {
                bool restart = false;
                if (++UnstableFails >= core.Opt.UnstableAfter && SlowPeriod == 0 && SlowPeriodSetting(core.Opt) > 1)
                {
                    SlowPeriod = SlowPeriodSetting(core.Opt);   // keeps failing: simulate it 1 tick in N, still measure every tick
                    restart = true;
                }
                if (core.FailStreak >= core.Opt.GrowAfter && WindowMult * 2 <= core.Opt.MaxWindowMult)
                {
                    WindowMult *= 2;          // longer windows average bursts out
                    restart = true;
                }
                if (restart) PendingRestart = true;   // one restart for both
            }
        }

        long[] fzCounts;
        readonly Dictionary<int, long> minedBuf = new Dictionary<int, long>();
        /// <summary>Items our PlanetMiner fork ever reported mined in this factory (balance test exemption).</summary>
        readonly HashSet<int> minedSeen = new HashSet<int>();

        /// <summary>
        /// Frozen: every slot gets the averaged change (exact carry), throttled by back-pressure (FreezeCore.ComputeThrottle)
        /// and clamped so the freeze never moves a slot out of [0, max] (a slot already outside stays where it is or moves
        /// back in: an output at or above max is blocked, an input at or below 0 is starved); then regime / throttle tests.
        /// </summary>
        long[] fzInc, fzApplied, fzAppliedInc;

        /// <summary>
        /// Frozen: every slot gets the averaged change through FreezeCore.Step (model FreezeModel), clamped to [0, max]; a slot
        /// already outside stays or moves back in. Fast path: only slots with a flow are moved; low / high slots are checked.
        /// </summary>
        internal void FrozenEnd()
        {
            var core = Core;
            if (core == null || core.NumCount == null) return;
            bool slow = FreezeManager.SlowPath;
            if (core.ActiveSlots == null) core.BuildActiveSlots();
            var l = core.Layout;
            var t = factory.transport;
            var stations = StationBuffer(l.StationCount);
            for (int s = 0; s < l.StationCount; s++)
            {
                int id = l.StationIds[s];
                var st = id < t.stationCursor ? t.stationPool[id] : null;
                if (st == null || st.storage == null) { if (PendingWake < 0) { PendingDetail = new WakeDetail { StationId = id, Note = "station gone" }; PendingWake = (int)WakeReason.Layout; } return; }
                stations[s] = st;
                if (slow || core.NumWarp[s] != 0 || core.AccWarp[s] != 0)
                {
                    long qw = FreezeCore.Carry(ref core.AccWarp[s], core.NumWarp[s], core.Den);
                    // 1.0.1: within [0, warperMaxCount] as the game keeps it (a belt feeds warpers only below the max).
                    // Unclamped, a tower whose ships flew less than while measured piled up warpers from nothing
                    // (seen: 64 towers at 51-132 of 50).
                    if (qw > 0) qw = Math.Min(qw, Math.Max(0, st.warperMaxCount - st.warperCount));
                    else if (qw < 0) qw = Math.Max(qw, -Math.Max(0, st.warperCount));
                    if (qw != 0) st.warperCount += (int)qw;
                }
            }
            int n = l.SlotCount;
            if (fzCounts == null || fzCounts.Length != n) { fzCounts = new long[n]; fzInc = new long[n]; fzApplied = new long[n]; fzAppliedInc = new long[n]; }
            for (int s = 0; s < n; s++)
            {
                var st = stations[l.SlotStation[s]];
                int k = l.StoreIndex[s];
                if (k >= st.storage.Length || st.storage[k].itemId != l.ItemId[s])
                {
                    if (PendingWake < 0) { PendingDetail = new WakeDetail { StationId = l.StationIds[l.SlotStation[s]], Slot = k, ItemId = k < st.storage.Length ? st.storage[k].itemId : 0, Note = "slot item was " + l.ItemId[s] }; PendingWake = (int)WakeReason.Layout; }
                    return;
                }
                fzCounts[s] = st.storage[k].count;
                fzInc[s] = st.storage[k].inc;
            }
            var wake = core.Step(fzCounts, fzInc, fzApplied, fzAppliedInc, slow ? null : core.StepSlots, out int ws);
            for (int s = 0; s < n; s++)
            {
                var st = stations[l.SlotStation[s]];
                int k = l.StoreIndex[s];
                if (slow || core.IsActiveSlot[s])
                {
                    st.storage[k].count += (int)fzApplied[s];
                    st.storage[k].inc += (int)fzAppliedInc[s];
                }
                if (st.storage[k].inc < 0) st.storage[k].inc = 0;
            }
            WakeDetail detail = null;
            int w = -1;
            if (wake.HasValue)
            {
                w = (int)wake.Value;
                string note;
                if (wake.Value == WakeReason.Bank && core.Opt.Model == FreezeModel.F)
                    note = $"activity a {core.Adapt:0.###} below {core.Opt.AdaptWakeLow} for {core.AdaptLowRun} ticks (steps down {core.AdaptDownSteps}, up {core.AdaptUpSteps})"
                           + (ws >= 0 ? $"; {(core.EffNum[ws] > 0 ? "output undeliverable" : "input missing")}: bank {core.Bank[ws]} cap {core.Cap[ws]}" : "");
                else if ((core.Opt.Model == FreezeModel.G || core.Opt.Model == FreezeModel.H) && ws >= 0 && core.PoolOf != null && core.PoolOf[ws] >= 0 && wake.Value != WakeReason.Bounds)
                {
                    note = core.PoolText(ws, fzCounts);
                    if (wake.Value == WakeReason.Bank)
                    {
                        int p = core.PoolOutOf[ws] >= 0 && 2 * Math.Abs(core.PoolBank[core.PoolOutOf[ws]]) >= core.PoolCap[core.PoolOutOf[ws]] ? core.PoolOutOf[ws] : core.PoolOf[ws];
                        pendingBankPool = core.PoolKey(p);
                    }
                }
                else if (wake.Value == WakeReason.Bank)
                    note = $"{(core.EffNum[ws] > 0 ? "output undeliverable" : "input missing")}: bank {core.Bank[ws]} at cap {core.Cap[ws]} for {core.BankRun[ws]} ticks";
                else note = $"seen {core.MinSeen[ws]}..{core.MaxSeen[ws]}, slack {core.Slack[ws]}";
                if (wake.Value == WakeReason.Regime && core.RecoverNote != null) { note = core.RecoverNote + "; " + note; core.RecoverNote = null; }   // 1.3.3
                detail = ws >= 0 ? SlotDetail(core, ws, fzCounts[ws] + fzApplied[ws], note) : new WakeDetail { Note = note };
            }
            if (core.ThrottlePersisted(out string why) && w < 0)
            {
                w = (int)WakeReason.Throttle;
                int ts = core.TopSlot;
                why += "; " + core.ThrottleCause();
                detail = ts >= 0 ? SlotDetail(core, ts, fzCounts[ts], why) : new WakeDetail { Note = why };
            }
            if (w >= 0 && PendingWake < 0) { PendingDetail = detail; PendingWake = w; }
        }

        static WakeDetail SlotDetail(FreezeCore core, int s, long count, string note)
        {
            var l = core.Layout;
            return new WakeDetail
            {
                StationId = l.StationIds[l.SlotStation[s]], Slot = l.StoreIndex[s], ItemId = l.ItemId[s], Count = count, Max = l.Max[s],
                RatePerMinute = core.EffNum[s] * 3600.0 / core.Den, Class = core.Class[s].ToString(), Note = note,
            };
        }

        /// <summary>Frozen: the statistics registers are SET to the carried average (instead of being left stale).</summary>
        internal void FrozenPrepareStats(FactoryProductionStat st) => PrepareStatsFor(Core, st, FreezeManager.SlowPath);

        /// <summary>The registers a frozen factory with <paramref name="core"/> sets (also for the shadow variants).</summary>
        internal static void PrepareStatsFor(FreezeCore core, FactoryProductionStat st, bool slow)
        {
            if (slow || core == null || core.StatItems == null || core.ItemIndexOf == null) { PrepareStatsSlow(core, st); return; }
            st.itemChanged = false;
            if (core.StatItemIdx == null || core.StatItemIdx.Length != core.StatItems.Length) core.BuildStatCache();
            core.ComputeStatFactors(out long[] pf, out long[] cf);
            long fq = core.StatFactor, den = core.Den * FreezeCore.Q;
            int[] items = core.StatItems, idx = core.StatItemIdx;
            bool[] nz = core.StatNonZero;
            int[] pr = st.productRegister, cr = st.consumeRegister;
            for (int i = 1; i < items.Length; i++)
            {
                int id = items[i];
                if (id <= 0) continue;
                if (!nz[i]) { pr[id] = 0; cr[id] = 0; continue; }   // no average: the carry would give 0
                int it = idx[i];
                pr[id] = (int)FreezeCore.Carry(ref core.AccProd[i], core.NumProd[i] * (it >= 0 ? pf[it] : fq), den);
                cr[id] = (int)FreezeCore.Carry(ref core.AccCons[i], core.NumCons[i] * (it >= 0 ? cf[it] : fq), den);
            }
            cr[1210] = 0; cr[11901] = 0; pr[11901] = 0; pr[11902] = 0; pr[11903] = 0;
            st.powerGenRegister = FreezeCore.Carry(ref core.AccPower[0], core.NumPower[0] * fq, den);
            st.powerConRegister = FreezeCore.Carry(ref core.AccPower[1], core.NumPower[1] * fq, den);
            st.powerChaRegister = FreezeCore.Carry(ref core.AccPower[2], core.NumPower[2] * fq, den);
            st.powerDisRegister = FreezeCore.Carry(ref core.AccPower[3], core.NumPower[3] * fq, den);
            long pts = FreezeManager.CurrentRefPts;
            st.hashRegister = pts > 0 ? FreezeCore.Carry(ref core.AccPower[4], core.NumPower[4] * fq, den * pts) : 0;
            st.powerExpRegister = FreezeCore.Carry(ref core.AccPower[5], core.NumPower[5] * fq, den);
        }

        static void PrepareStatsSlow(FreezeCore core, FactoryProductionStat st)
        {
            st.itemChanged = false;
            if (core == null || core.StatItems == null) return;
            long fq = core.StatFactor, den = core.Den * FreezeCore.Q;   // throttle of the previous tick: (1 - b)(1 - s)
            int[] items = core.StatItems;
            int[] pr = st.productRegister, cr = st.consumeRegister;
            for (int i = 1; i < items.Length; i++)
            {
                int id = items[i];
                if (id <= 0) continue;
                pr[id] = (int)FreezeCore.Carry(ref core.AccProd[i], core.NumProd[i] * core.ItemStatFactor(id, false), den);
                cr[id] = (int)FreezeCore.Carry(ref core.AccCons[i], core.NumCons[i] * core.ItemStatFactor(id, true), den);
            }
            // registered for real by systems that keep running for a frozen factory (as upstream does for idle ones)
            cr[1210] = 0;   // warpers: StationComponent.InternalTickRemote
            cr[11901] = 0;  // sail: Swarm.RemoveSolarSail
            pr[11901] = 0;  // sail: Swarm.AddSolarSail
            pr[11902] = 0;  // SP
            pr[11903] = 0;  // CP
            st.powerGenRegister = FreezeCore.Carry(ref core.AccPower[0], core.NumPower[0] * fq, den);
            st.powerConRegister = FreezeCore.Carry(ref core.AccPower[1], core.NumPower[1] * fq, den);
            st.powerChaRegister = FreezeCore.Carry(ref core.AccPower[2], core.NumPower[2] * fq, den);
            st.powerDisRegister = FreezeCore.Carry(ref core.AccPower[3], core.NumPower[3] * fq, den);
            long pts = FreezeManager.CurrentRefPts;   // matrix points per hash of the current tech; none researched: no hash
            st.hashRegister = pts > 0 ? FreezeCore.Carry(ref core.AccPower[4], core.NumPower[4] * fq, den * pts) : 0;
            st.powerExpRegister = FreezeCore.Carry(ref core.AccPower[5], core.NumPower[5] * fq, den);
        }
    }
}
