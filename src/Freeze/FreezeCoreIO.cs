using System;
using System.Collections.Generic;
using System.IO;

// PlanetFreeze fork: binary form of a FROZEN FreezeCore (state file, see FreezeState.cs). No game types.
namespace PlanetFreeze
{
    public sealed partial class FreezeCore
    {
        public const int IOVersion = 11, OldestIOVersion = 10;  // 9 (1.0.1): arrival count / points per slot and window; 10 (1.2.0): launches; 11 (1.4.0): boxes (appended)

        static void W(BinaryWriter w, long[] a) { w.Write(a?.Length ?? -1); if (a != null) foreach (long v in a) w.Write(v); }
        static void W(BinaryWriter w, int[] a) { w.Write(a?.Length ?? -1); if (a != null) foreach (int v in a) w.Write(v); }
        static void W(BinaryWriter w, double[] a) { w.Write(a?.Length ?? -1); if (a != null) foreach (double v in a) w.Write(v); }
        static double[] RD(BinaryReader r) { int n = Len(r); if (n < 0) return null; var a = new double[n]; for (int i = 0; i < n; i++) a[i] = r.ReadDouble(); return a; }
        static void W(BinaryWriter w, bool[] a) { w.Write(a?.Length ?? -1); if (a != null) foreach (bool v in a) w.Write(v); }

        const int MaxLen = 1 << 22;
        static int Len(BinaryReader r) { int n = r.ReadInt32(); if (n < -1 || n > MaxLen) throw new InvalidDataException("bad length " + n); return n; }
        static long[] RL(BinaryReader r) { int n = Len(r); if (n < 0) return null; var a = new long[n]; for (int i = 0; i < n; i++) a[i] = r.ReadInt64(); return a; }
        static int[] RI(BinaryReader r) { int n = Len(r); if (n < 0) return null; var a = new int[n]; for (int i = 0; i < n; i++) a[i] = r.ReadInt32(); return a; }
        static bool[] RB(BinaryReader r) { int n = Len(r); if (n < 0) return null; var a = new bool[n]; for (int i = 0; i < n; i++) a[i] = r.ReadBoolean(); return a; }

        /// <summary>Writes the frozen state: layout, windows, numerators, carries, classes, throttle, research points.</summary>
        public void WriteFrozen(BinaryWriter w)
        {
            if (NumCount == null) throw new InvalidOperationException("not frozen");
            w.Write(IOVersion);
            var l = Layout;
            W(w, l.StationIds); W(w, l.VeinCollector); W(w, l.SlotStation); W(w, l.StoreIndex); W(w, l.ItemId); W(w, l.Max);
            W(w, l.BeltIn); W(w, l.BeltOut);
            w.Write(WindowMult); w.Write(Opt.WindowTicks); w.Write(Den);
            W(w, NumCount); W(w, NumInc); W(w, NumWarp); W(w, NumMineral);
            W(w, AccCount); W(w, AccInc); W(w, AccWarp); W(w, AccMineral);
            W(w, Slack); W(w, EffNum);
            var cls = new int[Class.Length]; for (int i = 0; i < cls.Length; i++) cls[i] = (int)Class[i]; W(w, cls);
            W(w, MinSeen); W(w, MaxSeen);
            W(w, StatItems); W(w, NumProd); W(w, NumCons); W(w, AccProd); W(w, AccCons);
            W(w, NumPower); W(w, AccPower);
            w.Write(MeasuredHash); W(w, RegimeRun);
            w.Write(StatFactor); w.Write(CurB); w.Write(CurS); w.Write(ThrottleRun); w.Write(ThrottleTicks); w.Write(LossSum);
            w.Write(LowFlowFreeze);
            W(w, Bank); W(w, IncBank);
            W(w, Beta); W(w, Sigma); W(w, LevelAvg); W(w, TakenE); W(w, WantE);
            W(w, MaxEmptyRunSlot); W(w, EmptyRun);
            W(w, GainE);
            W(w, PoolAcc); W(w, PoolAccInc); W(w, PoolBank); W(w, PoolIncBank); W(w, PoolBankRun); W(w, PoolRegimeRun); W(w, PoolRot);
            w.Write(Adapt); w.Write(AdaptDownRun); w.Write(AdaptUpRun); w.Write(AdaptLowRun); w.Write(AdaptDownSteps); w.Write(AdaptUpSteps);
            w.Write(NumDysonReq); w.Write(AccDysonReq); w.Write(AvgDysonCoef); w.Write(AvgDysonGen); w.Write(DysonSamples);
            W(w, NumInCount); W(w, NumInInc); W(w, AccArr);
            W(w, NumSails); W(w, AccSails); w.Write(NumRockets); w.Write(AccRockets); w.Write(RocketBank); w.Write(NoTargetRun);
            w.Write(Recent.Count);
            foreach (var r in Recent)
            {
                W(w, r.Count); W(w, r.Inc); W(w, r.Level); W(w, r.MinCount); W(w, r.MaxCount); W(w, r.Warp); W(w, r.Mineral); W(w, r.FullTicks); W(w, r.EmptyTicks); W(w, r.MaxEmptyRun);
                w.Write(r.StatLength);
                var prod = new long[r.StatLength]; var cons = new long[r.StatLength];
                Array.Copy(r.Prod, prod, Math.Min(r.Prod.Length, r.StatLength)); Array.Copy(r.Cons, cons, Math.Min(r.Cons.Length, r.StatLength));
                W(w, prod); W(w, cons); W(w, r.Power);
                w.Write(r.DysonReq); w.Write(r.DysonCoefSum); w.Write(r.DysonGenSum); w.Write(r.DysonSamples);
                w.Write(r.ItemTotals?.Count ?? 0);
                if (r.ItemTotals != null) foreach (var kv in r.ItemTotals) { w.Write(kv.Key); w.Write(kv.Value); }
                W(w, r.InCount); W(w, r.InInc);
                W(w, r.Sails); w.Write(r.Rockets);
            }
            WriteBoxes(w);
        }

        /// <summary>Reads what <see cref="WriteFrozen"/> wrote; the options are the current ones (Den, numerators and carries are the stored ones).</summary>
        public static FreezeCore ReadFrozen(BinaryReader r, FreezeOptions opt)
        {
            int ver = r.ReadInt32();
            if (ver < OldestIOVersion || ver > IOVersion) throw new InvalidDataException("core version " + ver);
            var l = new SlotLayout
            {
                StationIds = RI(r), VeinCollector = RB(r), SlotStation = RI(r), StoreIndex = RI(r), ItemId = RI(r), Max = RI(r),
            };
            l.BeltIn = RB(r); l.BeltOut = RB(r);
            if ((l.BeltIn != null && l.BeltIn.Length != l.ItemId.Length) || (l.BeltOut != null && l.BeltOut.Length != l.ItemId.Length)) throw new InvalidDataException("ports");
            l.StationCount = l.StationIds.Length; l.SlotCount = l.ItemId.Length;
            if (l.VeinCollector.Length != l.StationCount || l.SlotStation.Length != l.SlotCount || l.StoreIndex.Length != l.SlotCount || l.Max.Length != l.SlotCount)
                throw new InvalidDataException("layout arrays");
            int mult = r.ReadInt32(); r.ReadInt32(); // stored window ticks (informative)
            var c = new FreezeCore(l, opt, mult);
            c.Den = r.ReadInt64();
            if (c.Den <= 0) throw new InvalidDataException("den");
            c.NumCount = RL(r); c.NumInc = RL(r); c.NumWarp = RL(r); c.NumMineral = RL(r);
            c.AccCount = RL(r); c.AccInc = RL(r); c.AccWarp = RL(r); c.AccMineral = RL(r);
            c.Slack = RL(r); c.EffNum = RL(r);
            var cls = RI(r); c.Class = new SlotClass[cls.Length]; for (int i = 0; i < cls.Length; i++) c.Class[i] = (SlotClass)cls[i];
            c.MinSeen = RL(r); c.MaxSeen = RL(r);
            c.StatItems = RI(r); c.NumProd = RL(r); c.NumCons = RL(r); c.AccProd = RL(r); c.AccCons = RL(r);
            var np = RL(r); var ap = RL(r); Array.Copy(np, c.NumPower, 6); Array.Copy(ap, c.AccPower, 6);
            c.MeasuredHash = r.ReadInt64(); c.RegimeRun = RI(r);
            foreach (var a in new Array[] { c.NumCount, c.NumInc, c.AccCount, c.AccInc, c.Slack, c.EffNum, c.Class, c.MinSeen, c.MaxSeen, c.RegimeRun })
                if (a == null || a.Length != l.SlotCount) throw new InvalidDataException("slot arrays");
            foreach (var a in new Array[] { c.NumWarp, c.NumMineral, c.AccWarp, c.AccMineral })
                if (a == null || a.Length != l.StationCount) throw new InvalidDataException("station arrays");
            int sl = c.StatItems.Length;
            foreach (var a in new Array[] { c.NumProd, c.NumCons, c.AccProd, c.AccCons })
                if (a == null || a.Length != sl) throw new InvalidDataException("stat arrays");
            c.InitThrottle();
            c.StatFactor = r.ReadInt64(); c.CurB = r.ReadDouble(); c.CurS = r.ReadDouble(); c.ThrottleRun = r.ReadInt32(); c.ThrottleTicks = r.ReadInt64(); c.LossSum = r.ReadDouble();
            c.LowFlowFreeze = r.ReadBoolean();
            var bank = RL(r); var ibank = RL(r);
            if (bank == null || ibank == null || bank.Length != l.SlotCount || ibank.Length != l.SlotCount) throw new InvalidDataException("banks");
            c.Bank = bank; c.IncBank = ibank;
            var beta = RD(r); var sigma = RD(r); var lvl = RD(r); var te = RD(r); var we = RD(r);
            if (beta?.Length != l.SlotCount || sigma?.Length != l.SlotCount || lvl?.Length != l.SlotCount || te?.Length != c.TakenE.Length || we?.Length != c.WantE.Length)
                throw new InvalidDataException("throttle arrays");
            c.Beta = beta; c.Sigma = sigma; c.LevelAvg = lvl; c.TakenE = te; c.WantE = we;
            var mer = RL(r); var er = RL(r);
            if (mer?.Length != l.SlotCount || er?.Length != l.SlotCount) throw new InvalidDataException("empty runs");
            c.MaxEmptyRunSlot = mer; c.EmptyRun = er;
            var ge = RD(r);
            if (ge?.Length != c.GainE.Length) throw new InvalidDataException("gain");
            c.GainE = ge;
            {
                var pa = RL(r); var pai = RL(r); var pb = RL(r); var pib = RL(r); var pbr = RI(r); var prr = RI(r); var pro = RI(r);
                if (pa != null && (pai?.Length != pa.Length || pb?.Length != pa.Length || pib?.Length != pa.Length || pbr?.Length != pa.Length || prr?.Length != pa.Length || pro?.Length != pa.Length))
                    throw new InvalidDataException("pools");
                c.PoolAcc = pa; c.PoolAccInc = pai; c.PoolBank = pb; c.PoolIncBank = pib; c.PoolBankRun = pbr; c.PoolRegimeRun = prr; c.PoolRot = pro;
            }
            c.Adapt = r.ReadDouble(); c.AdaptDownRun = r.ReadInt32(); c.AdaptUpRun = r.ReadInt32(); c.AdaptLowRun = r.ReadInt32(); c.AdaptDownSteps = r.ReadInt32(); c.AdaptUpSteps = r.ReadInt32();
            c.RecomputeItemTables();
            c.NumDysonReq = r.ReadInt64(); c.AccDysonReq = r.ReadInt64(); c.AvgDysonCoef = r.ReadDouble(); c.AvgDysonGen = r.ReadDouble(); c.DysonSamples = r.ReadInt32();
            c.NumInCount = RL(r); c.NumInInc = RL(r); c.AccArr = RL(r);
            foreach (var a in new Array[] { c.NumInCount, c.NumInInc, c.AccArr })
                if (a == null || a.Length != l.SlotCount) throw new InvalidDataException("arrival arrays");
            c.NumSails = RL(r); c.AccSails = RL(r); c.NumRockets = r.ReadInt64(); c.AccRockets = r.ReadInt64(); c.RocketBank = r.ReadInt64(); c.NoTargetRun = r.ReadInt32();
            if ((c.NumSails == null) != (c.AccSails == null) || (c.NumSails != null && c.NumSails.Length != c.AccSails.Length) || c.NumRockets < 0 || c.RocketBank < 0)
                throw new InvalidDataException("launches");
            int nw = r.ReadInt32();
            if (nw < 0 || nw > 64) throw new InvalidDataException("windows");
            for (int k = 0; k < nw; k++)
            {
                var w = new WindowRecord(l);
                w.Count = RL(r); w.Inc = RL(r); w.Level = RL(r); w.MinCount = RL(r); w.MaxCount = RL(r); w.Warp = RL(r); w.Mineral = RL(r); w.FullTicks = RL(r); w.EmptyTicks = RL(r); w.MaxEmptyRun = RL(r);
                int len = r.ReadInt32();
                var prod = RL(r); var cons = RL(r);
                if (len < 0 || prod.Length != len || cons.Length != len) throw new InvalidDataException("window stats");
                w.EnsureStat(len); Array.Copy(prod, w.Prod, len); Array.Copy(cons, w.Cons, len);
                var pw = RL(r); Array.Copy(pw, w.Power, 6);
                w.DysonReq = r.ReadInt64(); w.DysonCoefSum = r.ReadDouble(); w.DysonGenSum = r.ReadDouble(); w.DysonSamples = r.ReadInt32();
                int ni = r.ReadInt32();
                if (ni < 0 || ni > MaxLen) throw new InvalidDataException("item totals");
                w.ItemTotals = new Dictionary<int, long>();
                for (int i = 0; i < ni; i++) { int key = r.ReadInt32(); w.ItemTotals[key] = r.ReadInt64(); }
                w.InCount = RL(r); w.InInc = RL(r);
                if (w.InCount?.Length != l.SlotCount || w.InInc?.Length != l.SlotCount) throw new InvalidDataException("window arrival arrays");
                w.Sails = RL(r); w.Rockets = r.ReadInt64();
                foreach (var a in new Array[] { w.Count, w.Inc, w.Level, w.MinCount, w.MaxCount })
                    if (a == null || a.Length != l.SlotCount) throw new InvalidDataException("window slot arrays");
                c.Recent.Add(w);
            }
            c.FileVersion = ver;
            if (ver >= 11) c.ReadBoxes(r);
            return c;
        }

        /// <summary>Same stations, slots, items and maxima as <paramref name="other"/>.</summary>
        public static bool SameLayout(SlotLayout a, SlotLayout b, out string why)
        {
            why = "";
            if (a.SlotCount != b.SlotCount || a.StationCount != b.StationCount) { why = $"slots {a.SlotCount}/{b.SlotCount}, stations {a.StationCount}/{b.StationCount}"; return false; }
            for (int s = 0; s < a.StationCount; s++)
                if (a.StationIds[s] != b.StationIds[s] || a.VeinCollector[s] != b.VeinCollector[s]) { why = "station " + a.StationIds[s]; return false; }
            for (int s = 0; s < a.SlotCount; s++)
                if (a.SlotStation[s] != b.SlotStation[s] || a.StoreIndex[s] != b.StoreIndex[s] || a.ItemId[s] != b.ItemId[s] || a.Max[s] != b.Max[s])
                { why = $"slot {s} item {a.ItemId[s]}/{b.ItemId[s]} max {a.Max[s]}/{b.Max[s]}"; return false; }
            return true;
        }
    }
}
