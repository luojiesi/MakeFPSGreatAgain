using System;
using System.Collections.Generic;
using System.IO;

// PlanetFreeze fork: shadow validation. A factory that would be frozen keeps being simulated for real (Mode Shadow, in
// the working array every tick); each configured model variant runs the complete freeze model on VIRTUAL slot stocks,
// initialised from the real ones and driven by the real transport-window changes of every tick (ships, drones, PlanetMiner),
// and nothing of it is written to the game. Model and reality are accumulated per factory, variant and item.
namespace PlanetFreeze
{
    /// <summary>Shadow accumulators of one factory and one model variant.</summary>
    public sealed class ShadowAcc
    {
        public char Variant;
        public readonly Dictionary<int, double> RealFlow = new Dictionary<int, double>(), ModelFlow = new Dictionary<int, double>();
        public readonly Dictionary<int, double> RealProd = new Dictionary<int, double>(), ModelProd = new Dictionary<int, double>();
        public readonly Dictionary<int, double> RealCons = new Dictionary<int, double>(), ModelCons = new Dictionary<int, double>();
        public double RealHash, ModelHash, RealReq, ModelReq, LevelAbsSum, ActivitySum;
        public long LevelMax, LevelSamples, Ticks;
        /// <summary>Ticks this variant would have spent re-measuring after its would-be wakes (not frozen).</summary>
        public long DownTicks;
        public double AdaptSum;   // model F: sum of a over the ticks
        /// <summary>Per item: sum over its slots of |model - real| cumulative slot flow, and the summed |pool flow| (split error).</summary>
        public readonly Dictionary<int, double> SplitAbs = new Dictionary<int, double>(), SplitFlow = new Dictionary<int, double>();
        /// <summary>Receivers: response seen at the signature checks (min / max) and the reference the model compares with.</summary>
        public double CoefMin = double.MaxValue, CoefMax = double.MinValue, CoefRef;
        public long DysonChecks;
        /// <summary>G: per pool (item x 2 + 1 output / + 0 input): measured flow over the shadow ticks, real and model flow of its slots.</summary>
        public readonly Dictionary<long, double> PoolMeas = new Dictionary<long, double>(), PoolReal = new Dictionary<long, double>(), PoolModel = new Dictionary<long, double>();
        /// <summary>
        /// G diagnostics per pool key (sums over ticks): [0] ticks, [1] zero-room ticks, [2] dropped at the cap, [3] virtual pooled
        /// level, [4] real pooled level, [5] real transport delta, [6] items over max (virtual), [7] items below 0 (virtual),
        /// [8] bank, [9] max bank, [10] residual = real change - non-transport - transport (should be 0), [11] model applied.
        /// </summary>
        public readonly Dictionary<long, double[]> PoolDiag = new Dictionary<long, double[]>();
        /// <summary>Per item, slots outside its pools: [0] real non-transport flow, [1] transport, [2] model applied, [3] slots.</summary>
        public readonly Dictionary<int, double[]> OutsideDiag = new Dictionary<int, double[]>();
        public readonly int[] Wakes = new int[WakeReasons.Count];
        public string LastWake = "";

        public void Clear()
        {
            RealFlow.Clear(); ModelFlow.Clear(); RealProd.Clear(); ModelProd.Clear(); RealCons.Clear(); ModelCons.Clear();
            RealHash = ModelHash = RealReq = ModelReq = LevelAbsSum = ActivitySum = 0;
            LevelMax = LevelSamples = Ticks = DownTicks = 0; AdaptSum = 0;
            PoolMeas.Clear(); PoolReal.Clear(); PoolModel.Clear(); PoolDiag.Clear(); OutsideDiag.Clear();
            SplitAbs.Clear(); SplitFlow.Clear(); CoefMin = double.MaxValue; CoefMax = double.MinValue; CoefRef = 0; DysonChecks = 0;
            Array.Clear(Wakes, 0, Wakes.Length);
            LastWake = "";
        }

        internal static void Add(Dictionary<int, double> d, int key, double v)
        {
            if (v == 0) return;
            d.TryGetValue(key, out double o);
            d[key] = o + v;
        }
    }

    internal sealed class ShadowRun
    {
        public char Variant;
        public FreezeCore Core;
        public long[] V, VInc, Applied, AppliedInc;
        public FactoryProductionStat Stat;
        public ShadowAcc Acc;
        public double[] FlowModel, FlowReal;           // per core item index
        public double[] ProdModel, ProdReal, ConsModel, ConsReal;   // per stat index
        public long DownUntil;                         // would-be re-measuring until this tick
        public readonly Dictionary<long, int> BankRuns = new Dictionary<long, int>();   // would-be Bank wakes per pool key (G)
        public double[] CumModel, CumReal;             // per slot: cumulative model applied / real non-transport change
        public Dictionary<int, double> BaseAbs, BaseFlow;   // the accumulator's split values when this run started
        public Dictionary<long, double> BaseMeas, BaseReal, BaseModel;
        public long RunTicks;
        public double[][] Diag;          // per pool, as ShadowAcc.PoolDiag (since the last flush)
        public double[][] Outside;       // per core item index, as ShadowAcc.OutsideDiag
        public Func<int, double> OutsideDelta = s => 0;   // real non-transport change of a slot this tick
        public long[] ZeroRoom0, Dropped0;

        /// <summary>G: per-tick diagnostics after the model step.</summary>
        public void Diagnose(long[] real, long[] trans, long[] win)
        {
            var c = Core; var l = c.Layout;
            if (c.PoolSlots == null) return;
            int m = c.PoolSlots.Length;
            if (Diag == null || Diag.Length != m)
            {
                Diag = new double[m][]; for (int p = 0; p < m; p++) Diag[p] = new double[12];
                Outside = new double[c.ItemIds.Length][]; for (int i = 0; i < Outside.Length; i++) Outside[i] = new double[4];
                ZeroRoom0 = (long[])c.PoolZeroRoom.Clone(); Dropped0 = (long[])c.PoolDropped.Clone();
                for (int s = 0; s < l.SlotCount; s++) if (!c.IsPooled[s]) Outside[c.ItemIdx[s]][3]++;
            }
            for (int p = 0; p < m; p++)
            {
                var d = Diag[p];
                d[0]++;
                double lv = 0, lr = 0, tr = 0, over = 0, under = 0, res = 0, ap = 0;
                foreach (int s in c.PoolSlots[p])
                {
                    lv += V[s]; lr += real[s]; tr += trans[s]; ap += Applied[s];
                    if (V[s] > l.Max[s]) over += V[s] - l.Max[s];
                    if (V[s] < 0) under += -V[s];
                    res += trans[s] - win[s];   // transport outside the 1700..1800 window
                }
                d[3] += lv; d[4] += lr; d[5] += tr; d[6] += over; d[7] += under; d[10] += res; d[11] += ap;
                double b = Math.Abs(c.PoolBank[p]); d[8] += b; if (b > d[9]) d[9] = b;
            }
            for (int s = 0; s < l.SlotCount; s++)
            {
                if (c.IsPooled[s]) continue;
                var o = Outside[c.ItemIdx[s]];
                o[0] += OutsideDelta(s); o[1] += trans[s]; o[2] += Applied[s];
            }
        }

        void FlushDiag()
        {
            var c = Core;
            if (Diag == null || c.PoolSlots == null || Diag.Length != c.PoolSlots.Length) return;
            for (int p = 0; p < Diag.Length; p++)
            {
                long key = (long)c.PoolItem[p] * 2 + (c.PoolNum[p] > 0 ? 1 : 0);
                if (!Acc.PoolDiag.TryGetValue(key, out var a)) Acc.PoolDiag[key] = a = new double[12];
                var d = Diag[p];
                d[1] = c.PoolZeroRoom[p] - ZeroRoom0[p]; d[2] = c.PoolDropped[p] - Dropped0[p];
                ZeroRoom0[p] = c.PoolZeroRoom[p]; Dropped0[p] = c.PoolDropped[p];
                for (int k = 0; k < 12; k++) { if (k == 9) a[9] = Math.Max(a[9], d[9]); else a[k] += d[k]; }
                Array.Clear(d, 0, 12);
            }
            for (int i = 0; i < Outside.Length; i++)
            {
                if (Outside[i][3] == 0) continue;
                int id = c.ItemIds[i];
                if (!Acc.OutsideDiag.TryGetValue(id, out var a)) Acc.OutsideDiag[id] = a = new double[4];
                for (int k = 0; k < 3; k++) { a[k] += Outside[i][k]; Outside[i][k] = 0; }
                a[3] = Outside[i][3];
            }
        }

        /// <summary>Split error per item: sum |cum model - cum real| over its slots against the |summed real flow| of each pool.</summary>
        public void FlushSplit()
        {
            var c = Core; var l = c.Layout;
            var abs = new Dictionary<int, double>(); var flowOut = new Dictionary<int, double>(); var flowIn = new Dictionary<int, double>();
            for (int s = 0; s < l.SlotCount; s++)
            {
                if (c.NumCount[s] == 0) continue;
                int id = l.ItemId[s];
                ShadowAcc.Add(abs, id, Math.Abs(CumModel[s] - CumReal[s]));
                ShadowAcc.Add(c.NumCount[s] > 0 ? flowOut : flowIn, id, CumReal[s]);
            }
            Acc.SplitAbs.Clear(); Acc.SplitFlow.Clear();
            foreach (var kv in BaseAbs) Acc.SplitAbs[kv.Key] = kv.Value;
            foreach (var kv in BaseFlow) Acc.SplitFlow[kv.Key] = kv.Value;
            foreach (var kv in abs) ShadowAcc.Add(Acc.SplitAbs, kv.Key, kv.Value);
            foreach (var kv in flowOut) ShadowAcc.Add(Acc.SplitFlow, kv.Key, Math.Abs(kv.Value));
            foreach (var kv in flowIn) ShadowAcc.Add(Acc.SplitFlow, kv.Key, Math.Abs(kv.Value));
            if (c.PoolSlots == null || BaseMeas == null) return;
            Acc.PoolMeas.Clear(); Acc.PoolReal.Clear(); Acc.PoolModel.Clear();
            foreach (var kv in BaseMeas) Acc.PoolMeas[kv.Key] = kv.Value;
            foreach (var kv in BaseReal) Acc.PoolReal[kv.Key] = kv.Value;
            foreach (var kv in BaseModel) Acc.PoolModel[kv.Key] = kv.Value;
            for (int p = 0; p < c.PoolSlots.Length; p++)
            {
                long key = (long)c.PoolItem[p] * 2 + (c.PoolNum[p] > 0 ? 1 : 0);
                double re = 0, mo = 0;
                foreach (int s in c.PoolSlots[p]) { re += CumReal[s]; mo += CumModel[s]; }
                AddL(Acc.PoolMeas, key, (double)c.PoolNum[p] * RunTicks / c.Den); AddL(Acc.PoolReal, key, re); AddL(Acc.PoolModel, key, mo);
            }
        }

        static void AddL(Dictionary<long, double> d, long k, double v) { d.TryGetValue(k, out double o); d[k] = o + v; }

        public void Flush()
        {
            var c = Core;
            if (CumModel != null) FlushSplit();
            FlushDiag();
            for (int i = 0; i < FlowModel.Length; i++)
            {
                ShadowAcc.Add(Acc.ModelFlow, c.ItemIds[i], FlowModel[i]); ShadowAcc.Add(Acc.RealFlow, c.ItemIds[i], FlowReal[i]);
                FlowModel[i] = 0; FlowReal[i] = 0;
            }
            for (int i = 1; i < ProdModel.Length; i++)
            {
                int id = c.StatItems[i];
                if (id <= 0) continue;
                ShadowAcc.Add(Acc.ModelProd, id, ProdModel[i]); ShadowAcc.Add(Acc.RealProd, id, ProdReal[i]);
                ShadowAcc.Add(Acc.ModelCons, id, ConsModel[i]); ShadowAcc.Add(Acc.RealCons, id, ConsReal[i]);
                ProdModel[i] = ProdReal[i] = ConsModel[i] = ConsReal[i] = 0;
            }
        }
    }

    public partial class FactoryManager
    {
        /// <summary>Shadow accumulators by model variant (kept across re-measures until FreezeRead shadowreset).</summary>
        public readonly Dictionary<char, ShadowAcc> ShadowAccs = new Dictionary<char, ShadowAcc>();
        internal ShadowRun[] Shadows;
        long[] shPre, shPost, shPreInc, shPostInc, shReal, shRealInc, shTrans, shTransInc;
        long[] shWin, shPrevEnd, shPrevEndInc;   // transport inside the window; real slots at the last ShadowEnd
        long shPrevTick = -1;

        void StartShadows()
        {
            byte[] frozen;
            using (var ms = new MemoryStream()) { using (var w = new BinaryWriter(ms)) Core.WriteFrozen(w); frozen = ms.ToArray(); }
            var list = new List<ShadowRun>();
            int n = Core.Layout.SlotCount;
            foreach (char v in FreezeManager.ShadowVariantList)
            {
                if (!Enum.TryParse(v.ToString(), out FreezeModel model)) continue;
                var opt = FreezeManager.Options.Clone();
                opt.Model = model;
                FreezeCore core;
                using (var r = new BinaryReader(new MemoryStream(frozen))) core = FreezeCore.ReadFrozen(r, opt);
                core.StatItems = Core.StatItems;
                if (!ShadowAccs.TryGetValue(v, out var acc)) { acc = new ShadowAcc { Variant = v }; ShadowAccs[v] = acc; }
                var st = new FactoryProductionStat();
                st.Init();
                list.Add(new ShadowRun
                {
                    Variant = v, Core = core, Acc = acc, Stat = st,
                    V = new long[n], VInc = new long[n], Applied = new long[n], AppliedInc = new long[n],
                    FlowModel = new double[core.ItemIds.Length], FlowReal = new double[core.ItemIds.Length],
                    ProdModel = new double[core.StatItems.Length], ProdReal = new double[core.StatItems.Length],
                    ConsModel = new double[core.StatItems.Length], ConsReal = new double[core.StatItems.Length],
                    CumModel = new double[n], CumReal = new double[n],
                    BaseAbs = new Dictionary<int, double>(acc.SplitAbs), BaseFlow = new Dictionary<int, double>(acc.SplitFlow),
                    BaseMeas = new Dictionary<long, double>(acc.PoolMeas), BaseReal = new Dictionary<long, double>(acc.PoolReal), BaseModel = new Dictionary<long, double>(acc.PoolModel),
                });
            }
            shPre = new long[n]; shPost = new long[n]; shPreInc = new long[n]; shPostInc = new long[n];
            shReal = new long[n]; shRealInc = new long[n]; shTrans = new long[n]; shTransInc = new long[n];
            Shadows = list.ToArray();
            if (ReadRealSlots(shReal, shRealInc))
                foreach (var run in Shadows) { Array.Copy(shReal, run.V, n); Array.Copy(shRealInc, run.VInc, n); }
        }

        internal void StopShadows()
        {
            if (Shadows != null) foreach (var r in Shadows) r.Flush();
            Shadows = null;
        }

        internal void FlushShadows()
        {
            if (Shadows != null) foreach (var r in Shadows) r.Flush();
        }

        bool ReadRealSlots(long[] count, long[] inc)
        {
            var core = Core;
            if (core == null) return false;
            var l = core.Layout;
            var t = factory.transport;
            for (int s = 0; s < l.SlotCount; s++)
            {
                int id = l.StationIds[l.SlotStation[s]];
                var st = id < t.stationCursor ? t.stationPool[id] : null;
                int k = l.StoreIndex[s];
                if (st?.storage == null || k >= st.storage.Length || st.storage[k].itemId != l.ItemId[s]) return false;
                count[s] = st.storage[k].count; inc[s] = st.storage[k].inc;
            }
            return true;
        }

        /// <summary>Start / end of the transport window (task 1700 / after 1800): its change is what drives the virtual stocks.</summary>
        /// <summary>Real non-transport change of slot <paramref name="s"/> this tick (incl. a vein collector's mineral).</summary>
        public delegate double StationDeltaReader(int s);

        double DeltaOf(int s)
        {
            var l = Core.Layout;
            int so = l.SlotStation[s];
            var d = stationDataPool != null && l.StationIds[so] < stationDataPool.Length ? stationDataPool[l.StationIds[so]] : null;
            if (d == null || l.StoreIndex[s] >= d.deltaCount.Length) return 0;
            double v = d.deltaCount[l.StoreIndex[s]];
            if (l.StoreIndex[s] == 0 && l.VeinCollector[so]) v += d.MineralCount;
            return v;
        }

        internal void ShadowCapture(bool before)
        {
            if (Shadows == null) return;
            if (before) ReadRealSlots(shPre, shPreInc);
            else ReadRealSlots(shPost, shPostInc);
        }

        /// <summary>Statistics step of a Shadow factory (after ActiveEnd): run every variant one tick and accumulate.</summary>
        internal void ShadowEnd(FactoryProductionStat real)
        {
            if (Shadows == null || Core == null) return;
            if (!ReadRealSlots(shReal, shRealInc)) return;   // layout changed: the signature check wakes it
            var l = Core.Layout;
            int n = l.SlotCount;
            var t = factory.transport;
            long now = GameMain.gameTick;
            if (shWin == null || shWin.Length != n) { shWin = new long[n]; shPrevEnd = new long[n]; shPrevEndInc = new long[n]; shPrevTick = -1; }
            bool prev = shPrevTick == now - 1;
            for (int s = 0; s < n; s++)
            {
                // inside the 1700..1800 window (informational since 0.8.5)
                shWin[s] = shPost[s] - shPre[s];
                int so = l.SlotStation[s];
                var d = stationDataPool != null && l.StationIds[so] < stationDataPool.Length ? stationDataPool[l.StationIds[so]] : null;
                bool veinSlot = l.StoreIndex[s] == 0 && l.VeinCollector[so];
                if (veinSlot && d != null) shWin[s] -= d.MineralCount;   // the model replays the mineral itself
                if (prev && d != null && l.StoreIndex[s] < d.deltaCount.Length)
                {
                    // everything that is not belt flow: the whole tick's real change (last tick's end -> now) minus the belt
                    // deltas. Includes task 701 (a supplier's own vessels are loaded at dispatch, GalacticTransport, before
                    // FactoryBegin), which the window missed (shadow run 5: 72 % of 2603's pickups).
                    shTrans[s] = shReal[s] - shPrevEnd[s] - d.deltaCount[l.StoreIndex[s]] - (veinSlot ? d.MineralCount : 0);
                    shTransInc[s] = shRealInc[s] - shPrevEndInc[s] - d.deltaInc[l.StoreIndex[s]];
                }
                else { shTrans[s] = shWin[s]; shTransInc[s] = shPostInc[s] - shPreInc[s]; }
            }
            Array.Copy(shReal, shPrevEnd, n); Array.Copy(shRealInc, shPrevEndInc, n); shPrevTick = now;
            long realReq = HasReceivers ? (MeasuredReceiverReq >= 0 ? MeasuredReceiverReq : ReceiverRequest()) : 0;
            long tick = GameMain.gameTick;
            int[] pr = real.productRegister, cr = real.consumeRegister;
            // PlanetMiner registers its mining live in a frozen factory too: the model's statistics get the real mining
            minedBuf.Clear();
            bool mined = FreezeManager.TakeMined(factory.index, minedBuf);
            foreach (var run in Shadows)
            {
                var c = run.Core;
                for (int s = 0; s < n; s++) { run.V[s] += shTrans[s]; run.VInc[s] += shTransInc[s]; }
                // statistics first: in a frozen game the PrepareTick replacement (task 400) runs before the station step
                PrepareStatsFor(c, run.Stat, false);
                int[] mpr = run.Stat.productRegister, mcr = run.Stat.consumeRegister;
                var items = c.StatItems;
                for (int i = 1; i < items.Length; i++)
                {
                    int id = items[i];
                    if (id <= 0) continue;
                    if (!ExcludedProd(id))
                    {
                        long mi = 0;
                        if (mined) minedBuf.TryGetValue(id, out mi);
                        run.ProdModel[i] += mpr[id] + mi; run.ProdReal[i] += pr[id];
                    }
                    if (!ExcludedCons(id)) { run.ConsModel[i] += mcr[id]; run.ConsReal[i] += cr[id]; }
                }
                run.Acc.ModelHash += run.Stat.hashRegister; run.Acc.RealHash += real.hashRegister;
                if (c.NumDysonReq != 0 || realReq != 0)
                {
                    run.Acc.ModelReq += FreezeCore.Carry(ref c.AccDysonReq, c.NumDysonReq, c.Den);
                    run.Acc.RealReq += realReq;
                }
                var wake = c.Step(run.V, run.VInc, run.Applied, run.AppliedInc, null, out int ws);
                for (int s = 0; s < n; s++)
                {
                    run.V[s] += run.Applied[s];
                    run.VInc[s] += run.AppliedInc[s];
                    if (run.VInc[s] < 0) run.VInc[s] = 0;
                    int it = c.ItemIdx[s];
                    run.FlowModel[it] += run.Applied[s];
                    run.CumModel[s] += run.Applied[s];
                    int so = l.SlotStation[s];
                    var d = stationDataPool != null && l.StationIds[so] < stationDataPool.Length ? stationDataPool[l.StationIds[so]] : null;
                    if (d != null && l.StoreIndex[s] < d.deltaCount.Length)
                    {
                        run.FlowReal[it] += d.deltaCount[l.StoreIndex[s]];
                        run.CumReal[s] += d.deltaCount[l.StoreIndex[s]];
                        if (l.StoreIndex[s] == 0 && l.VeinCollector[so]) { run.FlowReal[it] += d.MineralCount; run.CumReal[s] += d.MineralCount; }
                    }
                    long diff = Math.Abs(run.V[s] - shReal[s]);
                    run.Acc.LevelAbsSum += diff; run.Acc.LevelSamples++;
                    if (diff > run.Acc.LevelMax) run.Acc.LevelMax = diff;
                }
                run.Acc.ActivitySum += c.Activity;
                run.OutsideDelta = DeltaOf;
                run.Diagnose(shReal, shTrans, shWin);
                run.Acc.AdaptSum += c.Adapt;
                run.RunTicks++;
                if (tick < run.DownUntil) run.Acc.DownTicks++;
                run.Acc.Ticks++;
                string note = "";
                if (c.ThrottlePersisted(out string why) && !wake.HasValue) { wake = WakeReason.Throttle; note = why + "; " + c.ThrottleCause(); }
                else if (wake.HasValue && ws >= 0) note = $"item {l.ItemId[ws]} station {l.StationIds[l.SlotStation[ws]]} slot {l.StoreIndex[ws]} model {run.V[ws]} real {shReal[ws]}";
                if (!wake.HasValue && HasReceivers && c.DysonSamples > 0 && (tick + Index) % SignaturePeriod == 0)
                {
                    var sph = SafeSphere();
                    if (sph != null)
                    {
                        SphereNow(sph, out double coef, out double gen);
                        double tol = c.Opt.DysonTol;
                        run.Acc.CoefMin = Math.Min(run.Acc.CoefMin, coef); run.Acc.CoefMax = Math.Max(run.Acc.CoefMax, coef); run.Acc.CoefRef = c.AvgDysonCoef; run.Acc.DysonChecks++;
                        if (Math.Abs(coef - c.AvgDysonCoef) > tol * Math.Max(c.AvgDysonCoef, 0.01) || (c.AvgDysonCoef < 0.999 && c.AvgDysonGen > 0 && Math.Abs(gen / c.AvgDysonGen - 1) > tol))
                        {
                            wake = WakeReason.Dyson; note = $"sphere response {coef:0.####} generation {gen:0} (frozen at {c.AvgDysonCoef:0.####} / {c.AvgDysonGen:0})";
                            // a real wake re-measures and takes the new sphere conditions: so does the variant (before 0.8.2 it
                            // kept the old reference and woke again at every check once the response had moved)
                            c.AvgDysonCoef = coef; c.AvgDysonGen = gen;
                        }
                    }
                }
                if (wake.HasValue && wake.Value == WakeReason.Bank && (c.Opt.Model == FreezeModel.G || c.Opt.Model == FreezeModel.H) && ws >= 0 && c.PoolOf != null && c.PoolOf[ws] >= 0)
                {
                    // the real path re-measures; with the factory's rates unchanged it refreezes quickly; after more than two such
                    // wakes of one pool in a row the pool is blocked (no wake). The shadow assumes the quick refreeze succeeds.
                    long key = c.PoolKey(c.PoolOf[ws]);
                    run.BankRuns.TryGetValue(key, out int br); run.BankRuns[key] = br + 1;
                    if (br + 1 >= BlockAfterRefreezes)
                    {
                        if (c.BlockedPoolKeys == null) c.BlockedPoolKeys = new HashSet<long>();
                        c.BlockedPoolKeys.Add(key); c.PoolBlocked[c.PoolOf[ws]] = true;
                    }
                }
                else if (wake.HasValue && wake.Value != WakeReason.Bank) run.BankRuns.Clear();
                if (wake.HasValue)
                {
                    run.Acc.Wakes[(int)wake.Value]++;
                    // a real wake would measure K windows again (none of these reasons refreezes quickly)
                    run.DownUntil = Math.Max(run.DownUntil, tick + (long)c.Opt.StableWindows * c.Opt.WindowTicks);
                    run.Acc.LastWake = $"{wake.Value} @{tick}: {note}";
                    Array.Copy(shReal, run.V, n); Array.Copy(shRealInc, run.VInc, n);   // the model starts again from reality
                    c.ResetVirtual();
                }
                if (run.Acc.Ticks % 600 == 0) run.Flush();
            }
        }
    }
}
