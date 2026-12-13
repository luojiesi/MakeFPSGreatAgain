using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using PlanetFreeze;

/// <summary>1.4.0: storage boxes and fluid tanks of measuring / frozen planets (FreezeBoxes.cs), with the game's own StorageComponent.</summary>
public static partial class Logic
{
    const int Stack = 100;

    /// <summary>A stack of <paramref name="high"/> boxes with <paramref name="grids"/> grids each (bottom box returned), added to factory f.</summary>
    static StorageComponent AddBox(PlanetFactory f, int grids, int high = 1, int bans = 0)
    {
        StorageComponent.staticLoaded = true;   // no LDB offline
        if (StorageComponent.itemStackCount == null || StorageComponent.itemStackCount.Length < 12000)
        {
            StorageComponent.itemStackCount = Enumerable.Repeat(Stack, 12000).ToArray();
            StorageComponent.itemIsFuel = new bool[12000]; StorageComponent.itemIsAmmo = new bool[12000]; StorageComponent.itemIsBomb = new bool[12000]; StorageComponent.itemIsFighter = new bool[12000];
        }
        var fs = Storage(f);
        StorageComponent bottom = null, below = null;
        for (int h = 0; h < high; h++)
        {
            var sc = new StorageComponent(grids) { id = fs.storageCursor++, bans = bans };
            if (fs.storagePool.Length <= sc.id) Array.Resize(ref fs.storagePool, sc.id * 2);
            fs.storagePool[sc.id] = sc;
            if (bottom == null) bottom = sc;
            sc.previousStorage = below; if (below != null) below.nextStorage = sc;
            below = sc;
        }
        for (var sc = bottom; sc != null; sc = sc.nextStorage) { sc.bottomStorage = bottom; sc.topStorage = below; }
        return bottom;
    }

    static FactoryStorage Storage(PlanetFactory f)
    {
        if (f.factoryStorage != null) return f.factoryStorage;
        var fs = (FactoryStorage)FormatterServices.GetUninitializedObject(typeof(FactoryStorage));
        fs.storagePool = new StorageComponent[8]; fs.storageCursor = 1;
        fs.tankPool = new TankComponent[4]; fs.tankCursor = 1;
        f.factoryStorage = fs;
        return fs;
    }

    static int InBox(StorageComponent bottom, int item) { int n = 0; for (var s = bottom; s != null; s = s.nextStorage) n += s.grids.Where(g => g.itemId == item).Sum(g => g.count); return n; }
    static int IncInBox(StorageComponent bottom, int item) { int n = 0; for (var s = bottom; s != null; s = s.nextStorage) n += s.grids.Where(g => g.itemId == item).Sum(g => g.inc); return n; }

    /// <summary>A sorter / miner: n items with 2 points each into the stack; what fitted.</summary>
    static int Put(StorageComponent bottom, int item, int n)
    {
        int left = n, inc = 2 * n;
        for (var s = bottom; s != null && left > 0; s = s.nextStorage) { left -= s.AddItem(item, left, inc, out int rest, true); inc = rest; }
        return n - left;
    }

    static int Take(StorageComponent bottom, int item, int n)
    {
        int left = n;
        for (var s = bottom.topStorage; s != null && left > 0; s = s.previousStorage) left -= s.TakeItem(item, left, out _);
        return n - left;
    }

    static FreezeOptions BoxO(int slow = 1, int wakeMin = 0)
    {
        var o = O(400000);
        o.Model = FreezeModel.H; o.CatchUp = false; o.RegimeTicks = 600; o.LowFlowPerMin = 30000; o.AbsTol = 30; o.RelTol = 0.15; o.TrendTol = 0.03;
        o.UnstableAfter = 0; o.UnstableN = slow; o.BoxWakeMinTicks = wakeMin;
        return o;
    }

    /// <summary>Two planets, 0 local, 1 remote with a box; <paramref name="work"/> runs on every simulated tick of planet 1 (box, statistics, tick).</summary>
    static Sim BoxWorld(FreezeOptions o, int seed, Func<PlanetFactory, StorageComponent> box, Action<StorageComponent, FactoryProductionStat, long> work, out StorageComponent b)
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        StorageComponent made = null;
        var sim = World(2, (i, s) =>
        {
            s.F[i] = MakeFactory(i, seed + i);
            if (i == 1) { made = box(s.F[i]); s.P[i].BoxWork = (f, st, t) => work(made, st, t); }
        });
        SetLocal(sim.F[0].planet);
        b = made;
        return sim;
    }

    /// <summary>Ore into the box: one every second tick (30 a second), registered as produced only when it fitted (a miner stops at a full box).</summary>
    static void Mine(StorageComponent b, FactoryProductionStat st, long t)
    {
        if ((t * 7 + 3) % 10 < 5) st.productRegister[Ore] += Put(b, Ore, 1);
    }

    static void Boxes()
    {
        Console.WriteLine("\n== 1.4.0 storage boxes and tanks");
        foreach (int slow in new[] { 1, 5 })
        {
            var sim = BoxWorld(BoxO(slow), 6000 + slow, f => AddBox(f, 60, high: 3), Mine, out var b);
            sim.Run(5401);
            var m = sim.M(1);
            int at = InBox(b, Ore);
            Check(m.Mode == FactoryMode.Frozen && m.Core.BoxKeys?.Length == 1 && FreezeCore.BoxItem(m.Core.BoxKeys[0]) == Ore && Math.Abs(m.Core.NumBox[0] - 2700) <= 5 && Math.Abs(at - 2700) <= 10,
                $"slow {slow}: filling box frozen at its rate: {m.Core?.NumBox?[0]}/{m.Core?.Den} (0.5 a tick), and it filled at full speed while measured: {at} of 2700 after 5400 ticks");
            sim.Run(20000);
            int now = InBox(b, Ore);
            Check(m.Mode == FactoryMode.Frozen && Math.Abs(now - 12700) <= 45 && Math.Abs(IncInBox(b, Ore) - 2 * now) <= 20 && b.nextStorage.grids[0].count > 0,
                $"slow {slow}: frozen for 20000 ticks the box goes on filling: {now} of 12700, {IncInBox(b, Ore)} points (2 each), into the second box of the stack; no wake ({m.Wakes.Sum()})");
            sim.Run(12000);   // 18000 fit
            int full = InBox(b, Ore);
            Check(m.Wakes[(int)WakeReason.Box] == 1 && full == 18000, $"slow {slow}: box full -> one Box wake ({m.LastWakes.LastOrDefault()}), {full} of 18000");
            sim.Run(30000);
            Check(m.Mode == FactoryMode.Frozen && m.Wakes.Sum() == 1 && m.Core.BoxKeys == null && InBox(b, Ore) == 18000, $"slow {slow}: re-measured as standing still, frozen, no further wake in 30000 ticks");
            Take(b, Ore, 100);   // a remote storage mod / a refill takes one stack
            sim.Run(6001);
            Check(m.Wakes[(int)WakeReason.Box] >= 2 && InBox(b, Ore) > 17900, $"slow {slow}: 100 taken from the full box of the frozen planet -> wake, it fills again ({InBox(b, Ore)}; {m.LastWakes[m.LastWakes.Count - 1]})");
            sim.Run(20000);
            Take(b, Ore, 9000);
            sim.Run(20000);
            Check(InBox(b, Ore) > 17500, $"slow {slow}: 9000 taken: filled again after 20000 ticks ({InBox(b, Ore)}), wakes {m.Wakes[(int)WakeReason.Box]}, mode {m.Mode}");
        }

        {   // off: as before 1.4.0
            var o = BoxO(5); o.Boxes = false;
            var sim = BoxWorld(o, 6100, f => AddBox(f, 60, high: 3), Mine, out var b);
            sim.Run(5401); int at = InBox(b, Ore); sim.Run(20000);
            Check(sim.M(1).Mode == FactoryMode.Frozen && sim.M(1).Boxes == null && InBox(b, Ore) == at && at < 700, $"FreezeBoxes off: the old behaviour (1 tick in 5 while measured: {at} of 2700; frozen: stands still)");
            Check(sim.M(0).Boxes == null, "the local planet has no box set");
        }
        {   // a planet without boxes
            FreezeManager.Configure(FreezeMode.Auto, "", BoxO());
            var sim = World(2, (i, s) => s.F[i] = MakeFactory(i, 6110 + i));
            SetLocal(sim.F[0].planet);
            sim.Run(5401);
            Check(sim.M(1).Mode == FactoryMode.Frozen && sim.M(1).Boxes == null && sim.M(1).Core.BoxKeys == null, "a planet without boxes: no box set");
        }
        {   // what players and mods take between ticks is not part of the rate, and goes on being taken while frozen
            var sim = BoxWorld(BoxO(5), 6120, f => AddBox(f, 120), Mine, out var b);
            Put(b, Ore, 6000);
            long taken = 0;
            sim.BeforeFrame = s => { if (s.T % 60 == 11) taken += Take(b, Ore, 10); };
            sim.Run(5401);
            var m = sim.M(1);
            Check(m.Mode == FactoryMode.Frozen && Math.Abs(m.Core.NumBox[0] - 2700) <= 5, $"a refill that takes 10 a second while measured does not change the measured rate ({m.Core?.NumBox?[0]} per 5400 ticks)");
            sim.Run(10000);
            long expect = 6000 + 7700 - taken;
            Check(m.Mode == FactoryMode.Frozen && Math.Abs(InBox(b, Ore) - expect) <= 45 && m.Wakes.Sum() == 0, $"stock = put in - taken: {InBox(b, Ore)} of {expect}; no wake");
        }
        {   // FreezeBoxWakeMinTicks
            var sim = BoxWorld(BoxO(1, 18000), 6130, f => AddBox(f, 30), Mine, out var b);   // 3000 fit: full 600 ticks after the freeze
            sim.Run(5401 + 10000);
            var m = sim.M(1);
            bool held = m.Mode == FactoryMode.Frozen && m.Wakes.Sum() == 0 && InBox(b, Ore) == 3000;
            sim.Run(8100);
            Check(held && m.Wakes[(int)WakeReason.Box] == 1, "full soon after the freeze: the wake waits until the planet was frozen 18000 ticks");
        }
        {   // a box that is drained: labs / smelters fed from a box
            var sim = BoxWorld(BoxO(5), 6140, f => AddBox(f, 120), (x, st, t) => st.consumeRegister[Ore] += (t * 7 + 3) % 10 < 5 ? Take(x, Ore, 1) : 0, out var b);
            Put(b, Ore, 8000);
            sim.Run(5401);
            var m = sim.M(1);
            bool rate = m.Mode == FactoryMode.Frozen && Math.Abs(m.Core.NumBox[0] + 2700) <= 5;
            sim.Run(6000);
            int mid = InBox(b, Ore);
            sim.Run(8000);
            Check(rate && Math.Abs(mid - 2300) <= 45 && InBox(b, Ore) == 0 && m.Wakes[(int)WakeReason.Box] == 1, $"a box that feeds machines drains at its rate ({mid} of 2300), then empty -> one wake ({m.LastWakes.LastOrDefault()})");
            sim.Run(9000);
            int wakes = m.Wakes[(int)WakeReason.Box];
            Put(b, Ore, 5000);
            sim.Run(3000);
            Check(m.Wakes[(int)WakeReason.Box] == wakes + 1 && InBox(b, Ore) < 4600, $"5000 put into the empty box from outside -> wake, the machines run again ({InBox(b, Ore)} left)");
        }
        {   // goods only pass through a full box: net jitter, never a wake loop
            var rnd = new Random(3);
            var sim = BoxWorld(BoxO(5), 6150, f => AddBox(f, 30), (x, st, t) => { Take(x, Ore, rnd.Next(0, 3)); Put(x, Ore, rnd.Next(0, 4)); }, out var b);
            Put(b, Ore, 3000);
            sim.Run(5401 + 60000);
            Check(sim.M(1).Wakes[(int)WakeReason.Box] <= FactoryManager.BlockAfterRefreezes && sim.M(1).Mode == FactoryMode.Frozen, $"a full box goods pass through: {sim.M(1).Wakes[(int)WakeReason.Box]} Box wakes in 60000 ticks");
        }
        {   // two products in one box, the automation limit, the mass balance
            var sim = BoxWorld(BoxO(5), 6160, f => AddBox(f, 100, bans: 40), (x, st, t) => { Mine(x, st, t); if (t % 20 < 5) Put(x, Xr, 1); }, out var b);
            sim.Run(5401);
            var m = sim.M(1);
            bool two = m.Mode == FactoryMode.Frozen && m.Core.BoxKeys.Length == 2;
            sim.Run(20000);
            Check(two && InBox(b, Ore) + InBox(b, Xr) <= 6000 && InBox(b, Ore) + InBox(b, Xr) > 5990 && b.grids.Skip(60).All(g => g.count == 0), $"two items in one box, automation limit 60 of 100 grids: {InBox(b, Ore)} + {InBox(b, Xr)}, nothing beyond the limit");
            var c = m.Core;
            Check(c == null || c.BalanceWorst.IndexOf("item " + Ore, StringComparison.Ordinal) < 0 || c.BalanceOk, $"mass balance: what went into the box is not 'piled up' ({c?.BalanceWorst})");
        }
        {   // a tank
            PlanetFactory tf = null;
            var sim = BoxWorld(BoxO(5), 6170, f =>
            {
                var fs = Storage(f); tf = f;
                fs.tankPool[1] = new TankComponent { id = 1, fluidCapacity = 10000 }; fs.tankCursor = 2;
                return null;
            }, (x, st, t) => { ref var k = ref tf.factoryStorage.tankPool[1]; if (t % 10 < 5 && k.fluidCount < k.fluidCapacity) { k.fluidId = 1120; k.fluidCount++; } }, out _);
            sim.Run(5401);
            int at = tf.factoryStorage.tankPool[1].fluidCount;
            sim.Run(6000);
            int mid = tf.factoryStorage.tankPool[1].fluidCount;
            bool frozen = sim.M(1).Mode == FactoryMode.Frozen;
            sim.Run(12000);
            Check(frozen && mid - at > 100 && tf.factoryStorage.tankPool[1].fluidCount <= 10000 && tf.factoryStorage.tankPool[1].fluidId == 1120, $"a tank fills like a box: {at} -> {mid} in 6000 frozen ticks -> {tf.factoryStorage.tankPool[1].fluidCount}");
        }
        BoxState();
    }

    static void BoxState()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PlanetFreezeOfflineState", Guid.NewGuid().ToString("N"));
        FreezeState.DirectoryOverride = dir; FreezeState.StateFile = ""; FreezeState.IgnoreTick = false;
        var sim = BoxWorld(BoxO(5), 6200, f => AddBox(f, 60, high: 3), Mine, out var b);
        sim.Run(5401 + 2345);
        long T = GameMain.gameTick;
        var bytes = CoreBytes(sim.M(1).Core);
        int at = InBox(b, Ore);
        FreezeState.TryWrite(T, out string path);
        var wf = new PlanetFactory[2]; var idf = new PlanetFactory[2]; var tf = new long[2];
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T + 1;
        MainManager.SetFactories(wf, idf, tf);
        var m = sim.M(1);
        bool same = m.Mode == FactoryMode.Frozen && CoreBytes(m.Core).SequenceEqual(bytes) && m.Boxes != null;
        sim.Run(10000);
        int expect = (5401 + 2345 + 10000) / 2;
        Check(same && m.Mode == FactoryMode.Frozen && m.Wakes.Sum() == 0 && Math.Abs(InBox(b, Ore) - expect) <= 45,
            $"save / load with a filling box: restored byte-identical, the box goes on ({at} -> {InBox(b, Ore)}, expected {expect}), no wake");
        FreezeState.DirectoryOverride = null;
        try { Directory.Delete(dir, true); } catch { }

        // a core written by 1.3.x (version 10: no box data at the end) still reads
        var ms = new MemoryStream();
        MainManager.Init();
        FreezeManager.Configure(FreezeMode.Auto, "", BoxO());
        var s2 = World(2, (i, s) => s.F[i] = MakeFactory(i, 6210 + i));
        SetLocal(s2.F[0].planet);
        s2.Run(5401);
        var w = new BinaryWriter(ms); s2.M(1).Core.WriteFrozen(w); w.Flush();
        var old = ms.ToArray();
        int k2 = s2.M(1).Core.Recent.Count;
        old = old.Take(old.Length - 6 * 4 - k2 * 2 * 4).ToArray();   // without WriteBoxes' six empty arrays and the windows' two
        old[0] = 10;
        var back = FreezeCore.ReadFrozen(new BinaryReader(new MemoryStream(old)), FreezeManager.Options);
        Check(back.FileVersion == 10 && back.BoxKeys == null && back.NumCount.SequenceEqual(s2.M(1).Core.NumCount), "a version 10 (1.3.x) core still reads: planets without boxes stay frozen across the update");
    }

    /// <summary>What reading the boxes costs: 400 boxes of 60 grids.</summary>
    static void BoxBench()
    {
        SetupGame(1);
        var f = MakeFactory(0, 6300);
        for (int i = 0; i < 400; i++) Put(AddBox(f, 60), 1001 + i % 5, 6000);
        var set = BoxSet.Create(f);
        set.BeginTick(); set.EndTick();
        var w = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 2000; i++) { set.BeginTick(); set.EndTick(); set.Add(true); }
        w.Stop();
        double us = w.Elapsed.TotalMilliseconds * 1000 / 4000;
        Check(us < 500, $"reading 400 boxes x 60 grids: {us:0} us");
    }
}
