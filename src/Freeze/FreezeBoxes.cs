using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

// 1.4.0: storage boxes and fluid tanks of measuring / frozen planets (game side; the averaged flow is FreezeBoxCore.cs).
//
// Before 1.4.0 a frozen planet knew only its towers: a box that was still filling stopped filling, and a full box somebody
// emptied from far away (remote storage mods, automatic refills of the logistics slots) was not filled again until the
// player landed. Now boxes are treated like towers:
//   measuring  every simulated tick the boxes are read at its start and at its end; the difference is what the planet itself
//              moved (what players and mods take between ticks is left out, as ships are for towers). Slow measuring (1 tick
//              in N) counts that difference on the N - 1 skipped ticks too and pays it into the boxes every 60 ticks.
//   frozen     every 60 ticks each box gets its averaged flow through the game's own StorageComponent.AddItem / TakeItem
//              (stack sizes, automation limit, filters, proliferator points).
//   wake       a box that is full / empty, so that its flow no longer fits, and a full box somebody took from (or an empty
//              one somebody filled): the planet is measured again (reason Box), at most once every FreezeBoxWakeMinTicks.
// Planets without boxes and tanks have no BoxSet: nothing changes for them.
namespace PlanetFreeze
{
    /// <summary>The storage box stacks and tanks of one factory, read and moved per (stack or tank, item).</summary>
    public sealed class BoxSet
    {
        readonly FactoryStorage fs;
        readonly int[] unitKey;                 // storage id of the bottom box, or tank id | FreezeCore.TankFlag
        readonly StorageComponent[] unitBox;    // bottom box (null: tank)
        readonly int[] first;                   // per unit: its first entry (-1 none)
        // entries (unit, item), only ever appended
        public int Count;
        int[] eUnit = new int[16], eItem = new int[16], eNext = new int[16];
        long[] begin = new long[16], beginInc = new long[16], end = new long[16], endInc = new long[16];
        long[] delta = new long[16], deltaInc = new long[16], sum = new long[16], sumInc = new long[16], owed = new long[16], owedInc = new long[16];
        long[] expected = new long[16];         // frozen: stock after our last step
        byte[] level = new byte[16];            // frozen: how full the box was when the planet froze
        const byte LevelFull = 1, LevelHigh = 2, LevelEmpty = 3, LevelLow = 4;
        bool began, anyOwed;
        // frozen
        int[] flowEntry;                        // per core box flow: its entry
        long[] blockedTicks;                    // per core box flow: ticks its flow has not fitted
        long bansSum, lastStep;
        bool haveBaseline;

        /// <summary>Cost of reading and moving boxes since the game started (all planets, Stopwatch ticks), for the report.</summary>
        public static long CostTicks, Scans;

        BoxSet(PlanetFactory f, List<int> keys, List<StorageComponent> boxes)
        {
            fs = f.factoryStorage;
            unitKey = keys.ToArray(); unitBox = boxes.ToArray();
            first = new int[unitKey.Length];
            for (int i = 0; i < first.Length; i++) first[i] = -1;
        }

        /// <summary>The boxes and tanks of <paramref name="f"/>; null when it has none. Battlefield analysis bases are left out (they run only awake).</summary>
        public static BoxSet Create(PlanetFactory f)
        {
            var fs = f?.factoryStorage;
            if (fs == null) return null;
            var keys = new List<int>(); var boxes = new List<StorageComponent>();
            if (fs.storagePool != null)
                for (int i = 1; i < fs.storageCursor; i++)
                {
                    var sc = fs.storagePool[i];
                    if (sc == null || sc.id != i || sc.grids == null || sc.previousStorage != null || sc.isPlayerInventory) continue;
                    if (f.entityPool != null && sc.entityId > 0 && sc.entityId < f.entityPool.Length && f.entityPool[sc.entityId].battleBaseId > 0) continue;
                    keys.Add(i); boxes.Add(sc);
                }
            if (fs.tankPool != null)
                for (int i = 1; i < fs.tankCursor; i++)
                    if (fs.tankPool[i].id == i) { keys.Add(i | FreezeCore.TankFlag); boxes.Add(null); }
            return keys.Count > 0 ? new BoxSet(f, keys, boxes) : null;
        }

        public int Units => unitKey.Length;

        int Entry(int unit, int item)
        {
            for (int e = first[unit]; e >= 0; e = eNext[e]) if (eItem[e] == item) return e;
            if (Count == eUnit.Length)
            {
                int n = Count * 2;
                Array.Resize(ref eUnit, n); Array.Resize(ref eItem, n); Array.Resize(ref eNext, n);
                Array.Resize(ref begin, n); Array.Resize(ref beginInc, n); Array.Resize(ref end, n); Array.Resize(ref endInc, n);
                Array.Resize(ref delta, n); Array.Resize(ref deltaInc, n); Array.Resize(ref sum, n); Array.Resize(ref sumInc, n);
                Array.Resize(ref owed, n); Array.Resize(ref owedInc, n); Array.Resize(ref expected, n); Array.Resize(ref level, n);
            }
            int x = Count++;
            eUnit[x] = unit; eItem[x] = item; eNext[x] = first[unit]; first[unit] = x;
            return x;
        }

        bool Alive(int u)
        {
            int k = unitKey[u];
            if (unitBox[u] != null) return k < fs.storageCursor && fs.storagePool[k] == unitBox[u] && unitBox[u].id == k;
            k &= ~FreezeCore.TankFlag;
            return k < fs.tankCursor && fs.tankPool[k].id == k;
        }

        void Book(bool toEnd, int u, int item, long count, long points)
        {
            int e = Entry(u, item);   // may grow the arrays: look them up afterwards
            if (toEnd) { end[e] += count; endInc[e] += points; } else { begin[e] += count; beginInc[e] += points; }
        }

        /// <summary>Stock of every entry, into end / endInc or begin / beginInc.</summary>
        void Read(bool toEnd)
        {
            long t0 = Stopwatch.GetTimestamp();
            Array.Clear(toEnd ? end : begin, 0, Count);
            Array.Clear(toEnd ? endInc : beginInc, 0, Count);
            for (int u = 0; u < unitKey.Length; u++)
            {
                if (!Alive(u)) continue;
                if (unitBox[u] == null)
                {
                    ref TankComponent t = ref fs.tankPool[unitKey[u] & ~FreezeCore.TankFlag];
                    if (t.fluidId > 0 && t.fluidCount > 0) Book(toEnd, u, t.fluidId, t.fluidCount, t.fluidInc);
                    continue;
                }
                for (var sc = unitBox[u]; sc != null; sc = sc.nextStorage)
                {
                    var g = sc.grids;
                    int n = Math.Min(sc.size, g.Length), item = 0;
                    long c = 0, p = 0;
                    for (int i = 0; i < n; i++)
                    {   // runs of one item are summed before they are booked: most boxes hold one item
                        if (g[i].count <= 0) continue;
                        if (g[i].itemId != item)
                        {
                            if (c > 0) Book(toEnd, u, item, c, p);
                            item = g[i].itemId; c = 0; p = 0;
                        }
                        c += g[i].count; p += g[i].inc;
                    }
                    if (c > 0) Book(toEnd, u, item, c, p);
                }
            }
            Interlocked.Add(ref CostTicks, Stopwatch.GetTimestamp() - t0);
            Interlocked.Increment(ref Scans);
        }

        // ------------------------------------------------------------------ measuring

        /// <summary>Start of a simulated tick (main thread, before the factory moves anything).</summary>
        public void BeginTick() { Read(false); began = true; }

        /// <summary>End of a simulated tick: what the planet moved since <see cref="BeginTick"/>.</summary>
        public void EndTick()
        {
            if (!began) return;
            began = false;
            Read(true);
            for (int e = 0; e < Count; e++) { delta[e] = end[e] - begin[e]; deltaInc[e] = endInc[e] - beginInc[e]; }
        }

        /// <summary>One measured tick: the last simulated tick's change counts; on a skipped tick it is also owed to the boxes.</summary>
        public void Add(bool idle)
        {
            for (int e = 0; e < Count; e++)
            {
                if (delta[e] == 0 && deltaInc[e] == 0) continue;
                sum[e] += delta[e]; sumInc[e] += deltaInc[e];
                if (idle) { owed[e] += delta[e]; owedInc[e] += deltaInc[e]; anyOwed = true; }
            }
        }

        /// <summary>The window closes: its box flows go into the record, the sums start again.</summary>
        public void CloseWindow(WindowRecord r)
        {
            for (int e = 0; e < Count; e++)
            {
                if (sum[e] == 0 && sumInc[e] == 0) continue;
                if (r.BoxCount == null) { r.BoxCount = new Dictionary<long, long>(); r.BoxInc = new Dictionary<long, long>(); }
                long k = FreezeCore.BoxKey(unitKey[eUnit[e]], eItem[e]);
                r.BoxCount[k] = sum[e]; r.BoxInc[k] = sumInc[e];
                sum[e] = 0; sumInc[e] = 0;
            }
        }

        /// <summary>Slow measuring: what the skipped ticks would have moved (main thread, between ticks). What does not fit is dropped, as a full box blocks.</summary>
        public void PayOwed()
        {
            if (!anyOwed) return;
            anyOwed = false;
            long t0 = Stopwatch.GetTimestamp();
            for (int pass = 0; pass < 2; pass++)   // takes first: they make the room
                for (int e = 0; e < Count; e++)
                {
                    long q = owed[e];
                    if (pass == 0 ? q >= 0 : q <= 0) continue;
                    Move(e, q, Math.Max(0, owedInc[e]));
                }
            Array.Clear(owed, 0, Count); Array.Clear(owedInc, 0, Count);
            Interlocked.Add(ref CostTicks, Stopwatch.GetTimestamp() - t0);
        }

        // ------------------------------------------------------------------ moving items

        /// <summary>
        /// Puts (q &gt; 0, with <paramref name="points"/>) or takes (q &lt; 0) items as a sorter would; returns what really
        /// moved (signed). Main thread only: the game tells an open storage window about every change.
        /// </summary>
        long Move(int e, long q, long points)
        {
            int u = eUnit[e], item = eItem[e];
            if (q == 0 || !Alive(u)) return 0;
            if (unitBox[u] == null)
            {
                ref TankComponent t = ref fs.tankPool[unitKey[u] & ~FreezeCore.TankFlag];
                if (q > 0)
                {
                    if (t.fluidCount > 0 && t.fluidId != item) return 0;
                    long a = Math.Min(q, Math.Max(0, (long)t.fluidCapacity - t.fluidCount));
                    if (a <= 0) return 0;
                    t.fluidId = item; t.fluidCount += (int)a; t.fluidInc += (int)(points * a / q);
                    return a;
                }
                if (t.fluidId != item || t.fluidCount <= 0) return 0;
                long b = Math.Min(-q, t.fluidCount);
                t.fluidInc -= (int)FreezeCore.TakeInc(t.fluidInc, t.fluidCount, b);
                t.fluidCount -= (int)b;
                if (t.fluidCount <= 0) { t.fluidCount = 0; t.fluidInc = 0; t.fluidId = 0; }
                return -b;
            }
            int all = (int)Math.Min(int.MaxValue, Math.Abs(q)), left = all;
            if (q > 0)
            {
                int inc = (int)Math.Min(int.MaxValue, points);
                for (var sc = unitBox[u]; sc != null && left > 0; sc = sc.nextStorage)
                {
                    left -= sc.AddItem(item, left, inc, out int rest, true);
                    inc = rest;
                }
                return all - left;
            }
            var top = unitBox[u];
            while (top.nextStorage != null) top = top.nextStorage;
            for (var sc = top; sc != null && left > 0; sc = sc.previousStorage) left -= sc.TakeItem(item, left, out _);
            return left - all;
        }

        /// <summary>How many more of its item entry <paramref name="e"/> could take by sorter (stack sizes, automation limit, filters).</summary>
        long Room(int e)
        {
            int u = eUnit[e], item = eItem[e];
            if (!Alive(u)) return 0;
            if (unitBox[u] == null)
            {
                ref TankComponent t = ref fs.tankPool[unitKey[u] & ~FreezeCore.TankFlag];
                return t.fluidCount > 0 && t.fluidId != item ? 0 : Math.Max(0, t.fluidCapacity - t.fluidCount);
            }
            long room = 0;
            var stacks = StorageComponent.itemStackCount;
            int stack = item > 0 && stacks != null && item < stacks.Length ? stacks[item] : 0;
            for (var sc = unitBox[u]; sc != null; sc = sc.nextStorage)
            {
                var g = sc.grids;
                int n = Math.Min(sc.size, g.Length) - sc.bans;
                for (int i = 0; i < n; i++)
                    if (g[i].itemId == 0) { if (g[i].filter == 0 || g[i].filter == item) room += stack; }
                    else if (g[i].itemId == item) room += Math.Max(0, g[i].stackSize - g[i].count);
            }
            return room;
        }

        long BansSum()
        {
            long b = 0;
            for (int u = 0; u < unitKey.Length; u++)
                for (var sc = unitBox[u]; sc != null; sc = sc.nextStorage) b = unchecked(b * 31 + sc.bans);
            return b;
        }

        // ------------------------------------------------------------------ frozen

        /// <summary>
        /// The planet froze on <paramref name="core"/>; <paramref name="time"/> = its first frozen tick (main thread).
        /// <paramref name="restored"/>: from a state file; the stocks are read at the first step, after the one real tick
        /// the planet runs first (PowerWarmup).
        /// </summary>
        public void StartFrozen(FreezeCore core, long time, bool restored = false)
        {
            int m = core.BoxKeys?.Length ?? 0;
            flowEntry = new int[m]; blockedTicks = new long[m];
            lastStep = time;
            haveBaseline = false;
            if (!restored) Baseline(core);
        }

        void Baseline(FreezeCore core)
        {
            haveBaseline = true;
            Read(false);
            var unitOf = new Dictionary<int, int>();
            for (int u = 0; u < unitKey.Length; u++) unitOf[unitKey[u]] = u;
            for (int i = 0; i < flowEntry.Length; i++)
                flowEntry[i] = unitOf.TryGetValue(FreezeCore.BoxUnit(core.BoxKeys[i]), out int u) ? Entry(u, FreezeCore.BoxItem(core.BoxKeys[i])) : -1;
            for (int e = 0; e < Count; e++)
            {
                expected[e] = begin[e];
                long room = Room(e), cap = begin[e] + room;
                level[e] = begin[e] == 0 ? LevelEmpty : room == 0 ? LevelFull : begin[e] * 10 >= cap * 9 ? LevelHigh : begin[e] * 10 <= cap ? LevelLow : (byte)0;
            }
            bansSum = BansSum();
        }

        /// <summary>Ticks of averaged flow not yet given to the boxes after tick <paramref name="tick"/> (for the state file).</summary>
        public long Pending(long tick) => flowEntry != null ? Math.Max(0, tick + 1 - lastStep) : 0;

        bool Moves(int e)
        {
            for (int i = 0; i < flowEntry.Length; i++) if (flowEntry[i] == e) return true;
            return false;
        }

        /// <summary>
        /// The averaged flow of the ticks since the last step, and the reasons to measure again: returns a text when there
        /// is one (<paramref name="key"/> = the box flow that no longer fits, 0 = somebody changed a box).
        /// <paramref name="muted"/>: flows that still do not fit after several new measurements.
        /// </summary>
        public string Step(FreezeCore core, long time, Func<long, bool> muted, out long key)
        {
            key = 0;
            string why = null;
            if (flowEntry == null) return null;
            if (!haveBaseline) Baseline(core);
            long ticks = time - lastStep;
            if (ticks <= 0) return null;
            lastStep = time;
            Read(false);
            long t0 = Stopwatch.GetTimestamp();
            // 1) what changed since our last step came from outside: players, remote storage mods, automatic refills
            for (int e = 0; e < Count; e++)
            {
                long d = begin[e] - expected[e];
                if (d == 0) continue;
                if (why == null)
                {
                    long cap = begin[e] + Room(e);
                    bool moves = Moves(e);
                    // a full box at rest wakes on any loss; one that moves (kept nearly full by its demand) like a tower: below half
                    if (d < 0 && (moves ? (level[e] == LevelFull || level[e] == LevelHigh) && begin[e] * 2 < cap : level[e] == LevelFull))
                        why = $"{Name(e)}: was full, {-d} taken, now {begin[e]} of {cap}";
                    else if (d > 0 && (moves ? (level[e] == LevelEmpty || level[e] == LevelLow) && begin[e] * 2 > cap : expected[e] == 0))
                        why = $"{Name(e)}: was empty, {d} put in";
                }
                expected[e] = begin[e];
            }
            long bans = BansSum();
            if (bans != bansSum) { bansSum = bans; why = why ?? "automation limit of a box changed"; }
            // 2) the averaged flow
            for (int pass = 0; pass < 2; pass++)   // takes first: they make the room
                for (int i = 0; i < flowEntry.Length; i++)
                {
                    if ((core.NumBox[i] < 0) != (pass == 0)) continue;
                    int e = flowEntry[i];
                    if (e < 0) continue;
                    long q = core.BoxStep(i, ticks, out long points);
                    if (q != 0)
                    {
                        long a = Move(e, q, points);
                        expected[e] += a;
                        blockedTicks[i] = a == q ? 0 : blockedTicks[i] + ticks;
                    }
                    else if (blockedTicks[i] > 0) blockedTicks[i] += ticks;   // a slow flow stays blocked until something fits
                    if (why == null && blockedTicks[i] >= core.Opt.RegimeTicks && core.BoxSteady[i] && !muted(core.BoxKeys[i]))
                    {
                        key = core.BoxKeys[i];
                        why = $"{Name(e)}: {(core.NumBox[i] > 0 ? "full" : "empty")} for {blockedTicks[i]} ticks, measured {core.NumBox[i] * 3600.0 / core.Den:0.#}/min";
                    }
                }
            Interlocked.Add(ref CostTicks, Stopwatch.GetTimestamp() - t0);
            return why;
        }

        string Name(int e) => FreezeCore.BoxText(FreezeCore.BoxKey(unitKey[eUnit[e]], eItem[e]));
    }

    public partial class FactoryManager
    {
        /// <summary>1.4.0: the planet's boxes and tanks while it is Measuring or Frozen (null: none, or FreezeBoxes off).</summary>
        public BoxSet Boxes;
        /// <summary>A box asks for a new measurement; applied once the planet has been frozen for FreezeBoxWakeMinTicks.</summary>
        string boxWake;
        long boxWakeKey;
        /// <summary>Per box flow: Box wakes in a row because of it; from <see cref="BlockAfterRefreezes"/> on it no longer wakes.</summary>
        readonly Dictionary<long, int> boxWakeRun = new Dictionary<long, int>();

        bool BoxMuted(long key) => boxWakeRun.TryGetValue(key, out int n) && n >= BlockAfterRefreezes;

        void BoxFrozenStep(long time)
        {
            if (Boxes == null || Core?.NumCount == null || Mode != FactoryMode.Frozen || PowerWarmup > 0) return;
            string why = Boxes.Step(Core, time, BoxMuted, out long key);
            if (why == null || boxWake != null) return;
            boxWake = why; boxWakeKey = key;
        }

        /// <summary>The boxes get what they are still owed before the mode or the measurement changes (main thread).</summary>
        void SettleBoxes(long time)
        {
            if (Boxes == null) return;
            if (Mode == FactoryMode.Frozen) BoxFrozenStep(time);
            else if (Mode == FactoryMode.Measuring) Boxes.PayOwed();
        }

        /// <summary>Counts Box wakes per box flow; a change of the planet gives every box a new chance.</summary>
        void NoteBoxWake(WakeReason reason)
        {
            if (reason == WakeReason.Box && boxWakeKey != 0) { boxWakeRun.TryGetValue(boxWakeKey, out int n); boxWakeRun[boxWakeKey] = n + 1; }
            else if (reason != WakeReason.MaxTicks && reason != WakeReason.Bank) boxWakeRun.Clear();
            boxWake = null; boxWakeKey = 0;
        }
    }
}
