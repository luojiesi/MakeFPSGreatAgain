using System;
using System.Collections.Generic;

// PlanetFreeze fork, model G: per-item pooling. The real planet shares one product over all its towers through belts and
// local drones; what is steady is the planet's total per item, not the split between towers. G keeps ONE averaged flow
// per item for its output slots (measured rate > 0) and ONE for its input slots (rate < 0) and hands each tick's amount
// out over the slots: outputs by free room, inputs by stock. What no slot can take / give is banked per pool.
namespace PlanetFreeze
{
    public sealed partial class FreezeCore
    {
        public int[] PoolOf;                 // per slot: its output pool (else its input pool), -1 = not pooled
        public int[] PoolOutOf, PoolInOf;    // per slot: output / input pool index or -1 (a slot can be in both: belt in and out)
        public bool[] IsPooled;              // per slot
        public int[][] PoolSlots;            // per pool: its slots, ascending
        public int[] PoolItem;               // per pool: item id
        public long[] PoolNum, PoolNumInc;   // per pool: summed numerators (per Den ticks)
        public long[] PoolAcc, PoolAccInc;   // per pool: carries
        public long[] PoolInCount, PoolInInc;   // output pools: summed arrival count / points of the members
        public long[] PoolBank, PoolIncBank, PoolCap;
        public int[] PoolBankRun, PoolRegimeRun, PoolRot;
        public sbyte[] PoolRecoverKind;      // 1.3.3: +1 input pool starved while measured, -1 output pool blocked
        public int[] PoolRecoverRun;
        public SlotClass[] PoolClass;        // pooled fill level class from the measured windows
        public long[] PoolZeroRoom, PoolDropped;   // diagnostics: ticks nothing could take / give, items dropped at the bank cap
        /// <summary>Pool keys (item x 2 + 1 out / + 0 in) that re-woke by Bank and refroze with the same rates more than twice in a row: no Bank wake for them.</summary>
        public HashSet<long> BlockedPoolKeys;
        public bool[] PoolBlocked;
        public long[] PoolBlockedTicks;      // ticks a blocked pool's bank was over half its cap (it would have woken)

        public long PoolKey(int p) => (long)PoolItem[p] * 2 + (PoolNum[p] > 0 ? 1 : 0);
        public long[] PoolMaxSum;            // per pool: summed slot max
        long[] wBuf, aBuf, iBuf;

        bool Pooled => Opt.Model == FreezeModel.G || Opt.Model == FreezeModel.H;
        /// <summary>Model H: each slot first gets its OWN measured share (as E), the pool only carries the shortfall.</summary>
        bool OwnFirst => Opt.Model == FreezeModel.H;
        public long[][] PoolOwnNum;          // per pool, per member: that slot's own measured numerator in the pool's direction (H)
        // ledger (diagnostics, every pooled model): cumulative signed amount the model applied, cumulative change of the
        // members' stock between two steps (transport: ships / drones), ticks stepped, stock after the last step
        public long[] PoolApplied, PoolTransport, PoolTicks, PoolLastAfter;
        long[] ownBuf;

        /// <summary>Builds the pools from the layout and the measured numerators (after Freeze / ReadFrozen).</summary>
        internal void BuildPools()
        {
            int n = Layout.SlotCount;
            PoolOf = new int[n]; PoolOutOf = new int[n]; PoolInOf = new int[n]; IsPooled = new bool[n];
            var key = new Dictionary<long, int>();
            var lists = new List<List<int>>();
            var items = new List<int>();
            var outs = new List<bool>();
            bool ports = Layout.BeltIn != null && Layout.BeltOut != null;
            // membership: with port data, every slot a belt can feed (station with an input port, slot holding the item) is in
            // the item's output pool, every slot an output port takes from is in its input pool; without it (old layouts):
            // the sign of the measured rate; a measured flow always counts. Vein-collector mineral slots stay per slot.
            for (int s = 0; s < n; s++)
            {
                PoolOf[s] = PoolOutOf[s] = PoolInOf[s] = -1;
                int so = Layout.SlotStation[s];
                if (Layout.ItemId[s] <= 0 || (Layout.StoreIndex[s] == 0 && Layout.VeinCollector[so])) continue;
                // a measured flow proves a belt (stations take nothing else outside the transport window), so it counts too
                bool o = (ports && Layout.BeltIn[s]) || NumCount[s] > 0;
                bool i = (ports && Layout.BeltOut[s]) || NumCount[s] < 0;
                for (int d = 0; d < 2; d++)
                {
                    bool isOut = d == 0;
                    if (isOut ? !o : !i) continue;
                    long k = (long)Layout.ItemId[s] * 2 + (isOut ? 1 : 0);
                    if (!key.TryGetValue(k, out int p)) { p = lists.Count; key[k] = p; lists.Add(new List<int>()); items.Add(Layout.ItemId[s]); outs.Add(isOut); }
                    lists[p].Add(s);
                }
            }
            // pool rates; a slot in both pools gives its positive net to the output pool and its negative net to the input pool
            var num = new long[lists.Count]; var numInc = new long[lists.Count];
            for (int p = 0; p < lists.Count; p++)
                foreach (int s in lists[p])
                {
                    bool both = ((ports && Layout.BeltIn[s]) || NumCount[s] > 0) && ((ports && Layout.BeltOut[s]) || NumCount[s] < 0);
                    long c = NumCount[s], ci = NumInc[s];
                    if (both) { if (outs[p] ? c < 0 : c > 0) { c = 0; ci = 0; } }
                    num[p] += c; numInc[p] += ci;
                }
            // a pool without a flow of its direction (the item never arrived by belt / never left by belt) is not a pool
            var keep = new List<int>();
            for (int p = 0; p < lists.Count; p++) if (outs[p] ? num[p] > 0 : num[p] < 0) keep.Add(p);
            var keptLists = new List<List<int>>(); var keptItems = new List<int>(); var keptOut = new List<bool>(); var keptNum = new List<long>(); var keptInc = new List<long>();
            foreach (int p in keep) { keptLists.Add(lists[p]); keptItems.Add(items[p]); keptOut.Add(outs[p]); keptNum.Add(num[p]); keptInc.Add(numInc[p]); }
            lists = keptLists; items = keptItems;
            for (int p = 0; p < lists.Count; p++)
                foreach (int s in lists[p])
                {
                    if (keptOut[p]) PoolOutOf[s] = p; else PoolInOf[s] = p;
                    IsPooled[s] = true;
                    PoolOf[s] = PoolOutOf[s] >= 0 ? PoolOutOf[s] : PoolInOf[s];
                }
            int m = lists.Count;
            PoolSlots = new int[m][]; PoolItem = items.ToArray();
            PoolNum = new long[m]; PoolNumInc = new long[m]; PoolCap = new long[m]; PoolClass = new SlotClass[m]; PoolMaxSum = new long[m];
            PoolZeroRoom = new long[m]; PoolDropped = new long[m]; PoolBlocked = new bool[m]; PoolBlockedTicks = new long[m];
            PoolApplied = new long[m]; PoolTransport = new long[m]; PoolTicks = new long[m]; PoolLastAfter = new long[m];
            for (int p = 0; p < m; p++) PoolLastAfter[p] = long.MinValue;
            PoolOwnNum = new long[m][];
            if (PoolAcc == null || PoolAcc.Length != m)
            {
                PoolAcc = new long[m]; PoolAccInc = new long[m]; PoolBank = new long[m]; PoolIncBank = new long[m];
                PoolBankRun = new int[m]; PoolRegimeRun = new int[m]; PoolRot = new int[m];
            }
            int maxLen = 1;
            for (int p = 0; p < m; p++)
            {
                var sl = lists[p].ToArray();
                PoolSlots[p] = sl; maxLen = Math.Max(maxLen, sl.Length);
                long lo = 0, hi = 0, mx = 0; bool seen = MinSeen != null;
                PoolNum[p] = keptNum[p]; PoolNumInc[p] = keptInc[p];
                PoolOwnNum[p] = new long[sl.Length];
                for (int i = 0; i < sl.Length; i++)
                {
                    long c0 = NumCount[sl[i]];
                    PoolOwnNum[p][i] = keptOut[p] ? Math.Max(0, c0) : Math.Min(0, c0);
                }
                foreach (int s in sl)
                {
                    mx += Math.Max(0, Layout.Max[s]);
                    if (seen) { lo += MinSeen[s]; hi += MaxSeen[s]; }
                }
                PoolMaxSum[p] = mx;
                PoolCap[p] = Den > 0 ? Math.Max(64, Math.Abs(PoolNum[p]) * Opt.SlackTicks / Den) : 64;
                PoolClass[p] = SlotClass.Mid;
                if (seen && mx > 0) { if (hi < 0.15 * mx) PoolClass[p] = SlotClass.Low; else if (lo > 0.85 * mx) PoolClass[p] = SlotClass.High; }
            }
            // 1.3.3: starved / blocked pools while measured (any slot so, the pooled average level low / high)
            PoolRecoverKind = new sbyte[m]; PoolRecoverRun = new int[m];
            if (Opt.RecoverWake && Beta != null && Sigma != null && LevelAvg != null)
                for (int p = 0; p < m; p++)
                {
                    long mx = PoolMaxSum[p]; if (mx <= 0) continue;
                    double avg = 0; bool starved = false, blocked = false;
                    foreach (int s in PoolSlots[p]) { avg += LevelAvg[s]; if (Sigma[s] >= RecoverShare) starved = true; if (Beta[s] >= RecoverShare) blocked = true; }
                    if (PoolNum[p] < 0 && starved && avg <= RecoverAvgLow * mx) PoolRecoverKind[p] = 1;
                    else if (PoolNum[p] > 0 && blocked && avg >= RecoverAvgHigh * mx) PoolRecoverKind[p] = -1;
                }
            wBuf = new long[maxLen]; ownBuf = new long[maxLen];
            PoolInCount = new long[m]; PoolInInc = new long[m];
            if (NumInCount != null && NumInInc != null)
                for (int p = 0; p < m; p++)
                    if (keptOut[p]) foreach (int s in PoolSlots[p]) { PoolInCount[p] += NumInCount[s]; PoolInInc[p] += NumInInc[s]; }
            if (BlockedPoolKeys != null) for (int p = 0; p < m; p++) PoolBlocked[p] = BlockedPoolKeys.Contains(PoolKey(p));
        }

        /// <summary>Shadow: the pools start again from the real stocks.</summary>
        void ResetPools()
        {
            if (PoolBank == null) return;
            Array.Clear(PoolBank, 0, PoolBank.Length); Array.Clear(PoolIncBank, 0, PoolIncBank.Length);
            Array.Clear(PoolBankRun, 0, PoolBankRun.Length); Array.Clear(PoolRegimeRun, 0, PoolRegimeRun.Length);
            if (PoolLastAfter != null) for (int p = 0; p < PoolLastAfter.Length; p++) PoolLastAfter[p] = long.MinValue;
        }

        /// <summary>Splits |<paramref name="total"/>| over <paramref name="len"/> weights (sum <paramref name="wsum"/> &gt;= |total|): exact, never above a weight.</summary>
        static void Split(long total, long[] w, int len, long wsum, long[] outA, int rot)
        {
            long given = 0;
            for (int i = 0; i < len; i++) { outA[i] = wsum > 0 ? total * w[i] / wsum : 0; given += outA[i]; }
            long rem = total - given;
            for (int pass = 0; rem > 0 && pass < 2; pass++)
                for (int j = 0; j < len && rem > 0; j++)
                {
                    int i = (j + rot) % len;
                    if (outA[i] < w[i]) { outA[i]++; rem--; }
                }
        }

        /// <summary>Model G: one tick of every pool. Writes applied / appliedInc of the pooled slots; pool Bank / Regime wakes.</summary>
        void StepPools(long[] count, long[] inc, long[] applied, long[] appliedInc, ref WakeReason? wake, ref int wakeSlot)
        {
            if (PoolSlots == null) BuildPools();
            for (int s = 0; s < IsPooled.Length; s++) if (IsPooled[s]) { applied[s] = 0; appliedInc[s] = 0; }
            long fq = (long)Math.Round(Raise * Q), denQ = Den * Q;
            if (aBuf == null || aBuf.Length != wBuf.Length) { aBuf = new long[wBuf.Length]; iBuf = new long[wBuf.Length]; }
            for (int p = 0; p < PoolSlots.Length; p++)
            {
                var sl = PoolSlots[p];
                int len = sl.Length;
                // ledger: what moved in the members' stock since the last step that the model did not apply
                long stockNow = 0; for (int i = 0; i < len; i++) stockNow += count[sl[i]];
                if (PoolLastAfter[p] != long.MinValue) PoolTransport[p] += stockNow - PoolLastAfter[p];
                long q;
                if (OwnFirst)
                {   // H: every slot's own measured share, exact per slot (the pool total is their sum)
                    q = 0;
                    var own = PoolOwnNum[p];
                    for (int i = 0; i < len; i++) { ownBuf[i] = own[i] != 0 ? Carry(ref AccCount[sl[i]], own[i] * fq, denQ) : 0; q += ownBuf[i]; }
                }
                else q = Carry(ref PoolAcc[p], PoolNum[p] * fq, denQ);
                long qi = Carry(ref PoolAccInc[p], PoolNumInc[p] * fq, denQ);
                long due = q + PoolBank[p], incDue = qi + PoolIncBank[p];
                long wsum = 0;
                for (int i = 0; i < len; i++)
                {
                    int s = sl[i];
                    wBuf[i] = due > 0 ? Math.Max(0, Layout.Max[s] - count[s]) : due < 0 ? Math.Max(0, count[s]) : 0;
                    wsum += wBuf[i];
                }
                if (wsum == 0 && due != 0) PoolZeroRoom[p]++;
                long mag = Math.Min(Math.Abs(due), wsum);
                if (OwnFirst && mag > 0)
                {
                    // 1) each slot its own share (up to its room / stock); 2) the rest (shortfalls of the others + the bank) by
                    // the room / stock that is left, so a full or dry tower does not stop the planet, but towers keep their
                    // own live rhythm (a slot that was not drawn while measured is not drawn now)
                    long left = mag, ownGiven = 0;
                    for (int i = 0; i < len; i++)
                    {
                        long want = due > 0 ? Math.Max(0, ownBuf[i]) : Math.Max(0, -ownBuf[i]);
                        long a = Math.Min(Math.Min(want, wBuf[i]), left);
                        aBuf[i] = a; left -= a; ownGiven += a; wBuf[i] -= a;
                    }
                    if (left > 0)
                    {
                        long rest = 0; for (int i = 0; i < len; i++) rest += wBuf[i];
                        var extra = iBuf;   // scratch, overwritten below
                        Split(Math.Min(left, rest), wBuf, len, rest, extra, PoolRot[p]);
                        for (int i = 0; i < len; i++) aBuf[i] += extra[i];
                    }
                }
                else Split(mag, wBuf, len, wsum, aBuf, PoolRot[p]);
                long moved = due >= 0 ? mag : -mag;
                long incMoved;
                bool takes = due < 0 || (due == 0 && PoolNum[p] < 0);
                if (takes)
                {   // items leave the towers: each tower's items take that tower's own points (TakeInc), never the pool's
                    // ratio (that drained a low tower below 0 and let its twin pile up); nothing owed in points
                    long got = 0;
                    for (int i = 0; i < len; i++) { int s = sl[i]; iBuf[i] = TakeInc(inc[s], count[s], aBuf[i]); got += iBuf[i]; }
                    incMoved = -got;
                }
                else
                {   // items arrive: each tower's items bring the measured points per item, carried per tower (AccArr), so
                    // every tower gets exactly its own items x the ratio over time. Before 1.0.1 the points had their own
                    // carry: a tick whose points came due while no item did put them ALL on the pool's first tower (seen:
                    // the first 黄棒 supply tower at 6.6-7.8 points an item, the others at 1.8-3.8), and the remainder of
                    // each split always went to the first towers. The arrival ratio (ticks whose count rose) is used when
                    // it differs from the net one.
                    long inC = PoolNum[p], inI = Math.Max(0, PoolNumInc[p]);
                    if (PoolInCount[p] > 0 && (PoolInCount[p] != PoolNum[p] || PoolInInc[p] != PoolNumInc[p])) { inC = PoolInCount[p]; inI = PoolInInc[p]; }
                    long got = 0;
                    for (int i = 0; i < len; i++) { iBuf[i] = Arrive(ref AccArr[sl[i]], aBuf[i], inC, inI); got += iBuf[i]; }
                    incMoved = got;
                    incDue = incMoved;   // nothing owed in points: they follow the items
                }
                long sign = due >= 0 ? 1 : -1, isign = incMoved >= 0 ? 1 : -1;
                if (takes) isign = -1;
                for (int i = 0; i < len; i++)
                {
                    int s = sl[i];
                    applied[s] += sign * aBuf[i]; appliedInc[s] += isign * iBuf[i];
                    RecordApplied(s, sign * aBuf[i], PoolNum[p] > 0 ? 1 : -1);
                }
                PoolBank[p] = due - moved; PoolIncBank[p] = takes ? 0 : incDue - incMoved;
                PoolApplied[p] += moved; PoolTicks[p]++; PoolLastAfter[p] = stockNow + moved;
                if (Math.Abs(PoolBank[p]) > PoolCap[p])
                {   // at its cap the pool stops owing more (as E's blocked / starved slot does): what does not fit is not made / taken
                    long capped = PoolBank[p] > 0 ? PoolCap[p] : -PoolCap[p];
                    PoolDropped[p] += Math.Abs(PoolBank[p] - capped);
                    PoolIncBank[p] = PoolBank[p] != 0 ? PoolIncBank[p] * capped / PoolBank[p] : 0;
                    PoolBank[p] = capped;
                }
                PoolRot[p] = len > 0 ? (PoolRot[p] + 1) % len : 0;
                // pool Bank wake: the pool's bank above HALF its cap for RegimeTicks. "At the cap for RegimeTicks in a row" never
                // fired on a surplus producer: every pickup frees some room, the bank pays a little and drops below the cap for a
                // tick, while two thirds of the flow were dropped at the cap (shadow run 4). A healthy pool's bank stays far below.
                if (2 * Math.Abs(PoolBank[p]) >= PoolCap[p] && PoolNum[p] != 0 && PoolBlocked[p])
                {   // blocked for good (re-measuring gave the same rates again and again): its output is dropped at the cap,
                    // nothing of it is registered (statistics follow what moved), no wake; room that appears is used as usual
                    PoolBlockedTicks[p]++; PoolBankRun[p] = 0;
                }
                else if (2 * Math.Abs(PoolBank[p]) >= PoolCap[p] && PoolNum[p] != 0)
                {
                    if (++PoolBankRun[p] >= Opt.RegimeTicks && wake == null) { wake = WakeReason.Bank; wakeSlot = len > 0 ? sl[0] : -1; }
                }
                else PoolBankRun[p] = 0;
                // 1.3.3: a pool starved / blocked while measured that is now full / empty for 2 x RegimeTicks
                if (PoolRecoverKind != null && PoolRecoverKind[p] != 0)
                {
                    long tot = 0; for (int i = 0; i < len; i++) tot += count[sl[i]] + applied[sl[i]];
                    bool now = PoolRecoverKind[p] > 0 ? tot >= RecoverNowFull * PoolMaxSum[p] : tot <= RecoverNowEmpty * PoolMaxSum[p];
                    if (!now) PoolRecoverRun[p] = 0;
                    else if (++PoolRecoverRun[p] >= 2 * Opt.RegimeTicks && wake == null)
                    {
                        wake = WakeReason.Regime; wakeSlot = len > 0 ? sl[0] : -1;
                        RecoverNote = PoolRecoverKind[p] > 0 ? $"input pool of item {PoolItem[p]} was starved while measured and is now full: supply recovered"
                                                              : $"output pool of item {PoolItem[p]} was blocked while measured and is now empty: demand rose";
                    }
                }
                // pool Regime wake: the pooled fill level left its measured class for RegimeTicks
                if (PoolClass[p] != SlotClass.Mid)
                {
                    long tot = 0; for (int i = 0; i < len; i++) tot += count[sl[i]] + applied[sl[i]];
                    bool regime = (PoolClass[p] == SlotClass.Low && tot * 2 > PoolMaxSum[p]) || (PoolClass[p] == SlotClass.High && tot * 2 < PoolMaxSum[p]);
                    if (!regime) PoolRegimeRun[p] = 0;
                    else if (++PoolRegimeRun[p] >= Opt.RegimeTicks && wake == null) { wake = WakeReason.Regime; wakeSlot = len > 0 ? sl[0] : -1; }
                }
            }
        }

        /// <summary>G: the items whose pool bank is at its cap (statistics follow what moved, as E does per slot).</summary>
        void PoolOverFlags()
        {
            if (PoolSlots == null) BuildPools();
            for (int p = 0; p < PoolSlots.Length; p++)
            {
                if (Math.Abs(PoolBank[p]) < PoolCap[p] || PoolSlots[p].Length == 0) continue;
                int it = ItemIdx[PoolSlots[p][0]];
                if (PoolNum[p] > 0) overOut[it] = true; else overIn[it] = true;
            }
        }

        /// <summary>Wake detail of a pooled slot.</summary>
        public string PoolText(int s, long[] count)
        {
            if (PoolOf == null || s < 0 || PoolOf[s] < 0) return "";
            int p = PoolOf[s];
            long tot = 0; foreach (int x in PoolSlots[p]) tot += count != null ? count[x] : 0;
            return $"pool item {PoolItem[p]} {(PoolNum[p] > 0 ? "out" : "in")} ({PoolSlots[p].Length} slots, rate {PoolNum[p] * 3600.0 / Den:0.#}/min, class {PoolClass[p]}): stock {tot}/{PoolMaxSum[p]}, bank {PoolBank[p]} cap {PoolCap[p]}";
        }

        /// <summary>Bounds safety net alone (G: regime is tested per pool).</summary>
        public WakeReason? CheckBounds(int s, long count, long applied)
        {
            long slack = Slack[s];
            if ((applied < 0 && count < -slack) || (applied > 0 && count > (long)Layout.Max[s] + slack)) return WakeReason.Bounds;
            return null;
        }
    }
}
