using System;
using System.Collections.Generic;

// PlanetFreeze fork: the game-independent part of whole-planet freezing (no Unity / game types here, so the offline
// tests can drive it with synthetic histories). The game glue is in FreezeLogic.cs / FreezeManager.cs.
namespace PlanetFreeze
{
    /// <summary>Which factories may be frozen. Off = upstream SampleAndHoldSim behaviour, exactly.</summary>
    public enum FreezeMode { Off, Listed, Auto }

    /// <summary>
    /// Normal = upstream (period N, focus-local always active); Measuring = simulated every tick while station flows are
    /// summed per window; Frozen = never simulated, stations get the averaged flow every tick.
    /// </summary>
    public enum FactoryMode { Normal, Measuring, Frozen, Shadow }

    /// <summary>Why a frozen factory went back to Measuring (or to Normal).</summary>
    public enum WakeReason { Bounds = 0, Regime = 1, Local = 2, Layout = 3, Tech = 4, MaxTicks = 5, Config = 6, Throttle = 7, Dyson = 8, Bank = 9, Combat = 10, Box = 11 }

    public static class WakeReasons { public const int Count = 12; }

    public sealed class FreezeOptions
    {
        public int WindowTicks = 3600;
        public int StableWindows = 3;
        public long AbsTol = 30;
        public double RelTol = 0.15;
        public double PlanetRelTol = 0.01;   // x the largest |item window sum| of the planet
        public int SlackTicks = 3600;
        public int RegimeTicks = 1800;          // a regime condition must hold this many consecutive ticks
        public int GrowAfter = 4;               // failed comparisons in a row before the window doubles
        public int MaxWindowMult = 4;           // window at most this x WindowTicks
        public double LowFlowPerMin = 30000;    // every item below this (K-window average): freeze even if unstable
        public double ThrottleWake = 2;         // b or s above this for RegimeTicks consecutive ticks wakes (shares <= 1: 2 = never)
        public double ThrottleAvgWake = 2;      // average activity loss since the freeze above this (after a full window) wakes (2 = never)
        public int UnstableAfter = 4;           // failed comparisons in a row (across window growth) before slow measuring; 0 = from the start
        public int UnstableN = 1;               // slow measuring period when UpdatePeriod = 1 (1 = off; made odd)
        public bool QuickRefreeze = true;       // after a Tech / MaxTicks / Config wake: refreeze after one agreeing window
        public bool RayReceivers = false;       // factories with ray receivers may freeze
        public double DysonTol = 0.05;          // receivers: relative change of the sphere's response ratio (or generation) that wakes
        public double CriticalMinShare = 0;     // inputs below this share of the input flow do not limit the planet (0 = all count)
        public FreezeModel Model = FreezeModel.H;   // lab 2026-11-28: H (own share first, the pool covers the shortfall) as accurate as G, fewer extra ships
        public bool CatchUp = false;            // beta / sigma catch-up (Raise)
        public double DSigma = 0.02;            // model D: inputs empty more often than this while measured never limit
        public int MaxTicks = 36000;
        // model F: E plus a slow, reversible activity factor driven only by persistent bank overflow
        public double AdaptStep = 0.02;         // change of the factor a per step
        public int AdaptTicks = 600;            // a condition must hold this many consecutive ticks for one step
        public double AdaptMax = 1.5;           // ceiling of a (also at most 1 / (1 - measured full share of the outputs))
        public double AdaptWakeLow = 0.5;       // a below this for RegimeTicks: Bank wake
        // mass balance of the windows (0.9.3): what left the towers + produced - consumed must be ~0 per item (FreezeCore.WindowsBalanced)
        public double BalanceRelTol = 0.25;     // x max(|tower flow|, produced, consumed) of the item over the windows
        public double BalanceAbsPerMin = 120;   // items a minute of window length, per window
        public bool BalanceGate = false;        // also an unbalanced freeze by the normal stability rule fails (the low-flow rule always needs balance)
        // 1.0.2: a factory whose output is still rising (cold start, a jam just cleared) is not frozen half way up
        public double TrendTol = 0.03;          // research hash / top-3 production rising through every window by more than this share: keep measuring (0 = off)
        // 1.2.0: factories with EM-rail ejectors / vertical launching silos may freeze; their measured launches (sails per
        // swarm orbit, rockets) are replayed straight into the swarm / sphere (FreezeLaunch.cs)
        public bool Launchers = false;
        // 1.3.2: a frozen factory whose quick refreeze after a MaxTicks wake agreed waits twice as long for the next one,
        // up to this x MaxTicks (1 = off: every MaxTicks; any freeze that is not a quick refreeze goes back to x1)
        public int MaxTicksBackoff = 1;
        // 1.3.2: windows that disagree at the longest window (MaxWindowMult) but agree within this, are steady (mass
        // balance) and not rising: frozen on their average ("noisy" planets: lumpy ship deliveries, proliferator swings).
        // 0 = off. Its quick refreeze uses the same tolerance.
        public double NoisyRelTol = 0;
        // 1.3.3: an input that was starved while measured (empty >= RecoverShare of the ticks, low on average) and now stays
        // nearly full, or an output that was blocked (full that often, high on average) and now stays nearly empty, for
        // 2 x RegimeTicks: the planet was frozen at a rate its supply / demand no longer limits -> Regime wake (re-measure)
        public bool RecoverWake = false;
        // 1.4.0: storage boxes / tanks are measured and replayed like towers (FreezeBoxes.cs); a planet re-measures for a box at
        // most once every BoxWakeMinTicks (a mall's boxes fill one after the other)
        public bool Boxes = true;
        public int BoxWakeMinTicks = 18000;

        public FreezeOptions Clone() => (FreezeOptions)MemberwiseClone();

        public void Sanitize()
        {
            if (WindowTicks < 60) WindowTicks = 60;
            if (StableWindows < 2) StableWindows = 2;
            if (StableWindows > 20) StableWindows = 20;
            if (AbsTol < 0) AbsTol = 0;
            if (RelTol < 0) RelTol = 0;
            if (PlanetRelTol < 0) PlanetRelTol = 0;
            if (TrendTol < 0) TrendTol = 0;
            if (SlackTicks < 0) SlackTicks = 0;
            if (RegimeTicks < 1) RegimeTicks = 1;
            if (AdaptStep < 0) AdaptStep = 0; if (AdaptStep > 1) AdaptStep = 1;
            if (AdaptTicks < 1) AdaptTicks = 1;
            if (AdaptMax < 1) AdaptMax = 1;
            if (AdaptWakeLow < 0) AdaptWakeLow = 0; if (AdaptWakeLow > 1) AdaptWakeLow = 1;
            if (GrowAfter < 1) GrowAfter = 1;
            if (MaxWindowMult < 1) MaxWindowMult = 1;
            if (LowFlowPerMin < 0) LowFlowPerMin = 0;
            if (ThrottleWake < 0) ThrottleWake = 0;
            if (ThrottleAvgWake < 0) ThrottleAvgWake = 0;
            if (UnstableAfter < 0) UnstableAfter = 0;   // 1.1.0: 0 = slow measuring from the first window
            if (UnstableN < 1) UnstableN = 1;
            if (DysonTol < 0) DysonTol = 0;
            if (CriticalMinShare < 0) CriticalMinShare = 0;
            if (BalanceRelTol < 0) BalanceRelTol = 0;
            if (BalanceAbsPerMin < 0) BalanceAbsPerMin = 0;
            if (UnstableN > 1 && UnstableN % 2 == 0) UnstableN++;   // odd: timei & 3 (lab output) then reaches every class
            if (MaxTicks < WindowTicks) MaxTicks = WindowTicks;
            if (BoxWakeMinTicks < 0) BoxWakeMinTicks = 0;
            if (MaxTicksBackoff < 1) MaxTicksBackoff = 1;
            if (MaxTicksBackoff > 16) MaxTicksBackoff = 16;
            if (NoisyRelTol < 0) NoisyRelTol = 0;
        }
    }

    /// <summary>The station slots of one factory as they were when a measurement started.</summary>
    public sealed class SlotLayout
    {
        public int SlotCount;
        public int[] SlotStation;   // station ordinal (index into StationIds) of each slot
        public int[] StoreIndex;    // storage index inside the station
        public int[] ItemId;
        public int[] Max;
        public int StationCount;
        public int[] StationIds;
        public bool[] VeinCollector;
        /// <summary>
        /// Per slot (null = unknown, e.g. old tests): BeltIn = its station has a belt port set to input (an input port puts
        /// what arrives into the FIRST storage slot of that item that is not full: StationComponent.UpdateInputSlots /
        /// CargoPath.TryPickItemAtRear over needs[], UpdateNeeds), BeltOut = a belt port set to output takes from exactly
        /// this storage slot (SlotData.storageIdx - 1, UpdateOutputSlots).
        /// </summary>
        public bool[] BeltIn, BeltOut;

        public static SlotLayout Build(IList<int> stationIds, IList<bool> veinCollector, IList<int[]> itemIds, IList<int[]> max)
        {
            var l = new SlotLayout { StationCount = stationIds.Count };
            l.StationIds = new int[l.StationCount];
            l.VeinCollector = new bool[l.StationCount];
            int n = 0;
            for (int s = 0; s < l.StationCount; s++) n += itemIds[s].Length;
            l.SlotCount = n;
            l.SlotStation = new int[n]; l.StoreIndex = new int[n]; l.ItemId = new int[n]; l.Max = new int[n];
            int j = 0;
            for (int s = 0; s < l.StationCount; s++)
            {
                l.StationIds[s] = stationIds[s];
                l.VeinCollector[s] = veinCollector[s];
                for (int k = 0; k < itemIds[s].Length; k++, j++)
                {
                    l.SlotStation[j] = s; l.StoreIndex[j] = k; l.ItemId[j] = itemIds[s][k]; l.Max[j] = max[s][k];
                }
            }
            return l;
        }

        /// <summary>Sets the belt-port flags from per-station data: <paramref name="hasInputPort"/>, and per storage index whether an output port takes from it.</summary>
        public void SetPorts(IList<bool> hasInputPort, IList<bool[]> outputPortAt)
        {
            BeltIn = new bool[SlotCount]; BeltOut = new bool[SlotCount];
            for (int s = 0; s < SlotCount; s++)
            {
                int so = SlotStation[s], k = StoreIndex[s];
                BeltIn[s] = hasInputPort[so];
                var o = outputPortAt[so];
                BeltOut[s] = o != null && k < o.Length && o[k];
            }
        }
    }

    /// <summary>Sums of one measuring window.</summary>
    public sealed class WindowRecord
    {
        public long[] Count, Inc, Level;      // per slot: count / inc delta (non-transport), sum of the slot's stock
        public long[] InCount, InInc;         // per slot: count / inc of the ticks whose count rose (what belts brought in)
        public long[] MinCount, MaxCount;     // per slot: lowest / highest stock sampled in the window
        public long[] FullTicks, EmptyTicks;  // per slot: ticks at / above max, at / below 0
        public long[] MaxEmptyRun;            // per slot: longest run of consecutive empty ticks (the run may start in an earlier window)
        public long[] Warp, Mineral;          // per station
        public long[] Prod = new long[8], Cons = new long[8];   // per production-stat index (FactoryProductionStat.productPool)
        public int StatLength;                // stat indices used: 1 .. StatLength-1
        public readonly long[] Power = new long[6];             // gen, con, cha, dis, hash, exp registers
        public long DysonReq;                 // energy requested from the Dyson sphere by the factory's receivers
        public double DysonCoefSum, DysonGenSum;   // sphere response ratio / generation, sampled every tick (receivers only)
        public int DysonSamples;
        public Dictionary<int, long> ItemTotals;                // count delta per item over all stations (filled at window end)
        /// <summary>1.2.0: sails the factory's EM-rail ejectors launched, per swarm orbit id (null = none); rockets its silos launched.</summary>
        public long[] Sails;
        public long Rockets;
        /// <summary>1.4.0: change of the storage boxes / tanks in this window, per FreezeCore.BoxKey (null = none).</summary>
        public Dictionary<long, long> BoxCount, BoxInc;
        public long Hash => Power[4];

        /// <summary>Sails launched to orbit <paramref name="orbit"/> in this window (0 outside the array).</summary>
        public long SailsTo(int orbit) => Sails != null && orbit >= 0 && orbit < Sails.Length ? Sails[orbit] : 0;

        public void AddSails(int orbit, long n)
        {
            if (orbit <= 0 || n == 0) return;
            if (Sails == null) Sails = new long[Math.Max(orbit + 1, 32)];
            else if (orbit >= Sails.Length) Array.Resize(ref Sails, Math.Max(orbit + 1, Sails.Length * 2));
            Sails[orbit] += n;
        }

        /// <summary>Any launch in this window.</summary>
        public bool HasLaunches
        {
            get
            {
                if (Rockets != 0) return true;
                if (Sails != null) foreach (long v in Sails) if (v != 0) return true;
                return false;
            }
        }

        /// <summary>The launch flows of the window as (key, amount): key -2 = rockets, -100 - orbit = sails to that orbit.</summary>
        public IEnumerable<KeyValuePair<int, long>> LaunchTotals()
        {
            if (Sails != null) for (int o = 1; o < Sails.Length; o++) if (Sails[o] != 0) yield return new KeyValuePair<int, long>(SailKey(o), Sails[o]);
            if (Rockets != 0) yield return new KeyValuePair<int, long>(RocketKey, Rockets);
        }

        public const int RocketKey = -2;
        public static int SailKey(int orbit) => -100 - orbit;
        public static string LaunchKeyText(int key) => key == RocketKey ? "rockets" : key <= -100 ? "sails to orbit " + (-100 - key) : "item " + key;

        public WindowRecord(SlotLayout l)
        {
            Count = new long[l.SlotCount]; Inc = new long[l.SlotCount]; Level = new long[l.SlotCount];
            InCount = new long[l.SlotCount]; InInc = new long[l.SlotCount];
            MinCount = new long[l.SlotCount]; MaxCount = new long[l.SlotCount];
            FullTicks = new long[l.SlotCount]; EmptyTicks = new long[l.SlotCount]; MaxEmptyRun = new long[l.SlotCount];
            for (int s = 0; s < l.SlotCount; s++) { MinCount[s] = long.MaxValue; MaxCount[s] = long.MinValue; }
            Warp = new long[l.StationCount]; Mineral = new long[l.StationCount];
        }

        /// <summary>One stock sample of slot s (taken every measured tick).</summary>
        public void Sample(int s, long count)
        {
            Level[s] += count;
            if (count < MinCount[s]) MinCount[s] = count;
            if (count > MaxCount[s]) MaxCount[s] = count;
        }

        public void EnsureStat(int length)
        {
            if (length > Prod.Length)
            {
                int n = Math.Max(length, Prod.Length * 2);
                Array.Resize(ref Prod, n);
                Array.Resize(ref Cons, n);
            }
            if (length > StatLength) StatLength = length;
        }

        public void Close(SlotLayout l)
        {
            ItemTotals = new Dictionary<int, long>();
            for (int s = 0; s < l.SlotCount; s++)
            {
                int item = l.ItemId[s];
                if (item <= 0) continue;
                ItemTotals.TryGetValue(item, out long v);
                ItemTotals[item] = v + Count[s];
            }
            // 1.4.0: boxes count like towers, in the stability test and in the mass balance
            if (BoxCount != null)
                foreach (var kv in BoxCount)
                {
                    int item = FreezeCore.BoxItem(kv.Key);
                    ItemTotals.TryGetValue(item, out long v);
                    ItemTotals[item] = v + kv.Value;
                }
        }
    }

    public enum SlotClass : byte { Mid = 0, Low = 1, High = 2 }

    /// <summary>
    /// Throttle model of a frozen factory. A = 0.7.7.7 (full / empty this tick, count-weighted b / s, no banks);
    /// B = banks + count-weighted b / s (0.7.8.1); C = banks + per-item minimum availability (0.7.8.2);
    /// D = C, but an input only limits when it was rarely empty while measured (sigma below FreezeDSigma) and has now been
    /// empty longer than it ever was while measured; E = no throttle, banks and hard clamps only.
    /// </summary>
    public enum FreezeModel { A, B, C, D, E, F, G, H }

    /// <summary>What woke a frozen factory (kept for the last few wakes).</summary>
    public sealed class WakeDetail
    {
        public WakeReason Reason;
        public long Tick;
        public int StationId = -1, Slot = -1, ItemId, Max;
        public long Count;
        public double RatePerMinute;
        public string Class = "";
        public string Note = "";

        public override string ToString() =>
            StationId >= 0
                ? $"{Reason} @{Tick}: station {StationId} slot {Slot} item {ItemId} count {Count}/{Max} rate {RatePerMinute:0.#}/min class {Class}" + (Note.Length > 0 ? " " + Note : "")
                : $"{Reason} @{Tick}" + (Note.Length > 0 ? ": " + Note : "");
    }

    /// <summary>
    /// One factory's measurement windows and, once frozen, its averaged rates with exact integer carry.
    /// </summary>
    public sealed partial class FreezeCore
    {
        public FreezeOptions Opt;
        public SlotLayout Layout;
        public WindowRecord Current;
        public int TickInWindow;
        public int WindowIndex;                     // windows completed since this measurement started
        public readonly List<WindowRecord> Recent = new List<WindowRecord>();
        public string LastUnstable = "";            // why the last check did not freeze (diagnostics)

        // ---- frozen state
        public long Den;                            // K x W
        public long[] NumCount, NumInc, NumWarp, NumMineral;
        /// <summary>Per slot: summed count / points of the measured ticks whose count rose, and the carry of the arrival points.
        /// Arriving items get NumInInc / NumInCount points each when that differs from the net ratio (a slot that also lost
        /// items while measured, e.g. to ships of other planets, whose net ratio is no ratio of anything: 2.5 seen for 4).</summary>
        public long[] NumInCount, NumInInc, AccArr;
        public long[] AccCount, AccInc, AccWarp, AccMineral;
        public long[] Slack;
        public long[] EffNum;                       // averaged change of the slot (count + mineral) per Den ticks
        public SlotClass[] Class;
        public long[] MinSeen, MaxSeen;             // lowest / highest stock of each slot over the K windows
        public int[] StatItems;                     // item id per stat index (0 = unused)
        public long[] NumProd, NumCons, AccProd, AccCons;
        public readonly long[] NumPower = new long[6], AccPower = new long[6];
        public long MeasuredHash;
        public long NumDysonReq, AccDysonReq;       // averaged energy request (receivers), applied each tick at frame begin
        public double AvgDysonCoef, AvgDysonGen;    // over the K windows; DysonSamples 0 = no receiver data
        public int DysonSamples;

        public FreezeCore(SlotLayout layout, FreezeOptions opt, int windowMult = 1)
        {
            Opt = opt.Clone();
            Opt.Sanitize();
            Layout = layout;
            WindowMult = Math.Max(1, windowMult);
            Current = new WindowRecord(layout);
        }

        /// <summary>This measurement's window length multiplier (adaptive window) and the window length in ticks.</summary>
        public readonly int WindowMult;
        public int Window => Opt.WindowTicks * WindowMult;
        /// <summary>Failed comparisons in a row (reset by a passing one).</summary>
        public int FailStreak;
        /// <summary>The freeze came from the low-flow rule (windows disagreed, every item small).</summary>
        public bool LowFlowFreeze;
        /// <summary>1.3.2: the freeze came from the noisy rule (longest window, within NoisyRelTol, steady, not rising).</summary>
        public bool NoisyFreeze;
        /// <summary>The quick refreeze compares with NoisyRelTol (the factory was frozen by the noisy rule).</summary>
        public bool QuickNoisy;

        // ---- quick refreeze (after a Tech / MaxTicks / Config wake)
        public List<WindowRecord> QuickRef;         // the K windows the factory was frozen on
        public bool QuickHashExempt;                // Tech wake: the hash may differ, the new window's hash is taken
        public bool QuickFrozen, NewHashOnly;
        public string QuickRefusedWhy;              // why the first window after the wake did not agree (null = not refused)

        /// <summary>Arms the quick refreeze with the windows of the core the factory was frozen on (same layout and window length only).</summary>
        public bool SetQuickRef(FreezeCore old, bool hashExempt)
        {
            if (old?.Recent == null || old.Recent.Count != Opt.StableWindows || old.Window != Window || old.Layout.SlotCount != Layout.SlotCount) return false;
            for (int s = 0; s < Layout.SlotCount; s++) if (old.Layout.ItemId[s] != Layout.ItemId[s]) return false;
            QuickRef = new List<WindowRecord>(old.Recent);
            QuickHashExempt = hashExempt;
            QuickNoisy = old.NoisyFreeze && Opt.NoisyRelTol > Opt.RelTol;
            return true;
        }

        /// <summary>Quick refreeze by the low-flow rule: every item of the new window below LowFlowPerMin.</summary>
        bool QuickLowFlow(ref string why)
        {
            double ticks = Window, max = 0;
            foreach (var v in Current.ItemTotals.Values) max = Math.Max(max, Math.Abs(v) * 3600.0 / ticks);
            foreach (var kv in Current.LaunchTotals()) max = Math.Max(max, Math.Abs(kv.Value) * 3600.0 / ticks);   // 1.2.0: launches count like items
            if (max >= Opt.LowFlowPerMin) return false;
            // 0.9.3: only a steady window (a one-way transient, e.g. a tower filling empty belts, is not frozen as a flow)
            if (!WindowsBalanced(new[] { Current }, out string bwhy))
            {
                why = $"low flow ({max:0}/min) but not steady: {bwhy}; " + why;
                return false;
            }
            why = $"low flow ({max:0}/min): refrozen on the new window; " + why;
            return true;
        }

        bool QuickCheck(out string why)
        {
            var avg = new WindowRecord(Layout) { ItemTotals = new Dictionary<int, long>() };
            foreach (var r in QuickRef)
                foreach (var kv in r.ItemTotals) { avg.ItemTotals.TryGetValue(kv.Key, out long v); avg.ItemTotals[kv.Key] = v + kv.Value; }
            foreach (var k in new List<int>(avg.ItemTotals.Keys)) avg.ItemTotals[k] = (long)Math.Round((double)avg.ItemTotals[k] / QuickRef.Count);
            long h = 0; foreach (var r in QuickRef) h += r.Power[4];
            avg.Power[4] = QuickHashExempt ? Current.Power[4] : (long)Math.Round((double)h / QuickRef.Count);
            {   // 1.2.0: the launches of the frozen windows, averaged
                long rk = 0; var sails = new Dictionary<int, long>();
                foreach (var r in QuickRef) { rk += r.Rockets; if (r.Sails != null) for (int o = 1; o < r.Sails.Length; o++) { sails.TryGetValue(o, out long v); sails[o] = v + r.Sails[o]; } }
                avg.Rockets = (long)Math.Round((double)rk / QuickRef.Count);
                foreach (var kv in sails) avg.AddSails(kv.Key, (long)Math.Round((double)kv.Value / QuickRef.Count));
            }
            if (!WindowsStable(new[] { avg, Current }, Opt.AbsTol, QuickNoisy ? Opt.NoisyRelTol : Opt.RelTol, Opt.PlanetRelTol, out why, LastWorst)) return false;
            // 1.0.2: output rose since the freeze (a jam cleared, the cold start went on): measure from scratch instead
            var trendRef = new List<WindowRecord>(QuickRef) { Current };
            if (StillRising(new[] { QuickAverage(QuickRef), Current }, Opt.TrendTol, Opt.AbsTol, StatItems, out string twhy, hashExempt: QuickHashExempt)) { why = twhy; return false; }
            // receivers: the sphere's response must still be what the stored windows saw
            double oc = 0; int on = 0;
            foreach (var r in QuickRef) { oc += r.DysonCoefSum; on += r.DysonSamples; }
            if (on > 0 && Current.DysonSamples > 0)
            {
                double a = oc / on, b = Current.DysonCoefSum / Current.DysonSamples;
                if (Math.Abs(a - b) > Opt.DysonTol * Math.Max(a, 0.01)) { why = $"dyson response {a:0.####} vs {b:0.####}"; return false; }
            }
            // FreezeBalanceGate (off by default): the windows it would freeze on must also be steady
            if (Opt.BalanceGate)
            {
                var w = new List<WindowRecord>();
                for (int i = 1; i < QuickRef.Count; i++) w.Add(QuickRef[i]);
                w.Add(Current);
                if (!WindowsBalanced(w, out string bwhy)) { why = "stable but not steady: " + bwhy; return false; }
            }
            return true;
        }
        public int[] RegimeRun;                     // per slot: consecutive ticks the regime condition held

        // ---- 1.3.3: starved / blocked while measured, recovered now (Opt.RecoverWake)
        public const double RecoverShare = 0.02, RecoverAvgLow = 0.3, RecoverAvgHigh = 0.7, RecoverNowFull = 0.9, RecoverNowEmpty = 0.1;
        public sbyte[] RecoverKind;                 // per slot: +1 input starved while measured, -1 output blocked, 0 none (null = not computed)
        public int[] RecoverRun;
        public string RecoverNote;                  // what the last recovery wake saw

        void EnsureRecover()
        {
            if (RecoverKind != null) return;
            int n = Layout.SlotCount;
            RecoverKind = new sbyte[n]; RecoverRun = new int[n];
            if (!Opt.RecoverWake || EffNum == null || LevelAvg == null || Beta == null || Sigma == null) return;
            for (int s = 0; s < n; s++)
            {
                int max = Layout.Max[s];
                if (max <= 0) continue;
                if (EffNum[s] < 0 && Sigma[s] >= RecoverShare && LevelAvg[s] <= RecoverAvgLow * max) RecoverKind[s] = 1;
                else if (EffNum[s] > 0 && Beta[s] >= RecoverShare && LevelAvg[s] >= RecoverAvgHigh * max) RecoverKind[s] = -1;
            }
        }

        /// <summary>Per slot (not pooled): true once the recovered condition held 2 x RegimeTicks in a row.</summary>
        bool RecoverCheck(int s, long count)
        {
            if (!Opt.RecoverWake) return false;
            EnsureRecover();
            int k = RecoverKind[s];
            if (k == 0) return false;
            int max = Layout.Max[s];
            bool now = k > 0 ? count >= RecoverNowFull * max : count <= RecoverNowEmpty * max;
            if (!now) { RecoverRun[s] = 0; return false; }
            if (++RecoverRun[s] < 2 * Opt.RegimeTicks) return false;
            RecoverNote = k > 0 ? $"input slot {s} (item {Layout.ItemId[s]}) was starved while measured (empty {Sigma[s]:P0} of the ticks, {LevelAvg[s]:0} on average) and is now full: supply recovered"
                                : $"output slot {s} (item {Layout.ItemId[s]}) was blocked while measured (full {Beta[s]:P0} of the ticks, {LevelAvg[s]:0} on average) and is now empty: demand rose";
            return true;
        }

        /// <summary>
        /// Call after the current tick's sums were added to <see cref="Current"/>. Returns true when this tick closed a
        /// window and the last <c>StableWindows</c> windows agree (the caller then freezes).
        /// </summary>
        public bool EndTick()
        {
            TickInWindow++;
            if (TickInWindow < Window) return false;
            Current.Close(Layout);
            if (QuickRef != null)
            {
                bool lowQuick = false;
                bool quick = QuickCheck(out string qwhy) || (lowQuick = QuickLowFlow(ref qwhy));
                if (quick)
                {
                    Recent.Clear();
                    if (!lowQuick) for (int i = 1; i < QuickRef.Count; i++) Recent.Add(QuickRef[i]);   // the oldest replaced by the new window
                    Recent.Add(Current);                                                               // low flow: the new window alone
                    LowFlowFreeze = lowQuick;
                    NoisyFreeze = QuickNoisy && !lowQuick;
                    QuickRef = null;
                    QuickFrozen = true;
                    NewHashOnly = QuickHashExempt;
                    WindowIndex++;
                    TickInWindow = 0;
                    Current = new WindowRecord(Layout);
                    LastUnstable = "";
                    return true;
                }
                QuickRef = null;
                QuickRefusedWhy = qwhy;
            }
            Recent.Add(Current);
            if (Recent.Count > Opt.StableWindows) Recent.RemoveAt(0);
            WindowIndex++;
            TickInWindow = 0;
            Current = new WindowRecord(Layout);
            if (Recent.Count < Opt.StableWindows)
            {
                LastUnstable = (QuickRefusedWhy != null ? "quick refreeze refused: " + QuickRefusedWhy + "; " : "") + $"windows {Recent.Count}/{Opt.StableWindows}";
                return false;
            }
            bool ok = WindowsStable(Recent, Opt.AbsTol, Opt.RelTol, Opt.PlanetRelTol, out string why, LastWorst);
            // 1.0.2: windows that agree within RelTol but climb all the way (cold start: +5 % a window) are not a steady state
            if (ok && StillRising(Recent, Opt.TrendTol, Opt.AbsTol, StatItems, out string rwhy)) { ok = false; why = rwhy; TrendRefusals++; }
            LastUnstable = ok ? "" : why;
            if (ok)
            {
                // the normal rule is not gated unless FreezeBalanceGate (Freeze() keeps the balance as a diagnostic)
                if (!Opt.BalanceGate || WindowsBalanced(Recent, out string gwhy)) { FailStreak = 0; return true; }
                FailStreak++;
                LastUnstable = "stable but not steady: " + gwhy;
                return false;
            }
            FailStreak++;
            // 1.3.2: noisy but steady at the longest window: the average of these long windows is the rate
            if (Opt.NoisyRelTol > Opt.RelTol && WindowMult >= Opt.MaxWindowMult
                && WindowsStable(Recent, Opt.AbsTol, Opt.NoisyRelTol, Opt.PlanetRelTol, out string nwhy)
                && !StillRising(Recent, Opt.TrendTol, Opt.AbsTol, StatItems, out _)
                && WindowsBalanced(Recent, out _))
            {
                NoisyFreeze = true;
                FailStreak = 0;
                LastUnstable = $"noisy but steady at {Window}-tick windows (within {Opt.NoisyRelTol:0.##}): frozen on the average; {why}";
                return true;
            }
            double maxFlow = MaxItemFlowPerMinute();
            if (maxFlow < Opt.LowFlowPerMin)
            {
                // 0.9.3: small flows that disagree are frozen only if the windows are steady (mass balance): a one-way
                // transient (a tower filling empty belts after its fuel slot changed) would be replayed as a real flow
                if (WindowsBalanced(Recent, out string bwhy))
                {
                    LowFlowFreeze = true;
                    LastUnstable = $"low flow ({maxFlow:0}/min < {Opt.LowFlowPerMin:0}): frozen anyway; {why}";
                    return true;
                }
                LastUnstable = $"low flow ({maxFlow:0}/min) but not steady: {bwhy}; {why}";
            }
            return false;
        }

        /// <summary>Largest |item flow| per minute (count delta summed over all stations), averaged over the recent windows.</summary>
        public double MaxItemFlowPerMinute()
        {
            var sum = new Dictionary<int, long>();
            foreach (var r in Recent) foreach (var kv in r.ItemTotals) { sum.TryGetValue(kv.Key, out long v); sum[kv.Key] = v + kv.Value; }
            foreach (var r in Recent) foreach (var kv in r.LaunchTotals()) { sum.TryGetValue(kv.Key, out long v); sum[kv.Key] = v + kv.Value; }   // 1.2.0: keys < 0
            double ticks = (double)Recent.Count * Window, max = 0;
            foreach (var v in sum.Values) max = Math.Max(max, Math.Abs(v) * 3600.0 / ticks);
            return max;
        }

        /// <summary>The two items (or the hash, item id -1) closest to / furthest over their tolerance at the last check.</summary>
        public readonly List<PairCheck> LastWorst = new List<PairCheck>();

        /// <summary>One pair comparison: the worst pair of windows of one item.</summary>
        public struct PairCheck
        {
            public int ItemId;      // -1 = research hash
            public long A, B;
            public double Tol;
            public double Ratio => Tol > 0 ? Math.Abs((double)A - B) / Tol : (A == B ? 0 : double.PositiveInfinity);
            public override string ToString() => $"{(ItemId == -1 ? "hash" : WindowRecord.LaunchKeyText(ItemId))}: {A} vs {B} (tolerance {Tol:0})";
        }

        /// <summary>Windows refused by the trend rule since this core was made (diagnostic).</summary>
        public int TrendRefusals;

        /// <summary>Average of the windows' hash and production registers (for the quick refreeze trend test).</summary>
        WindowRecord QuickAverage(IList<WindowRecord> w)
        {
            var a = new WindowRecord(Layout);
            int len = int.MaxValue;
            foreach (var r in w) len = Math.Min(len, Math.Min(r.Prod.Length, r.StatLength));
            if (len == int.MaxValue) len = 0;
            a.Prod = new long[len];
            a.StatLength = len;
            long h = 0;
            foreach (var r in w) { h += r.Power[4]; for (int i = 1; i < len; i++) a.Prod[i] += r.Prod[i]; }
            a.Power[4] = (long)Math.Round((double)h / w.Count);
            for (int i = 1; i < len; i++) a.Prod[i] = (long)Math.Round((double)a.Prod[i] / w.Count);
            return a;
        }

        /// <summary>
        /// 1.0.2 trend rule. True when the research hash or one of the three largest production registers never falls
        /// from one window to the next and ends more than <paramref name="trendTol"/> x the last value (+ absTol) above
        /// the first: the factory is still ramping up (cold start, a jam just cleared) and freezing now would replay a
        /// rate it is about to leave. Only rising output counts - output cannot rise for ever, so a ramping factory
        /// freezes once it levels off; falling output (demand-driven factories with blocked products) is left to the
        /// normal rule. Production registers are machine output, not tower deltas, which ships make lumpy.
        /// </summary>
        public static bool StillRising(IList<WindowRecord> w, double trendTol, long absTol, int[] statItems, out string why, bool hashExempt = false)
        {
            why = null;
            if (trendTol <= 0 || w == null || w.Count < 2) return false;
            var series = new List<KeyValuePair<string, long[]>>();
            if (!hashExempt)
            {
                var h = new long[w.Count];
                for (int k = 0; k < w.Count; k++) h[k] = w[k].Power[4];
                series.Add(new KeyValuePair<string, long[]>("hash", h));
            }
            int len = int.MaxValue;
            foreach (var r in w) len = Math.Min(len, Math.Min(r.Prod?.Length ?? 0, r.StatLength));
            if (len == int.MaxValue) len = 0;
            var tops = new List<KeyValuePair<int, long>>();
            for (int i = 1; i < len; i++)
            {
                long sum = 0;
                foreach (var r in w) sum += r.Prod[i];
                if (sum > 0) tops.Add(new KeyValuePair<int, long>(i, sum));
            }
            tops.Sort((x, y) => y.Value.CompareTo(x.Value));
            for (int t = 0; t < tops.Count && t < 3; t++)
            {
                int i = tops[t].Key;
                var v = new long[w.Count];
                for (int k = 0; k < w.Count; k++) v[k] = w[k].Prod[i];
                int item = statItems != null && i < statItems.Length ? statItems[i] : 0;
                series.Add(new KeyValuePair<string, long[]>(item > 0 ? "made " + item : "stat " + i, v));
            }
            foreach (var kv in series)
            {
                var v = kv.Value;
                bool falls = false;
                for (int k = 1; k < v.Length; k++) if (v[k] < v[k - 1]) { falls = true; break; }
                if (falls) continue;
                long first = v[0], last = v[v.Length - 1];
                if (last - first > trendTol * Math.Abs(last) + absTol)
                {
                    why = $"still rising: {kv.Key} {first} -> {last} (+{100.0 * (last - first) / Math.Max(1, Math.Abs(last)):0.0} %, trend tolerance {100 * trendTol:0.#} %)";
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Every item (count delta summed over all stations) and the hash sum agree between every pair of windows:
        /// items |a - b| &lt;= abs + rel x max(|a|, |b|) + planetRel x (largest |item window sum| of the planet);
        /// hash  |a - b| &lt;= abs + rel x max(|a|, |b|) (a different unit: the planet term does not apply).
        /// <paramref name="worst"/> (optional) receives the two worst comparisons.
        /// </summary>
        public static bool WindowsStable(IList<WindowRecord> w, long absTol, double relTol, double planetRelTol, out string why, List<PairCheck> worst = null)
        {
            why = "";
            var items = new HashSet<int>();
            long planetMax = 0;
            foreach (var r in w) foreach (var kv in r.ItemTotals) { items.Add(kv.Key); planetMax = Math.Max(planetMax, Math.Abs(kv.Value)); }
            double planetTerm = planetRelTol * planetMax;
            var checks = new List<PairCheck>();
            foreach (int item in items)
                checks.Add(Worst(w, r => { r.ItemTotals.TryGetValue(item, out long v); return v; }, absTol + planetTerm, relTol, item));
            checks.Add(Worst(w, r => r.Hash, absTol, relTol, -1));
            // 1.2.0: launches (sails per orbit, rockets) like an item flow, without the planet term (only when there are any:
            // a factory without launchers compares exactly as before)
            var launchKeys = new HashSet<int>();
            foreach (var r in w) foreach (var kv in r.LaunchTotals()) launchKeys.Add(kv.Key);
            foreach (int key in launchKeys)
            {
                int o = -100 - key;
                checks.Add(Worst(w, r => key == WindowRecord.RocketKey ? r.Rockets : r.SailsTo(o), absTol, relTol, key));
            }
            checks.Sort((x, y) => y.Ratio.CompareTo(x.Ratio));
            if (worst != null)
            {
                worst.Clear();
                for (int i = 0; i < checks.Count && i < 2; i++) worst.Add(checks[i]);
            }
            if (checks.Count > 0 && checks[0].Ratio > 1)
            {
                why = checks[0].ToString();
                return false;
            }
            return true;
        }

        static PairCheck Worst(IList<WindowRecord> w, Func<WindowRecord, long> f, double baseTol, double relTol, int item)
        {
            var v = new long[w.Count];
            for (int i = 0; i < w.Count; i++) v[i] = f(w[i]);
            var best = new PairCheck { ItemId = item, A = v[0], B = v[0], Tol = baseTol + relTol * Math.Abs(v[0]) };
            double bestRatio = -1;
            for (int i = 0; i < v.Length; i++)
                for (int j = i + 1; j < v.Length; j++)
                {
                    var p = new PairCheck { ItemId = item, A = v[i], B = v[j], Tol = baseTol + relTol * Math.Max(Math.Abs(v[i]), Math.Abs(v[j])) };
                    if (p.Ratio > bestRatio) { bestRatio = p.Ratio; best = p; }
                }
            return best;
        }

        /// <summary>
        /// Freezes on the windows in <see cref="Recent"/>: per slot numerator = sum over the K windows, denominator K x W.
        /// <paramref name="statItems"/>[i] = item id of production-stat index i at freeze time.
        /// </summary>
        public void Freeze(int[] statItems)
        {
            int k = Recent.Count;
            Den = (long)k * Window;
            RegimeRun = new int[Layout.SlotCount];
            RecoverKind = null; RecoverRun = null; RecoverNote = null;   // 1.3.3: recomputed from the new windows
            int n = Layout.SlotCount, m = Layout.StationCount;
            NumCount = new long[n]; NumInc = new long[n]; AccCount = new long[n]; AccInc = new long[n];
            NumInCount = new long[n]; NumInInc = new long[n]; AccArr = new long[n];
            Slack = new long[n]; Class = new SlotClass[n]; MinSeen = new long[n]; MaxSeen = new long[n];
            NumWarp = new long[m]; NumMineral = new long[m]; AccWarp = new long[m]; AccMineral = new long[m];
            var level = new long[n];
            int statLen = statItems?.Length ?? 0;
            NumProd = new long[statLen]; NumCons = new long[statLen]; AccProd = new long[statLen]; AccCons = new long[statLen];
            Array.Clear(NumPower, 0, 6); Array.Clear(AccPower, 0, 6);
            foreach (var r in Recent)
            {
                for (int s = 0; s < n; s++) { NumCount[s] += r.Count[s]; NumInc[s] += r.Inc[s]; level[s] += r.Level[s]; }
                if (r.InCount != null && r.InInc != null) for (int s = 0; s < n; s++) { NumInCount[s] += r.InCount[s]; NumInInc[s] += Math.Max(0, r.InInc[s]); }
                for (int s = 0; s < m; s++) { NumWarp[s] += r.Warp[s]; NumMineral[s] += r.Mineral[s]; }
                int len = Math.Min(statLen, r.StatLength);
                for (int i = 1; i < len; i++) { NumProd[i] += r.Prod[i]; NumCons[i] += r.Cons[i]; }
                for (int p = 0; p < 6; p++) NumPower[p] += r.Power[p];
            }
            EffNum = new long[n];
            for (int s = 0; s < n; s++)
            {
                // a vein collector's slot 0 also gets the averaged mineral
                EffNum[s] = NumCount[s] + (Layout.StoreIndex[s] == 0 && Layout.VeinCollector[Layout.SlotStation[s]] ? NumMineral[Layout.SlotStation[s]] : 0);
                long slack = Math.Abs(EffNum[s]) * Opt.SlackTicks / Den;
                Slack[s] = Math.Max(64, slack);
                int max = Layout.Max[s];
                Class[s] = SlotClass.Mid;
                if (max > 0)
                {
                    // low / high only if EVERY sample of the K windows stayed there (a ship load swinging the stock
                    // across the thresholds within a window makes the slot mid: no regime wake for it)
                    long lo = long.MaxValue, hi = long.MinValue;
                    foreach (var r in Recent) { lo = Math.Min(lo, r.MinCount[s]); hi = Math.Max(hi, r.MaxCount[s]); }
                    if (hi < 0.15 * max) Class[s] = SlotClass.Low;
                    else if (lo > 0.85 * max) Class[s] = SlotClass.High;
                    MinSeen[s] = lo; MaxSeen[s] = hi;
                }
            }
            Beta = new double[n]; Sigma = new double[n]; LevelAvg = new double[n];
            foreach (var r in Recent)
                for (int s = 0; s < n; s++)
                {
                    LevelAvg[s] += r.Level[s];
                    if (EffNum[s] > 0 && r.FullTicks != null) Beta[s] += r.FullTicks[s];
                    if (EffNum[s] < 0 && r.EmptyTicks != null) Sigma[s] += r.EmptyTicks[s];
                }
            for (int s = 0; s < n; s++) { LevelAvg[s] /= Den; Beta[s] /= Den; Sigma[s] /= Den; }
            MaxEmptyRunSlot = new long[n];
            foreach (var r in Recent) if (r.MaxEmptyRun != null) for (int s = 0; s < n; s++) MaxEmptyRunSlot[s] = Math.Max(MaxEmptyRunSlot[s], r.MaxEmptyRun[s]);
            InitThrottle();   // after EffNum: bank caps
            NumDysonReq = 0; AccDysonReq = 0; AvgDysonCoef = 0; AvgDysonGen = 0; DysonSamples = 0;
            foreach (var r in Recent) { NumDysonReq += r.DysonReq; AvgDysonCoef += r.DysonCoefSum; AvgDysonGen += r.DysonGenSum; DysonSamples += r.DysonSamples; }
            if (DysonSamples > 0) { AvgDysonCoef /= DysonSamples; AvgDysonGen /= DysonSamples; }
            if (QuickFrozen && Recent.Count > 0 && Recent[Recent.Count - 1].DysonSamples > 0)
            {   // quick refreeze: the sphere conditions of the new window
                var last = Recent[Recent.Count - 1];
                AvgDysonCoef = last.DysonCoefSum / last.DysonSamples; AvgDysonGen = last.DysonGenSum / last.DysonSamples;
            }
            StatItems = statItems ?? new int[0];
            if (NewHashOnly) NumPower[4] = Recent[Recent.Count - 1].Power[4] * k;   // Tech: the new tech's hash rate only
            MeasuredHash = NumPower[4];
            FreezeLaunches();   // 1.2.0: launch numerators (none for a factory without launches)
            FreezeBoxes();      // 1.4.0: box / tank numerators (none for a factory without boxes)
            WindowsBalanced(Recent, out _);   // diagnostic only (BalanceWorst / BalanceOk); changes nothing frozen
        }

        /// <summary>
        /// Exact integer carry: acc += num; the quotient acc / den (truncated) is applied this tick and the remainder kept.
        /// Over M ticks this applies exactly trunc(M x num / den) (num and acc keep the same sign, |acc| &lt; den).
        /// </summary>
        public static long Carry(ref long acc, long num, long den)
        {
            acc += num;
            long q = acc / den;
            acc -= q * den;
            return q;
        }

        /// <summary>
        /// Proliferator points that leave a slot with <paramref name="n"/> of its <paramref name="count"/> items, as the game's
        /// StationStore take (StorageComponent.split_inc) gives them: each item its share of the slot's own points, the
        /// remainder last. Items that leave a tower carry the tower's points, not the measured window's ratio: a pool ratio
        /// applied to towers of unequal points drove a low tower below 0 (clamped: points made from nothing) while its twin
        /// kept piling up (seen 2026-12-02: 奇异湮灭燃料棒 towers at 0 and at 30–39 points an item side by side).
        /// </summary>
        public static long TakeInc(long inc, long count, long n)
        {
            if (n <= 0 || count <= 0 || inc <= 0) return 0;
            if (n >= count) return inc;
            long each = inc / count, rest = inc - each * count;
            long over = rest - (count - n);
            return each * n + (over > 0 ? over : 0);
        }

        /// <summary>Slot s: arriving items take the arrival ratio (NumInInc / NumInCount), not the net one.</summary>
        bool ArrivalRatio(int s) => NumInCount != null && NumInCount[s] > 0 && (NumInCount[s] != NumCount[s] || NumInInc[s] != NumInc[s]);

        /// <summary>Points for <paramref name="a"/> arriving items at inInc / inCount each, exact over time through <paramref name="acc"/>.</summary>
        public static long Arrive(ref long acc, long a, long inCount, long inInc)
        {
            if (a <= 0 || inCount <= 0) return 0;
            acc += a * inInc;
            long q = acc / inCount;
            acc -= q * inCount;
            return q;
        }

        /// <summary>
        /// Bounds / regime test of one slot after this tick's change <paramref name="applied"/> was applied. Bounds (safety net)
        /// fires only if the freeze itself moved the slot further out this tick: a slot that was already outside [0, max]
        /// when the freeze started (slow measuring's replays can leave an output above max) is blocked / starved, not a wake.
        /// </summary>
        public WakeReason? CheckSlot(int s, long count, long applied = 0)
        {
            int max = Layout.Max[s];
            long slack = Slack[s];
            if ((applied < 0 && count < -slack) || (applied > 0 && count > (long)max + slack)) return WakeReason.Bounds;
            if (RecoverCheck(s, count)) return WakeReason.Regime;
            // regime: the condition must hold RegimeTicks consecutive ticks (a single big ship load does not wake it)
            bool regime = max > 0 && ((Class[s] == SlotClass.Low && count * 2 > max) || (Class[s] == SlotClass.High && count * 2 < max));
            if (!regime) { RegimeRun[s] = 0; return null; }
            if (++RegimeRun[s] >= Opt.RegimeTicks) return WakeReason.Regime;
            return null;
        }

        // ================================================================== back-pressure throttle (frozen)
        // Banks (models B..E): an output's gain that did not fit and an input's take the slot could not give are owed and paid
        // first when there is room / stock; a slot is blocked / starved only when its bank is at its cap (|rate| x SlackTicks).
        // Model A has no banks: blocked = full this tick, starved = empty this tick.
        // Count-weighted (A, B): b_i = (P_b - P_b,i) / (P + R), s_i = (N_s - N_s,i) / N (R = N with research hash);
        //   output x (1 - s_i), input x (1 - b_i)(1 - s_i); statistics, hash, power x (1 - b)(1 - s) for every item.
        // Availability (C, D): a_j = taken / wanted of input item j (EMA) while it owes takes; alpha_i = min over j != i;
        //   output x alpha_i, input x (1 - b_i) alpha_i; consumption statistics follow what was taken, the rest x (1 - b) alpha.
        //   D: item j limits only if its measured empty share < DSigma and one of its slots is now empty longer than the
        //   longest empty run seen while measuring.
        // E: factor 1 (blocked / starved slots at their cap 0); statistics unscaled.
        // Catch-up (CatchUp on): Raise from beta / sigma, all models.
        public const long Q = 4096;
        public const double EmaLambda = 1.0 / 600;
        public long[] SlotFactor;                   // per slot, this tick, Q units
        public long StatFactor = Q;
        public double CurB, CurS;                   // b and s (A, B) or 1 - alpha (C, D)
        public double CurP, CurPb, CurN, CurNs;     // per Den ticks (EffNum units)
        public double Raise = 1, Alpha = 1;
        public int TopSlot = -1;                    // the largest blocked / starved slot this tick
        public int BindingItem = -1;                // C, D: item id that sets alpha (-1 none)
        public bool[] Throttled;                    // per slot: blocked or starved this tick
        public long[] Bank, IncBank;
        public long[] Cap;                          // bank beyond which a slot counts as blocked / starved: |rate| x SlackTicks
        public double[] Beta, Sigma, LevelAvg;      // per slot, from the measured windows
        public long[] MaxEmptyRunSlot;              // per slot, measured
        public long[] EmptyRun;                     // per slot, now
        public int[] BankRun;                       // per slot: consecutive ticks the bank was at / over its cap
        public double Adapt = 1;                    // model F: activity factor a
        public double AdaptCeil;                    // model F: ceiling of a (0 = not computed yet)
        public int AdaptDownRun, AdaptUpRun, AdaptLowRun;
        public int AdaptDownSteps, AdaptUpSteps;    // diagnostics
        public double[] GainE, RateOut;             // per item: output applied in the last tick, measured output rate a tick
        double[] lastTaken;                         // per item: input applied in the last tick
        bool[] overOut, overIn;                     // per item: a slot of it is at its bank cap (output / input)
        double[] gainTick;
        public double[] TakenE, WantE;              // per item: EMA of taken / wanted input a tick
        public double[] RateIn;                     // per item: measured input rate a tick
        public double[] AlphaNotItem;               // per item: alpha_i of the last tick
        public double[] SigmaItem;                  // per item: measured empty share (input-flow weighted)
        public long[] MaxRunItem;                   // per item: longest measured empty run of its input slots
        public int ThrottleRun;
        public long ThrottleTicks;
        public double LossSum;
        public int[] ItemIdx;                       // per slot: index of its item among the planet's items
        public int[] ItemIds;                       // per item index: item id
        public Dictionary<int, int> ItemIndexOf;    // item id -> index
        double[] posI, posBI, negI, negSI, wantSlot, takenTick, wantTick;
        bool[] shortI;

        void InitThrottle()
        {
            int n = Layout.SlotCount;
            SlotFactor = new long[n];
            Throttled = new bool[n];
            Bank = new long[n]; IncBank = new long[n]; Cap = new long[n]; EmptyRun = new long[n]; BankRun = new int[n];
            if (Beta == null || Beta.Length != n) { Beta = new double[n]; Sigma = new double[n]; LevelAvg = new double[n]; }
            if (MaxEmptyRunSlot == null || MaxEmptyRunSlot.Length != n) MaxEmptyRunSlot = new long[n];
            for (int s = 0; s < n; s++) Cap[s] = EffNum != null && Den > 0 ? Math.Max(64, Math.Abs(EffNum[s]) * Opt.SlackTicks / Den) : 64;
            ItemIdx = new int[n];
            ItemIndexOf = new Dictionary<int, int>();
            var ids = new List<int>();
            for (int s = 0; s < n; s++)
            {
                if (!ItemIndexOf.TryGetValue(Layout.ItemId[s], out int i)) { i = ItemIndexOf.Count; ItemIndexOf[Layout.ItemId[s]] = i; ids.Add(Layout.ItemId[s]); }
                ItemIdx[s] = i;
            }
            ItemIds = ids.ToArray();
            int m = ItemIndexOf.Count;
            posI = new double[m]; posBI = new double[m]; negI = new double[m]; negSI = new double[m];
            wantSlot = new double[n]; takenTick = new double[m]; wantTick = new double[m]; shortI = new bool[m];
            RateIn = new double[m]; TakenE = new double[m]; WantE = new double[m]; AlphaNotItem = new double[m];
            SigmaItem = new double[m]; MaxRunItem = new long[m];
            GainE = new double[m]; RateOut = new double[m]; overOut = new bool[m]; overIn = new bool[m]; gainTick = new double[m]; lastTaken = new double[m];
            for (int s = 0; s < n; s++) if (EffNum != null && EffNum[s] > 0 && Den > 0) RateOut[ItemIdx[s]] += (double)EffNum[s] / Den;
            for (int i = 0; i < m; i++) GainE[i] = RateOut[i];
            for (int s = 0; s < n; s++) if (EffNum != null && EffNum[s] < 0 && Den > 0) lastTaken[ItemIdx[s]] += -(double)EffNum[s] / Den;
            for (int s = 0; s < n; s++)
                if (EffNum != null && EffNum[s] < 0 && Den > 0)
                {
                    int it = ItemIdx[s];
                    RateIn[it] += -(double)EffNum[s] / Den;
                    SigmaItem[it] += Sigma[s] * -(double)EffNum[s];
                    MaxRunItem[it] = Math.Max(MaxRunItem[it], MaxEmptyRunSlot[s]);
                }
            for (int i = 0; i < m; i++) { TakenE[i] = RateIn[i]; WantE[i] = RateIn[i]; AlphaNotItem[i] = 1; if (RateIn[i] > 0) SigmaItem[i] /= RateIn[i] * Den; }
            for (int s = 0; s < n; s++) SlotFactor[s] = Q;
            Adapt = 1; AdaptCeil = 0; AdaptDownRun = AdaptUpRun = AdaptLowRun = 0; AdaptDownSteps = AdaptUpSteps = 0;
            PoolSlots = null; PoolAcc = null;   // model G: pools are built on the first step
            StatFactor = Q; CurB = CurS = 0; Raise = 1; Alpha = 1; ThrottleRun = 0; ThrottleTicks = 0; LossSum = 0; TopSlot = -1; BindingItem = -1;
        }

        /// <summary>Per-item measured empty share and longest empty run (after Sigma / MaxEmptyRunSlot were restored).</summary>
        internal void RecomputeItemTables()
        {
            Array.Clear(SigmaItem, 0, SigmaItem.Length); Array.Clear(MaxRunItem, 0, MaxRunItem.Length);
            for (int s = 0; s < Layout.SlotCount; s++)
                if (EffNum[s] < 0)
                {
                    int it = ItemIdx[s];
                    SigmaItem[it] += Sigma[s] * -(double)EffNum[s];
                    MaxRunItem[it] = Math.Max(MaxRunItem[it], MaxEmptyRunSlot[s]);
                }
            for (int i = 0; i < SigmaItem.Length; i++) if (RateIn[i] > 0) SigmaItem[i] /= RateIn[i] * Den;
        }

        /// <summary>Shadow mode: start the model again from the real stock (after a wake the variant would have taken).</summary>
        public void ResetVirtual()
        {
            int n = Layout.SlotCount;
            Array.Clear(Bank, 0, n); Array.Clear(IncBank, 0, n); Array.Clear(EmptyRun, 0, n); Array.Clear(RegimeRun, 0, n); Array.Clear(BankRun, 0, n);
            for (int i = 0; i < TakenE.Length; i++) { TakenE[i] = RateIn[i]; WantE[i] = RateIn[i]; GainE[i] = RateOut[i]; lastTaken[i] = RateIn[i]; }
            ThrottleRun = 0; ThrottleTicks = 0; LossSum = 0;
            Adapt = 1; AdaptDownRun = AdaptUpRun = AdaptLowRun = 0;
            ResetPools();
        }

        /// <summary>Model F: ceiling of a = min(AdaptMax, 1 / (1 - largest measured full share of an output)).</summary>
        void ComputeAdaptCeil()
        {
            double bmax = 0;
            for (int s = 0; s < Layout.SlotCount; s++) if (EffNum[s] > 0 && Beta != null && s < Beta.Length) bmax = Math.Max(bmax, Beta[s]);
            AdaptCeil = bmax >= 1 ? Opt.AdaptMax : Math.Min(Opt.AdaptMax, 1 / (1 - bmax));
            if (AdaptCeil < 1) AdaptCeil = 1;
        }

        /// <summary>Slots with a non-zero rate (count, inc or mineral) or bank: the only ones the freeze moves (fast path).</summary>
        public int[] ActiveSlots;
        public bool[] IsActiveSlot;
        /// <summary>Active slots plus the low / high ones (regime counters), ascending: what the fast path steps.</summary>
        public int[] StepSlots;

        public void BuildActiveSlots()
        {
            int n = Layout.SlotCount;
            if (Pooled && PoolSlots == null) BuildPools();
            IsActiveSlot = new bool[n];
            var list = new List<int>(); var step = new List<int>();
            for (int s = 0; s < n; s++)
            {
                int so = Layout.SlotStation[s];
                bool a = NumCount[s] != 0 || NumInc[s] != 0 || Bank[s] != 0 || IncBank[s] != 0 || AccCount[s] != 0 || AccInc[s] != 0 || (Pooled && IsPooled[s])
                         || (Layout.StoreIndex[s] == 0 && Layout.VeinCollector[so] && (NumMineral[so] != 0 || AccMineral[so] != 0));
                IsActiveSlot[s] = a;
                if (a) list.Add(s);
                if (a || Class[s] != SlotClass.Mid) step.Add(s);
            }
            ActiveSlots = list.ToArray();
            StepSlots = step.ToArray();
        }

        static double Share(double num, double den) => den > 0 ? Math.Min(1, Math.Max(0, num / den)) : 0;
        bool Banked => Opt.Model != FreezeModel.A;

        public void ComputeThrottle(long[] count) => ComputeThrottle(count, null);

        /// <summary><paramref name="slots"/>: the slots to look at (null = all; slots with rate 0 change nothing).</summary>
        public void ComputeThrottle(long[] count, int[] slots)
        {
            int n = Layout.SlotCount;
            int ns = slots?.Length ?? n;
            var model = Opt.Model;
            Array.Clear(posI, 0, posI.Length); Array.Clear(posBI, 0, posBI.Length); Array.Clear(negI, 0, negI.Length); Array.Clear(negSI, 0, negSI.Length);
            Array.Clear(shortI, 0, shortI.Length);
            Array.Clear(overOut, 0, overOut.Length); Array.Clear(overIn, 0, overIn.Length);
            double P = 0, Pb = 0, N = 0, Ns = 0, topFlow = 0, G = 0, H = 0;
            bool outEmpty = true, pinnedRoom = false;
            TopSlot = -1;
            for (int x = 0; x < ns; x++)
            {
                int s = slots == null ? x : slots[x];
                long e = EffNum[s];
                int it = ItemIdx[s];
                Throttled[s] = false;
                if (e > 0)
                {
                    P += e; posI[it] += e;
                    if (Bank[s] > 0) outEmpty = false;
                    if (Beta[s] > 0 && count != null && count[s] < Layout.Max[s]) pinnedRoom = true;
                    bool blocked = Banked ? Bank[s] >= Cap[s] : count[s] >= Layout.Max[s];
                    if (blocked) { Pb += e; posBI[it] += e; Throttled[s] = true; overOut[it] = true; if (e > topFlow) { topFlow = e; TopSlot = s; } }
                    else if (Opt.CatchUp && Beta[s] > 0 && count != null && count[s] < LevelAvg[s]) G += e * (Math.Min(2, 1 / Math.Max(1e-9, 1 - Beta[s])) - 1);
                }
                else if (e < 0)
                {
                    N += -e; negI[it] += -e;
                    EmptyRun[s] = count != null && count[s] <= 0 ? EmptyRun[s] + 1 : 0;
                    if (Bank[s] < 0 && (model != FreezeModel.D || EmptyRun[s] > MaxRunItem[it])) shortI[it] = true;
                    bool starved = Banked ? -Bank[s] >= Cap[s] : count[s] <= 0;
                    if (starved) { Ns += -e; negSI[it] += -e; Throttled[s] = true; overIn[it] = true; if (-e > topFlow) { topFlow = -e; TopSlot = s; } }
                    else if (Opt.CatchUp && Sigma[s] > 0 && count != null && count[s] > LevelAvg[s]) H += -e * (Math.Min(2, 1 / Math.Max(1e-9, 1 - Sigma[s])) - 1);
                }
            }
            Raise = Opt.CatchUp ? Math.Min(2, Math.Max(1 + (P > 0 ? G / P : 0), 1 + (N > 0 ? H / N : 0))) : 1;
            if (model == FreezeModel.F)
            {
                if (AdaptCeil <= 0) ComputeAdaptCeil();
                if (Pb > 0 || Ns > 0)
                {   // an output bank at its cap or an input bank at its cap: a falls one step per AdaptTicks such ticks since the last up tick
                    AdaptUpRun = 0;
                    if (++AdaptDownRun >= Opt.AdaptTicks) { AdaptDownRun = 0; if (Adapt > 0) { Adapt = Math.Max(0, Adapt - Opt.AdaptStep); AdaptDownSteps++; } }
                }
                else if (outEmpty && pinnedRoom)
                {   // every output bank empty and an output pinned while measured has room: a rises one step per AdaptTicks CONSECUTIVE such ticks (the room a ship load leaves for a while is no reason)
                    AdaptDownRun = 0;
                    if (++AdaptUpRun >= Opt.AdaptTicks) { AdaptUpRun = 0; if (Adapt < AdaptCeil) { Adapt = Math.Min(AdaptCeil, Adapt + Opt.AdaptStep); AdaptUpSteps++; } }
                }
                else AdaptUpRun = 0;   // the overflow count is kept: a ship load that briefly frees an output does not undo it
                AdaptLowRun = Adapt < Opt.AdaptWakeLow - 1e-9 ? AdaptLowRun + 1 : 0;
            }
            bool research = MeasuredHash > 0;   // research is an output that never blocks: weight N
            double denB = P + (research ? N : 0);
            double a1 = 1, a2 = 1; int a1Item = -1;
            if (model == FreezeModel.C || model == FreezeModel.D)
            {
                for (int i = 0; i < negI.Length; i++)
                {
                    if (negI[i] <= 0 || negI[i] < Opt.CriticalMinShare * N || !shortI[i]) continue;   // an item that keeps up: 1
                    if (model == FreezeModel.D && SigmaItem[i] >= Opt.DSigma) continue;              // it was often empty while measured
                    double a = WantE[i] > 1e-12 ? Math.Min(1, TakenE[i] / WantE[i]) : 1;
                    if (a < a1) { a2 = a1; a1 = a; a1Item = i; }
                    else if (a < a2) a2 = a;
                }
            }
            Alpha = a1;
            BindingItem = a1Item >= 0 ? ItemIds[a1Item] : -1;
            for (int i = 0; i < AlphaNotItem.Length; i++) AlphaNotItem[i] = i == a1Item ? a2 : a1;
            for (int x = 0; x < ns; x++)
            {
                int s = slots == null ? x : slots[x];
                long e = EffNum[s];
                int it = ItemIdx[s];
                double f;
                wantSlot[s] = 0;
                double bi = Share(Pb - posBI[it], denB);
                switch (model)
                {
                    case FreezeModel.A:
                    case FreezeModel.B:
                        {
                            double si = Share(Ns - negSI[it], N);
                            if (e > 0) f = Throttled[s] ? 0 : Raise * (1 - si);
                            else if (e < 0) { double want = Raise * (1 - bi) * (1 - si); wantSlot[s] = want; f = Throttled[s] ? 0 : want; }
                            else f = 1;
                            break;
                        }
                    case FreezeModel.E:
                    case FreezeModel.F:
                    case FreezeModel.G:
                    case FreezeModel.H:
                        {
                            double r = model == FreezeModel.F ? Raise * Adapt : Raise;
                            if (e > 0) f = Throttled[s] ? 0 : r;
                            else if (e < 0) { wantSlot[s] = r; f = Throttled[s] ? 0 : r; }
                            else f = 1;
                            break;
                        }
                    default:
                        {
                            double aNot = AlphaNotItem[it];
                            if (e > 0) f = Throttled[s] ? 0 : Raise * aNot;
                            else if (e < 0) { double want = Raise * (1 - bi) * aNot; wantSlot[s] = want; f = Throttled[s] ? 0 : want; }
                            else f = 1;
                            break;
                        }
                }
                SlotFactor[s] = (long)Math.Round(f * Q);
            }
            if (TopSlot < 0 && a1Item >= 0 && Alpha < 1)
            {
                long worst = 0;
                for (int x = 0; x < ns; x++) { int s = slots == null ? x : slots[x]; if (ItemIdx[s] == a1Item && EffNum[s] < 0 && Bank[s] < worst) { worst = Bank[s]; TopSlot = s; } }
            }
            CurP = P; CurPb = Pb; CurN = N; CurNs = Ns;
            CurB = Share(Pb, denB);
            switch (model)
            {
                case FreezeModel.A:
                case FreezeModel.B:
                    CurS = Share(Ns, N);
                    StatFactor = (long)Math.Round(Raise * (1 - CurB) * (1 - CurS) * Q);
                    break;
                case FreezeModel.E:
                case FreezeModel.G:
                case FreezeModel.H:
                    CurS = 0;
                    StatFactor = (long)Math.Round(Raise * Q);
                    break;
                case FreezeModel.F:
                    CurS = 0;
                    StatFactor = (long)Math.Round(Raise * Adapt * Q);
                    break;
                default:
                    CurS = 1 - Alpha;
                    StatFactor = (long)Math.Round(Raise * (1 - CurB) * Alpha * Q);
                    break;
            }
            Array.Clear(takenTick, 0, takenTick.Length); Array.Clear(wantTick, 0, wantTick.Length); Array.Clear(gainTick, 0, gainTick.Length);
        }

        /// <summary>Model activity of the last tick (statistics factor of products / hash).</summary>
        public double Activity => (double)StatFactor / Q;

        /// <summary>Which item / slot sets b and s now (for wake details and FreezeRead).</summary>
        public string ThrottleCause()
        {
            var sb = new System.Text.StringBuilder();
            if (CurB > 0)
            {
                int best = -1; long bf = 0;
                for (int s = 0; s < Layout.SlotCount; s++) if (Throttled[s] && EffNum[s] > bf) { bf = EffNum[s]; best = s; }
                if (best >= 0) sb.Append($"b {CurB:0.###} from item {Layout.ItemId[best]} (station {Layout.StationIds[Layout.SlotStation[best]]} slot {Layout.StoreIndex[best]})");
            }
            if (CurS > 0)
            {
                if (sb.Length > 0) sb.Append("; ");
                if (BindingItem >= 0)
                {
                    int s0 = TopSlot >= 0 && Layout.ItemId[TopSlot] == BindingItem ? TopSlot : -1;
                    sb.Append($"s {CurS:0.###} from item {BindingItem}" + (s0 >= 0 ? $" (station {Layout.StationIds[Layout.SlotStation[s0]]} slot {Layout.StoreIndex[s0]})" : ""));
                }
                else
                {
                    int best = -1; long sf = 0;
                    for (int s = 0; s < Layout.SlotCount; s++) if (Throttled[s] && -EffNum[s] > sf) { sf = -EffNum[s]; best = s; }
                    sb.Append($"s {CurS:0.###}" + (best >= 0 ? $" from item {Layout.ItemId[best]} (station {Layout.StationIds[Layout.SlotStation[best]]} slot {Layout.StoreIndex[best]})" : ""));
                }
            }
            return sb.ToString();
        }

        /// <summary>
        /// One frozen tick on the slot stocks <paramref name="count"/> / <paramref name="inc"/> (the real ones or shadow ones):
        /// throttle, exact carry, banks, clamps to [0, max], regime / bounds counters. Writes the change of each looked-at slot
        /// into <paramref name="applied"/> / <paramref name="appliedInc"/> (the caller applies it). Returns the first wake.
        /// <paramref name="slots"/>: null = all slots; otherwise ascending slot list, where slots not in IsActiveSlot are only checked.
        /// </summary>
        public WakeReason? Step(long[] count, long[] inc, long[] applied, long[] appliedInc, int[] slots, out int wakeSlot)
        {
            wakeSlot = -1;
            WakeReason? wake = null;
            ComputeThrottle(count, slots == null ? null : ActiveSlots);
            bool pooled = Pooled;
            if (pooled) { PoolOverFlags(); StepPools(count, inc, applied, appliedInc, ref wake, ref wakeSlot); }
            long denQ = Den * Q;
            int ns = slots?.Length ?? Layout.SlotCount;
            for (int x = 0; x < ns; x++)
            {
                int s = slots == null ? x : slots[x];
                if (pooled && IsPooled[s])
                {   // moved by its pool; only the per-slot safety net here
                    var rb = CheckBounds(s, count[s] + applied[s], applied[s]);
                    if (wake == null && rb.HasValue) { wake = rb; wakeSlot = s; }
                    continue;
                }
                applied[s] = 0; appliedInc[s] = 0;
                if (slots != null && !IsActiveSlot[s])
                {
                    var r0 = CheckSlot(s, count[s], 0);
                    if (wake == null && r0.HasValue) { wake = r0; wakeSlot = s; }
                    continue;
                }
                int so = Layout.SlotStation[s];
                long fq = SlotFactor[s];
                long q = Carry(ref AccCount[s], NumCount[s] * fq, denQ);
                long qi = Carry(ref AccInc[s], NumInc[s] * fq, denQ);
                if (Layout.StoreIndex[s] == 0 && Layout.VeinCollector[so]) q += Carry(ref AccMineral[so], NumMineral[so] * fq, denQ);
                long due = Banked ? q + Bank[s] : q, incDue = Banked ? qi + IncBank[s] : qi;
                long a = due;
                if (due > 0) a = Math.Min(due, Math.Max(0, Layout.Max[s] - count[s]));
                else if (due < 0) a = Math.Max(due, -Math.Max(0, count[s]));
                long ia;
                if (a < 0 || (a == 0 && NumCount[s] < 0))
                {   // items leave: they take the slot's own points (TakeInc); nothing owed in points
                    ia = -TakeInc(inc[s], count[s], -a);
                    if (Banked) { Bank[s] = due - a; IncBank[s] = 0; }
                }
                else if (ArrivalRatio(s))
                {   // items arrive at a slot that also lost items while measured: the arrival ratio
                    ia = Arrive(ref AccArr[s], a, NumInCount[s], NumInInc[s]);
                    if (Banked) { Bank[s] = due - a; IncBank[s] = 0; }
                }
                else
                {   // items arrive: points in the measured ratio, exact over the frozen period
                    ia = due != 0 ? incDue * a / due : incDue;
                    if (ia < -inc[s]) ia = -Math.Max(0, inc[s]);   // points without items: never below 0 (the clamp would make them)
                    if (Banked) { Bank[s] = due - a; IncBank[s] = incDue - ia; }
                }
                applied[s] = a; appliedInc[s] = ia;
                RecordApplied(s, a);
                var r = CheckSlot(s, count[s] + a, a);
                if (wake == null && r.HasValue) { wake = r; wakeSlot = s; }
                // model E: a bank that stays at its cap = the output cannot be delivered / the input does not arrive any more
                // (the throttle models B..D throttle instead; they are kept for the shadow tool)
                if (Opt.Model == FreezeModel.E && EffNum[s] != 0 && Math.Abs(Bank[s]) >= Cap[s]) { if (++BankRun[s] >= Opt.RegimeTicks && wake == null) { wake = WakeReason.Bank; wakeSlot = s; } }
                else BankRun[s] = 0;
            }
            // model F: the Bank wake only when a stayed below AdaptWakeLow for RegimeTicks
            if (Opt.Model == FreezeModel.F && AdaptLowRun >= Opt.RegimeTicks && wake == null) { wake = WakeReason.Bank; wakeSlot = TopSlot; }
            EndApply();
            return wake;
        }

        /// <summary>FrozenEnd: slot <paramref name="s"/> really moved <paramref name="applied"/> this tick (banks included).</summary>
        /// <paramref name="dir"/>: 1 = moved as output, -1 = as input, 0 = by the slot's own measured sign. Pools pass their
        /// direction (1.0.1): a member that joined by its ports (own rate 0) or a slot in both pools was counted by its
        /// own sign, so with one tower full (statistics then follow what moved) the output read too low.
        public void RecordApplied(int s, long applied, int dir = 0)
        {
            int it = ItemIdx[s];
            if (dir == 0) dir = EffNum[s] > 0 ? 1 : EffNum[s] < 0 ? -1 : 0;
            if (dir > 0) { gainTick[it] += applied; return; }
            if (dir == 0) return;
            takenTick[it] += -applied;
            if (EffNum[s] < 0) wantTick[it] += wantSlot[s] * -(double)EffNum[s] / Den;
        }

        /// <summary>FrozenEnd, after all slots: the availability EMAs.</summary>
        public void EndApply()
        {
            for (int i = 0; i < TakenE.Length; i++)
            {
                TakenE[i] += EmaLambda * (takenTick[i] - TakenE[i]);
                WantE[i] += EmaLambda * (wantTick[i] - WantE[i]);
                GainE[i] = gainTick[i];
                lastTaken[i] = takenTick[i];
            }
        }

        /// <summary>Statistics factor (Q units) of item <paramref name="itemId"/>; consumption follows what was taken of it.</summary>
        public long ItemStatFactor(int itemId, bool consumption)
        {
            if (ItemIndexOf == null || !ItemIndexOf.TryGetValue(itemId, out int it)) return StatFactor;
            return ItemStatFactorIdx(it, consumption);
        }

        public long ItemStatFactorIdx(int it, bool consumption)
        {
            if (it >= 0 && (Opt.Model == FreezeModel.E || Opt.Model == FreezeModel.F || Opt.Model == FreezeModel.G || Opt.Model == FreezeModel.H))
            {
                // E: statistics as measured, except an item with a slot at its bank cap registers what really moved in the
                // last tick (its station flow against the measured one), so nothing is reported that did not move
                if (!consumption && overOut != null && overOut[it] && RateOut[it] > 0) return (long)Math.Round(Math.Min(64, GainE[it] / RateOut[it]) * Q);
                if (consumption && overIn != null && overIn[it] && RateIn[it] > 0) return (long)Math.Round(Math.Min(64, lastTaken[it] / RateIn[it]) * Q);
                return StatFactor;
            }
            if (it < 0 || Opt.Model == FreezeModel.A || Opt.Model == FreezeModel.B || Opt.Model == FreezeModel.E) return StatFactor;
            if (consumption && RateIn[it] > 0) return (long)Math.Round(Math.Min(4, TakenE[it] / RateIn[it]) * Q);
            return (long)Math.Round(Raise * (1 - CurB) * AlphaNotItem[it] * Q);
        }

        /// <summary>Fast statistics path: layout item index of every stat index (-1 none), and whether it has any average.</summary>
        public int[] StatItemIdx;
        public bool[] StatNonZero;
        long[] prodF, consF;

        public void BuildStatCache()
        {
            int n = StatItems?.Length ?? 0;
            StatItemIdx = new int[n]; StatNonZero = new bool[n];
            for (int i = 0; i < n; i++)
            {
                StatItemIdx[i] = ItemIndexOf != null && ItemIndexOf.TryGetValue(StatItems[i], out int it) ? it : -1;
                StatNonZero[i] = NumProd[i] != 0 || NumCons[i] != 0 || AccProd[i] != 0 || AccCons[i] != 0;
            }
            int m = ItemIndexOf?.Count ?? 0;
            prodF = new long[m]; consF = new long[m];
        }

        /// <summary>Per-item factors of this tick, once per item (same arithmetic as ItemStatFactorIdx).</summary>
        public void ComputeStatFactors(out long[] prod, out long[] cons)
        {
            for (int it = 0; it < prodF.Length; it++) { prodF[it] = ItemStatFactorIdx(it, false); consF[it] = ItemStatFactorIdx(it, true); }
            prod = prodF; cons = consF;
        }

        /// <summary>The largest blocked / starved slots this tick (by |rate|), with their rates per minute.</summary>
        public string TopThrottledText(int top = 3)
        {
            if (Throttled == null) return "";
            var list = new List<int>();
            for (int s = 0; s < Layout.SlotCount; s++) if (Throttled[s]) list.Add(s);
            list.Sort((a, b) => Math.Abs(EffNum[b]).CompareTo(Math.Abs(EffNum[a])));
            var parts = new List<string>();
            for (int k = 0; k < list.Count && k < top; k++)
            {
                int s = list[k];
                parts.Add($"{(EffNum[s] > 0 ? "blocked" : "starved")} station {Layout.StationIds[Layout.SlotStation[s]]} slot {Layout.StoreIndex[s]} item {Layout.ItemId[s]} {EffNum[s] * 3600.0 / Den:0.#}/min");
            }
            return string.Join("; ", parts.ToArray());
        }

        /// <summary>P, P_b, N, N_s per minute and b, s.</summary>
        public string FlowText() =>
            $"P {CurP * 3600 / Den:0.#} P_b {CurPb * 3600 / Den:0.#} N {CurN * 3600 / Den:0.#} N_s {CurNs * 3600 / Den:0.#} /min, b {CurB:0.####} s {CurS:0.####}";

        /// <summary>After applying: true when the throttle has persisted (wake reason Throttle).</summary>
        public bool ThrottlePersisted(out string why)
        {
            ThrottleTicks++;
            LossSum += 1 - (1 - CurB) * (1 - CurS);
            if (CurB > Opt.ThrottleWake || CurS > Opt.ThrottleWake) ThrottleRun++; else ThrottleRun = 0;
            why = "";
            if (ThrottleRun >= Opt.RegimeTicks) { why = $"sustained {ThrottleRun} ticks: {FlowText()}; {TopThrottledText()}"; return true; }
            double avg = LossSum / ThrottleTicks;
            if (ThrottleTicks >= Window && avg > Opt.ThrottleAvgWake) { why = $"average activity loss {avg:0.###} since the freeze: {FlowText()}; {TopThrottledText()}"; return true; }
            return false;
        }

        public double AverageLoss => ThrottleTicks > 0 ? LossSum / ThrottleTicks : 0;

        /// <summary>Averaged flow per minute of every item (all stations), largest |flow| first.</summary>
        public List<KeyValuePair<int, double>> TopItemsPerMinute(int top)
        {
            var d = new Dictionary<int, double>();
            if (NumCount == null || Den <= 0) return new List<KeyValuePair<int, double>>();
            for (int s = 0; s < Layout.SlotCount; s++)
            {
                int item = Layout.ItemId[s];
                if (item <= 0) continue;
                d.TryGetValue(item, out double v);
                d[item] = v + EffNum[s] * 3600.0 / Den;
            }
            var list = new List<KeyValuePair<int, double>>(d);
            list.Sort((a, b) => Math.Abs(b.Value).CompareTo(Math.Abs(a.Value)));
            if (list.Count > top) list.RemoveRange(top, list.Count - top);
            return list;
        }
    }
}
