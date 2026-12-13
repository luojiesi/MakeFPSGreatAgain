using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Runtime.Serialization;
using PlanetFreeze;

/// <summary>Parts 1 and 2: the fork's logic, run against the publicized Assembly-CSharp (fake game objects).</summary>
public static partial class Logic
{
    static int pass, fail;

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "  ok    " : "  FAIL  ") + what);
        if (ok) pass++; else fail++;
    }

    public const int A = 1101, B = 1102, Mx = 6001, Wp = 1210, Ore = 1001, Xr = 1301;
    static readonly int[] StatIds = { A, B, Mx, Wp, Ore, 11901, 11902, 11903 };
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    public const long T0 = 1_000_000;

    public static int Run()
    {
        PlanetFreeze.Log.Init(new BepInEx.Logging.ManualLogSource("PlanetFreeze"));
        FreezeManager.TechItemPoints = id => id > 0 ? new[] { 1, 1, 1, 1, 1, 1 } : null;   // no LDB offline: 1 point per hash
        Console.WriteLine("== 1. carry arithmetic");
        CarryPure();
        CarryStats();
        StableUnit();
        TrendUnit();
        Defaults();
        BalanceOptions();
        BalanceUnit();
        PlanetTerm();
        ClassRule();

        Console.WriteLine("\n== 2. mode state machine on synthetic station histories (fork glue: SetFactories, PrepareTick, station hooks, GameTick)");
        Steady();
        Wakes();
        TechConfigOff();
        TechMining();
        SlackAndRegime();
        RegimeSim();
        AdaptiveAndLowFlow();
        GrownWindowQuickAndBackoff();
        NoisyRule();
        ExcludeList();
        RecoverWake(FreezeModel.C);
        RecoverWake(FreezeModel.H);
        Boxes();
        BoxBench();
        Throttle();
        WeightedShares();
        Relay();
        BankedOutput();
        QuickLowFlowAndReasons();
        BalanceTransient();
        BalanceQuick();
        BalanceStandby();
        BalanceNormalGate();
        BalanceRestore();
        SlowMeasuring();
        SlowFromStart();
        QuickRefreeze();
        MatrixLimitedTech();
        WakeRequest();
        Stagger();
        OutsideAtFreeze();
        StateFile();
        Receivers();
        SharedSphere();
        ResearchSpeedMatrixLimited();
        CriticalHalf();
        CatchUp();
        FastSlowEqual();
        ModelVariants();
        ShadowMode();
        BankWake();
        MinedOre();
        MineSchedule();
        ShadowBankWake();
        AdaptModel();
        ShadowAdapt();
        Pooling();
        PoolingSim();
        PoolPorts();
        OwnFirst();
        TakePoints();
        ArrivalPoints();
        PoolStatsDirection();
        Dispatch701();
        BlockedPool(FreezeModel.G);
        BlockedPool(FreezeModel.H);
        StateFileG();
        StateFileResearch();
        SurplusProducer();
        PeriodMix();
        Listed();
        Launchers();
        LaunchersUnstable();

        Console.WriteLine("\n== 2b. FreezeMode Off = upstream 0.7.7 SetFactories decisions");
        OffEquivalence();

        Console.WriteLine(fail == 0 ? $"\nlogic: ALL PASSED ({pass} checks)" : $"\nlogic: {fail} FAILED, {pass} passed");
        return fail == 0 ? 0 : 1;
    }

    // ================================================================== 1. carry

    static long Trunc(long m, long num, long den) => (long)BigInteger.Divide(new BigInteger(m) * num, den); // BigInteger.Divide truncates

    static void CarryPure()
    {
        var rnd = new Random(11);
        bool exact = true, rem = true;
        long steps = 0;
        for (int c = 0; c < 3000; c++)
        {
            long num = c % 3 == 0 ? rnd.Next(-200, 200) : rnd.Next(-20_000_000, 20_000_000);
            long den = (long)rnd.Next(2, 6) * rnd.Next(60, 3601);
            int m = rnd.Next(1, 20001);
            long acc = 0, total = 0;
            for (int i = 1; i <= m; i++)
            {
                total += FreezeCore.Carry(ref acc, num, den);
                if (Math.Abs(acc) >= den || (acc != 0 && Math.Sign(acc) != Math.Sign(num))) rem = false;
            }
            steps += m;
            if (total != Trunc(m, num, den)) exact = false;
            if ((BigInteger)m * num - (BigInteger)total * den != acc) exact = false;
        }
        Check(exact, $"Carry: 3000 random rates (num up to 2e7, den = K x W), {steps} ticks: applied over M ticks == trunc(M x num / den) exactly, remainder == M x num - applied x den");
        Check(rem, "Carry: remainder always |rem| < den with the sign of the rate (nothing else is ever held back)");

        // freeze -> wake -> freeze: two accumulators; what is lost at the wake is only the remainder of the first
        bool boundary = true;
        for (int c = 0; c < 500; c++)
        {
            long n1 = rnd.Next(-5_000_000, 5_000_000), n2 = rnd.Next(-5_000_000, 5_000_000), den = 3 * 1800;
            int m1 = rnd.Next(1, 40000), m2 = rnd.Next(1, 40000);
            long a1 = 0, a2 = 0, t1 = 0, t2 = 0;
            for (int i = 0; i < m1; i++) t1 += FreezeCore.Carry(ref a1, n1, den);
            for (int i = 0; i < m2; i++) t2 += FreezeCore.Carry(ref a2, n2, den);
            BigInteger ideal = (BigInteger)m1 * n1 + (BigInteger)m2 * n2;
            BigInteger lost = ideal - (BigInteger)(t1 + t2) * den;
            if (lost != a1 + a2 || BigInteger.Abs(lost) >= 2 * den) boundary = false;
        }
        Check(boundary, "Carry across freeze / wake / freeze: applied == the two truncations; the only loss is the two remainders (< 1 item each)");
    }

    static void CarryStats()
    {
        FreezeManager.OverrideTechPoints(new[] { 1, 1, 1, 1, 1, 1 });
        var rnd = new Random(13);
        bool exact = true, excl = true;
        for (int c = 0; c < 200; c++)
        {
            var layout = SlotLayout.Build(new List<int>(), new List<bool>(), new List<int[]>(), new List<int[]>());
            var core = new FreezeCore(layout, new FreezeOptions());
            int k = rnd.Next(2, 6), w = rnd.Next(60, 3601);
            core.Den = (long)k * w;
            core.StatItems = new[] { 0, A, B, Mx, Wp, 11901 };
            int n = core.StatItems.Length;
            core.NumProd = new long[n]; core.NumCons = new long[n]; core.AccProd = new long[n]; core.AccCons = new long[n];
            for (int i = 1; i < n; i++) { core.NumProd[i] = rnd.Next(0, 3_000_000); core.NumCons[i] = rnd.Next(0, 3_000_000); }
            for (int p = 0; p < 6; p++) core.NumPower[p] = (long)rnd.Next(0, int.MaxValue) * rnd.Next(1, 1000);
            var mgr = new FactoryManager(0, null) { Core = core, Mode = FactoryMode.Frozen };
            var st = new FactoryProductionStat();
            st.Init();
            int m = rnd.Next(1, 10000);
            var prod = new long[n]; var cons = new long[n]; var pw = new long[6];
            for (int t = 0; t < m; t++)
            {
                mgr.FrozenPrepareStats(st);
                for (int i = 1; i < n; i++) { prod[i] += st.productRegister[core.StatItems[i]]; cons[i] += st.consumeRegister[core.StatItems[i]]; }
                pw[0] += st.powerGenRegister; pw[1] += st.powerConRegister; pw[2] += st.powerChaRegister; pw[3] += st.powerDisRegister; pw[4] += st.hashRegister; pw[5] += st.powerExpRegister;
                if (st.consumeRegister[Wp] != 0 || st.consumeRegister[11901] != 0 || st.productRegister[11901] != 0) excl = false;
            }
            for (int i = 1; i < n; i++)
            {
                int id = core.StatItems[i];
                if (id != 11901 && prod[i] != Trunc(m, core.NumProd[i], core.Den)) exact = false;
                if (id != Wp && id != 11901 && cons[i] != Trunc(m, core.NumCons[i], core.Den)) exact = false;
            }
            for (int p = 0; p < 6; p++) if (pw[p] != Trunc(m, core.NumPower[p], core.Den)) exact = false;
        }
        Check(exact, "FrozenPrepareStats: over M ticks every item register (product, consume) and the 6 power / hash registers sum to trunc(M x num / den) exactly");
        Check(excl, "FrozenPrepareStats: warper consumption 1210 and sail registers 11901 are set to 0 (the transport / swarm register them for real)");
    }

    static WindowRecord Win(SlotLayout l, long a, long b, long hash)
    {
        var w = new WindowRecord(l);
        w.Count[0] = a; w.Count[1] = b; w.Power[4] = hash;
        w.Close(l);
        return w;
    }

    static void StableUnit()
    {
        var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { new[] { A, B } }, new List<int[]> { new[] { 100, 100 } });
        bool same = FreezeCore.WindowsStable(new[] { Win(l, -4680, 2400, 1_800_000), Win(l, -4680, 2400, 1_800_000), Win(l, -4680, 2400, 1_800_000) }, 30, 0.03, 0, out _);
        bool tol = FreezeCore.WindowsStable(new[] { Win(l, -4680, 2400, 1_800_000), Win(l, -4680 - 170, 2400 + 100, 1_800_000 + 54_000), Win(l, -4680, 2400, 1_800_000) }, 30, 0.03, 0, out _);
        bool item = !FreezeCore.WindowsStable(new[] { Win(l, -4680, 2400, 1_800_000), Win(l, -4680 - 200, 2400, 1_800_000), Win(l, -4680, 2400, 1_800_000) }, 30, 0.03, 0, out string why1);
        bool hash = !FreezeCore.WindowsStable(new[] { Win(l, -4680, 2400, 1_800_000), Win(l, -4680, 2400, 1_900_000), Win(l, -4680, 2400, 1_800_000) }, 30, 0.03, 0, out string why2);
        bool small = FreezeCore.WindowsStable(new[] { Win(l, 0, 0, 0), Win(l, 30, -30, 0), Win(l, 0, 0, 0) }, 30, 0.03, 0, out _)
                     && !FreezeCore.WindowsStable(new[] { Win(l, 0, 0, 0), Win(l, 31, 0, 0), Win(l, 0, 0, 0) }, 30, 0.03, 0, out _);
        Check(same && tol && item && hash && small, $"WindowsStable: equal windows agree; inside abs + rel x max agree; an item 200 off ({why1}) or the hash 100000 off ({why2}) does not; the absolute tolerance is inclusive (30 yes, 31 no)");
    }

    // 1.0.2 trend rule (numbers from the user's game, 2026-12-02: 乌鸦座ι - 4号星 was frozen climbing 221 -> 243 M hash)
    static WindowRecord TW(SlotLayout l, long hash, params long[] prod)
    {
        var w = new WindowRecord(l);
        w.Power[4] = hash;
        w.StatLength = 8;
        for (int i = 0; i < prod.Length && i + 1 < 8; i++) w.Prod[i + 1] = prod[i];
        w.Close(l);
        return w;
    }

    static void TrendUnit()
    {
        var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { new[] { A, B } }, new List<int[]> { new[] { 100, 100 } });
        var climb = new[] { TW(l, 221105004), TW(l, 231445580), TW(l, 242697644) };
        bool stableAnyway = FreezeCore.WindowsStable(climb, 30, 0.15, 0.01, out _);
        bool climbHeld = FreezeCore.StillRising(climb, 0.03, 30, null, out string why1) && why1.Contains("hash");
        bool healthy = !FreezeCore.StillRising(new[] { TW(l, 291593520), TW(l, 291615500), TW(l, 290648414) }, 0.03, 30, null, out _);
        bool slow = !FreezeCore.StillRising(new[] { TW(l, 255111156), TW(l, 255578852), TW(l, 256658836) }, 0.03, 30, null, out _);   // +0.6 %
        bool falling = !FreezeCore.StillRising(new[] { TW(l, 0, 206808), TW(l, 0, 195000), TW(l, 0, 181408) }, 0.03, 30, null, out _);
        bool zigzag = !FreezeCore.StillRising(new[] { TW(l, 100_000_000), TW(l, 108_000_000), TW(l, 104_000_000), TW(l, 110_000_000) }, 0.03, 30, null, out _);
        bool prodHeld = FreezeCore.StillRising(new[] { TW(l, 0, 317347, 50, 40), TW(l, 0, 322000, 50, 40), TW(l, 0, 328439, 50, 40) }, 0.03, 30, new[] { 0, 1104, 0, 0 }, out string why2) && why2.Contains("made 1104");
        bool smallIgnored = !FreezeCore.StillRising(new[] { TW(l, 0, 9000, 8000, 7000, 100), TW(l, 0, 9000, 8000, 7000, 200), TW(l, 0, 9000, 8000, 7000, 400) }, 0.03, 30, null, out _);
        bool off = !FreezeCore.StillRising(climb, 0, 30, null, out _);
        bool exempt = !FreezeCore.StillRising(climb, 0.03, 30, null, out _, hashExempt: true);
        Check(stableAnyway && climbHeld && healthy && slow && falling && zigzag && prodHeld && smallIgnored && off && exempt,
            $"trend rule: a climb of +4.7 % a window passes WindowsStable at RelTol 0.15 ({stableAnyway}) but is held ({why1}); flat (±0.3 %), slow (+0.6 %), falling, zigzag windows freeze; a top-3 product rising is held ({why2}); a 4th product rising is not looked at; TrendTol 0 = off; Tech-exempt hash ignored");
    }

    static void WakeRequest()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 371 + i); });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        bool frozen = sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Frozen;
        string r = FreezeManager.RequestWake(sim.F[1].planetId, "belt 827 cleared");
        sim.Run(1);
        var w = sim.M(1).LastWakes.Last();
        bool woke = sim.M(1).Mode == FactoryMode.Measuring && sim.M(1).Wakes[(int)WakeReason.Layout] == 1 && w.Note == "belt 827 cleared"
                    && sim.M(1).Core.QuickRef == null && sim.M(2).Mode == FactoryMode.Frozen && sim.M(2).Wakes.Sum() == 0;
        int restarts = sim.M(1).MeasureRestarts;
        sim.Run(100);
        FreezeManager.RequestWake(sim.F[1].planetId);
        sim.Run(1);
        bool restarted = sim.M(1).MeasureRestarts == restarts + 1 && sim.M(1).Mode == FactoryMode.Measuring;
        sim.Run(3 * 3600 + 10);
        bool refrozen = sim.M(1).Mode == FactoryMode.Frozen;
        Check(frozen && woke && restarted && refrozen && r.Contains("re-measure"),
            $"RequestWake: only that frozen factory wakes, as a Layout wake with the tool's note and no quick refreeze ({w}); a request while measuring restarts the windows; it freezes again after K fresh windows");
    }

    // ================================================================== fake game

    static GameMain gm;

    static void SetupGame(int n)
    {
        if (gm == null)
        {
            gm = (GameMain)FormatterServices.GetUninitializedObject(typeof(GameMain));
            typeof(UnityEngine.Object).GetField("m_CachedPtr", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(gm, new IntPtr(1));
            typeof(GameMain).GetProperty("instance").GetSetMethod(true).Invoke(null, new object[] { gm });
        }
        ItemProto.itemIds = StatIds;
        var data = (GameData)FormatterServices.GetUninitializedObject(typeof(GameData));
        data.history = (GameHistoryData)FormatterServices.GetUninitializedObject(typeof(GameHistoryData));
        data.statistics = (GameStatData)FormatterServices.GetUninitializedObject(typeof(GameStatData));
        data.statistics.production = (ProductionStatistics)FormatterServices.GetUninitializedObject(typeof(ProductionStatistics));
        data.statistics.production.factoryStatPool = new FactoryProductionStat[n];
        for (int i = 0; i < n; i++) { var st = new FactoryProductionStat(); st.Init(); data.statistics.production.factoryStatPool[i] = st; }
        data.factories = new PlanetFactory[n];
        data.factoryCount = n;
        data.dysonSpheres = new DysonSphere[1];
        data.gameDesc = (GameDesc)FormatterServices.GetUninitializedObject(typeof(GameDesc));
        data.gameDesc.galaxySeed = 18684627;
        GameMain.data = data;
        SetTech(1);
        SetLocal(null);
        GameMain.gameTick = T0;
    }

    static void SetTech(int t) => typeof(GameHistoryData).GetProperty("currentTech").GetSetMethod(true).Invoke(GameMain.data.history, new object[] { t });
    static void SetLocal(PlanetData p) => typeof(GameData).GetProperty("localPlanet").GetSetMethod(true).Invoke(GameMain.data, new object[] { p });

    static PlanetFactory MakeFactory(int index, int planetId, EPlanetType type = EPlanetType.Ocean, bool veinCollector = false, bool ejector = false, int maxM = 10000, bool relay = false)
    {
        var planet = (PlanetData)FormatterServices.GetUninitializedObject(typeof(PlanetData));
        planet.id = planetId; planet.type = type;
        planet.star = (StarData)FormatterServices.GetUninitializedObject(typeof(StarData));
        var f = (PlanetFactory)FormatterServices.GetUninitializedObject(typeof(PlanetFactory));
        typeof(PlanetFactory).GetProperty("index").GetSetMethod(true).Invoke(f, new object[] { index });
        typeof(PlanetFactory).GetProperty("planet").GetSetMethod(true).Invoke(f, new object[] { planet });
        f.entityCursor = 101; f.prebuildCursor = 1;
        var fs = (FactorySystem)FormatterServices.GetUninitializedObject(typeof(FactorySystem));
        fs.factory = f; fs.planet = planet; fs.ejectorCursor = 1; fs.siloCursor = 1;
        if (ejector) { fs.ejectorCursor = 2; fs.ejectorPool = new EjectorComponent[2]; fs.ejectorPool[1].id = 1; }
        f.factorySystem = fs;
        var ps = (PowerSystem)FormatterServices.GetUninitializedObject(typeof(PowerSystem));
        ps.genCursor = 1;
        f.powerSystem = ps;
        var st = (StationComponent)FormatterServices.GetUninitializedObject(typeof(StationComponent));
        st.id = 1; st.isVeinCollector = veinCollector; st.warperCount = 50; st.warperMaxCount = 1000;   // the test belt adds warpers without the game's max-50 gate
        st.storage = new StationStore[3];
        st.storage[0] = new StationStore { itemId = A, count = 9000, max = 10000, localLogic = ELogisticStorage.Demand };
        st.storage[1] = new StationStore { itemId = Mx, count = 0, max = maxM, localLogic = ELogisticStorage.Supply };
        st.storage[2] = new StationStore { itemId = B, count = 5000, max = 10000, localLogic = ELogisticStorage.Demand };
        var tr = (PlanetTransport)FormatterServices.GetUninitializedObject(typeof(PlanetTransport));
        tr.stationPool = new StationComponent[] { null, st };
        tr.stationCursor = 2;
        if (relay)
        {
            Array.Resize(ref st.storage, 4);
            st.storage[3] = new StationStore { itemId = Xr, count = 0, max = 1000, localLogic = ELogisticStorage.Supply };
            var st2 = (StationComponent)FormatterServices.GetUninitializedObject(typeof(StationComponent));
            st2.id = 2; st2.storage = new[] { new StationStore { itemId = Xr, count = 1000, max = 1000, localLogic = ELogisticStorage.Demand } };
            tr.stationPool = new StationComponent[] { null, st, st2 };
            tr.stationCursor = 3;
        }
        f.transport = tr;
        planet.factory = f;
        f.gameData = GameMain.data;
        GameMain.data.factories[index] = f;
        return f;
    }

    public static StationComponent St(PlanetFactory f) => f.transport.stationPool[1];

    /// <summary>The synthetic factory behind one station: consumes A and B, makes matrices; ships keep A / B up and take matrices.</summary>
    public sealed class Proc
    {
        public int[] PatA = { 2, 3, 2, 3, 3 };    // per tick, avg 2.6
        public int[] PatM = { 1, 1, 2 };          // avg 4/3
        public int ConsB = 1;
        public int Hash = 1000;
        public bool DeliverA = true, DeliverB = true, TakeM = true;
        public double Ramp;
        public bool Noise;
        public bool Mineral;
        public bool Alternate;   // A: 2 a tick, then 4 a tick, every 1800 ticks
        public int TakeEvery = 20, TakeAmount = 500;   // matrix pickups by ships
        public int DeliverAEvery = 20, DeliverAAmount = 1000;   // 1.3.3: A deliveries (lumpy / short supply)
        public bool Relay, PauseDrones;              // X: belt -> station 1 slot 3, drones -> station 2 slot 0, belt out
        public bool MineA;                           // A comes from "PlanetMiner": into the slot and registered as produced, logged
        public long[] FillA; public long FillStart;  // 0.9.3: per 1800-tick window from FillStart, A taken from slot 0 without consumption (belts filling)
        public static readonly Dictionary<int, Dictionary<int, long>> MinedLog = new Dictionary<int, Dictionary<int, long>>();
        public readonly Random Rnd = new Random(5);
        public long WarperReal;     // warpers used by "ships" while frozen

        public Action<PlanetFactory, FactoryProductionStat, long> BoxWork;   // 1.4.0: what the planet moves in / out of its boxes
        public Action<PlanetFactory, long> Launch;   // 1.2.0: the factory's ejectors / silos (calls LaunchHooks as the transpilers do)

        public void Phase1(PlanetFactory f, FactoryProductionStat st, long t)
        {
            Launch?.Invoke(f, t);
            var s = St(f);
            int a = PatA[t % 5];
            if (Ramp > 0) { long w = (t - T0) / 1800; a += (int)((w * (t % 4 + 1)) / 4 - (w * (t % 4)) / 4); }   // + window/4 a tick: +450 a window
            if (Noise && Rnd.NextDouble() < 0.3) a++;
            if (Alternate) a = ((t - T0) / 1800) % 2 == 0 ? 2 : 4;
            a = Math.Min(a, Math.Max(0, s.storage[0].count));     // a belt cannot take what the slot does not have
            s.storage[0].count -= a; st.consumeRegister[A] += a;
            if (FillA != null && t >= FillStart && (t - FillStart) / 1800 < FillA.Length)
            {   // A pushed onto empty belts: leaves the tower, nothing consumes it (no statistics)
                long w = FillA[(t - FillStart) / 1800], k = (t - FillStart) % 1800;
                s.storage[0].count -= (int)(w * (k + 1) / 1800 - w * k / 1800);
            }
            int b = Math.Min(ConsB, Math.Max(0, s.storage[2].count));
            s.storage[2].count -= b; st.consumeRegister[B] += b;
            st.hashRegister += Hash;
        }

        public void Transport(PlanetFactory f, FactoryManager mgr, FactoryProductionStat st, long t, bool frozen)
        {
            var s = St(f);
            if (t % 20 == f.index % 20)
            {
                if (DeliverB && s.storage[2].count < 5000) s.storage[2].count += 200;
            }
            if (t % DeliverAEvery == f.index % DeliverAEvery)
            {
                if (DeliverA && s.storage[0].count < s.storage[0].max - DeliverAAmount) s.storage[0].count += DeliverAAmount;
            }
            if (MineA && t % 20 == f.index % 20)
            {
                s.storage[0].count += 52; st.productRegister[A] += 52;
                if (!MinedLog.TryGetValue(f.index, out var lg)) MinedLog[f.index] = lg = new Dictionary<int, long>();
                lg.TryGetValue(A, out long v); lg[A] = v + 52;
            }
            if (TakeM && t % TakeEvery == f.index % TakeEvery && s.storage[1].count >= TakeAmount)
            {
                int inc = (int)((long)s.storage[1].inc * TakeAmount / s.storage[1].count);
                s.storage[1].count -= TakeAmount; s.storage[1].inc -= inc;
            }
            if (Relay && !PauseDrones && t % 20 == 3)
            {
                var b = f.transport.stationPool[2];
                int mv = Math.Min(Math.Max(0, s.storage[3].count), Math.Min(40, b.storage[0].max - b.storage[0].count));
                if (mv > 0) { s.storage[3].count -= mv; b.storage[0].count += mv; }
            }
            if (t % 600 == 7) { s.warperCount -= 1; st.consumeRegister[Wp] += 1; if (frozen) WarperReal++; }
            if (Mineral && mgr.IsActive)
            {
                int n = t % 4 == 0 ? 1 : 0;   // what UpdateVeinCollection moves in; the upstream postfix records it on working ticks
                s.storage[0].count += n;
                mgr.SetMineral(s, n);
            }
        }

        public void Phase2(PlanetFactory f, FactoryProductionStat st, long t)
        {
            BoxWork?.Invoke(f, st, t);
            var s = St(f);
            int m = Math.Min(PatM[t % 3], Math.Max(0, s.storage[1].max - s.storage[1].count));   // a full slot blocks the belt
            s.storage[1].count += m; s.storage[1].inc += 4 * m; st.productRegister[Mx] += m;
            if (t % 900 == 3) s.warperCount += 1;   // warpers from a belt (non-transport)
            if (Relay && s.storage[3].count < s.storage[3].max) s.storage[3].count += 1;                       // X from the belt
            if (Relay) { var b = f.transport.stationPool[2]; if (b.storage[0].count > 0) b.storage[0].count -= 1; } // X to the belt
        }
    }

    public sealed class Sim
    {
        public PlanetFactory[] F;
        public Proc[] P;
        public FactoryProductionStat[] Pool;
        public long T = T0;
        readonly PlanetFactory[] work, idle;
        readonly long[] times;
        static readonly MethodInfo prepare = typeof(ManagerLogic).GetMethod("PrepareTick", All, null, new[] { typeof(int) }, null);
        static readonly MethodInfo gameTick = typeof(ManagerLogic).GetMethod("GameTick", All, null, new[] { typeof(FactoryProductionStat[]), typeof(int) }, null);
        static readonly FieldInfo idleHash = typeof(ManagerLogic).GetField("totalHashByIdle", All);

        // observation of the current frozen period of each factory
        public long[] FrozenTicks, HashFrozen, ProdStart, ConsAStart, ConsWStart, WarpApplied, IncApplied1, FreezeTick;
        public long[][] Applied;
        public long[][] Snapshot;   // NumCount etc. at freeze: core arrays are kept by reference
        FactoryMode[] last;
        public bool IdleHashOk = true;
        public int WorkCount;
        public Action<Sim> EveryTick;
        public Action<Sim, int> OnFreezeStart;   // factory i froze this tick (before its first frozen frame)
        public Action<Sim> BeforeFrame;       // task 701 (GalacticTransport: a supplier's vessels loaded at dispatch), before everything
        public DysonSphere Sphere;            // receivers: emulate BeforeGameTick (801) and the power-phase requests (1201)
        public long[] ReceiverReq;            // per factory: request a tick while simulated
        public long FrozenReqSum;             // what frozen factories added at frame begin

        public Sim(int n)
        {
            F = new PlanetFactory[n]; P = new Proc[n];
            work = new PlanetFactory[n]; idle = new PlanetFactory[n]; times = new long[n];
            FrozenTicks = new long[n]; HashFrozen = new long[n]; ProdStart = new long[n]; ConsAStart = new long[n]; ConsWStart = new long[n];
            WarpApplied = new long[n]; IncApplied1 = new long[n]; FreezeTick = new long[n];
            Applied = new long[n][]; last = new FactoryMode[n];
            for (int i = 0; i < n; i++) Applied[i] = new long[3];
            Pool = GameMain.data.statistics.production.factoryStatPool;
            MainManager.Init();
        }

        public FactoryManager M(int i) => MainManager.Factories[i];

        public static long Total(FactoryProductionStat st, int id, int slot)
        {
            int pi = st.productIndices[id];
            return pi > 0 ? st.productPool[pi].total[slot] : 0;
        }

        public void Run(long ticks) { for (long k = 0; k < ticks; k++) Tick(); }

        public void Tick()
        {
            GameMain.gameTick = T;
            int n = F.Length;
            BeforeFrame?.Invoke(this);
            WorkCount = MainManager.SetFactories(work, idle, times);
            for (int i = 0; i < n; i++)
            {
                var m = M(i);
                if (m.Mode == FactoryMode.Frozen && last[i] != FactoryMode.Frozen)
                {
                    FrozenTicks[i] = 0; HashFrozen[i] = 0; WarpApplied[i] = 0; IncApplied1[i] = 0; FreezeTick[i] = T; P[i].WarperReal = 0;
                    Array.Clear(Applied[i], 0, 3);
                    ProdStart[i] = Total(Pool[i], Mx, 6); ConsAStart[i] = Total(Pool[i], A, 13); ConsWStart[i] = Total(Pool[i], Wp, 13);
                    OnFreezeStart?.Invoke(this, i);
                }
                last[i] = m.Mode;
            }
            for (int i = 0; i < n; i++) prepare.Invoke(null, new object[] { i });
            if (Sphere != null) { Sphere.energyReqCurrentTick = 0; FreezeManager.AddFrozenDysonRequests(); FrozenReqSum += Sphere.energyReqCurrentTick; }
            FreezeManager.AddFrozenLaunches();   // 1.2.0: frame begin (a no-op without frozen launchers)
            for (int i = 0; i < n; i++) if (M(i).IsActive) { M(i).StationBeforeTick(); M(i).DysonBeforeTick(); }
            if (Sphere != null && ReceiverReq != null)
                for (int i = 0; i < n; i++) if (M(i).IsActive && ReceiverReq[i] > 0) { F[i].powerSystem.genPool[1].capacityCurrentTick = ReceiverReq[i]; Sphere.energyReqCurrentTick += ReceiverReq[i]; }
            FreezeManager.CaptureReceiverRequests();   // start of task 1301
            if (Sphere != null && ReceiverReq != null)   // PowerSystem.GameTick: EnergyCap_Gamma scales the capacity by the response
                for (int i = 0; i < n; i++) if (M(i).IsActive && ReceiverReq[i] > 0) F[i].powerSystem.genPool[1].capacityCurrentTick = (long)(ReceiverReq[i] * (double)Sphere.energyRespCoef);
            for (int i = 0; i < n; i++) if (M(i).IsActive) P[i].Phase1(F[i], Pool[i], T);
            for (int i = 0; i < n; i++) if (M(i).IsActive) M(i).StationBeforeTransport();
            for (int i = 0; i < n; i++) P[i].Transport(F[i], M(i), Pool[i], T, M(i).Mode == FactoryMode.Frozen);
            for (int i = 0; i < n; i++) if (M(i).IsActive) M(i).StationAfterTransport();
            for (int i = 0; i < n; i++) if (M(i).IsActive) P[i].Phase2(F[i], Pool[i], T);
            idleHash.SetValue(null, 0L);
            long expectIdleHash = 0;
            for (int i = 0; i < n; i++)
            {
                var s = St(F[i]);
                var before = s.storage.Select(x => (long)x.count).ToArray();
                long w0 = s.warperCount, inc0 = s.storage[1].inc;
                gameTick.Invoke(null, new object[] { Pool, i });
                if (!M(i).IsActive) expectIdleHash += Pool[i].hashRegister;
                if (M(i).Mode == FactoryMode.Frozen && !M(i).IsActive)
                {
                    FrozenTicks[i]++;
                    for (int k = 0; k < 3 && k < s.storage.Length; k++) Applied[i][k] += s.storage[k].count - before[k];
                    WarpApplied[i] += s.warperCount - w0;
                    IncApplied1[i] += s.storage[1].inc - inc0;
                    HashFrozen[i] += Pool[i].hashRegister;
                }
            }
            if ((long)idleHash.GetValue(null) != expectIdleHash) IdleHashOk = false;
            EveryTick?.Invoke(this);
            T++;
        }

        /// <summary>Everything a frozen period of factory i moved / registered equals trunc(ticks x num / den), exactly.</summary>
        public bool ExactFrozen(int i, out string why)
        {
            var c = M(i).Core;
            long mt = FrozenTicks[i];
            var l = c.Layout;
            why = "";
            for (int s = 0; s < l.SlotCount; s++)
            {
                long expect = Trunc(mt, c.NumCount[s], c.Den);
                if (s == 0 && l.VeinCollector[0]) expect += Trunc(mt, c.NumMineral[0], c.Den);
                if (Applied[i][s] != expect) { why += $" slot{s} {Applied[i][s]} vs {expect};"; }
            }
            if (WarpApplied[i] != Trunc(mt, c.NumWarp[0], c.Den)) why += $" warper {WarpApplied[i]} vs {Trunc(mt, c.NumWarp[0], c.Den)};";
            if (IncApplied1[i] != Trunc(mt, c.NumInc[1], c.Den)) why += $" inc {IncApplied1[i]} vs {Trunc(mt, c.NumInc[1], c.Den)};";
            int im = Array.IndexOf(c.StatItems, Mx), ia = Array.IndexOf(c.StatItems, A);
            long prod = Total(Pool[i], Mx, 6) - ProdStart[i], consA = Total(Pool[i], A, 13) - ConsAStart[i], consW = Total(Pool[i], Wp, 13) - ConsWStart[i];
            if (prod != Trunc(mt, c.NumProd[im], c.Den)) why += $" stat {Mx} {prod} vs {Trunc(mt, c.NumProd[im], c.Den)};";
            if (consA != Trunc(mt, c.NumCons[ia], c.Den)) why += $" stat consume {A} {consA} vs {Trunc(mt, c.NumCons[ia], c.Den)};";
            if (consW != P[i].WarperReal) why += $" warper statistics {consW} vs real {P[i].WarperReal};";
            if (HashFrozen[i] != Trunc(mt, c.NumPower[4], c.Den)) why += $" hash {HashFrozen[i]} vs {Trunc(mt, c.NumPower[4], c.Den)};";
            return why.Length == 0;
        }
    }

    static Sim World(int n, Action<int, Sim> make)
    {
        SetupGame(n);
        var sim = new Sim(n);
        for (int i = 0; i < n; i++) { sim.P[i] = new Proc(); make(i, sim); }
        return sim;
    }

    // ================================================================== 2. scenarios

    static void Steady()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(7, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 101 + i, i == 4 ? EPlanetType.Gas : EPlanetType.Ocean, veinCollector: i == 3, ejector: i == 5);
            if (i == 2) s.P[i].Noise = true;
            if (i == 3) s.P[i].Mineral = true;
            if (i == 6) s.P[i].Ramp = 1;
            int sorters = i == 0 ? 5 : i == 1 ? 3 : 0;
            s.F[i].factorySystem.inserterCursor = sorters + 1; s.F[i].factorySystem.inserterPool = new InserterComponent[sorters + 1];
            for (int q = 1; q <= sorters; q++) s.F[i].factorySystem.inserterPool[q].id = q;
        });
        SetLocal(sim.F[0].planet);
        Console.WriteLine("        world: 0 local, 1 steady, 2 noisy, 3 vein collector, 4 gas giant, 5 EM-rail ejector, 6 ramping (+450 A a window); N = 1, Auto, W = 1800, K = 3");
        sim.Run(5400);
        Check(sim.M(1).Mode == FactoryMode.Measuring && sim.M(1).Core.WindowIndex == 3 && sim.M(1).PendingFreeze,
            "steady factory still Measuring after 5399 + 1 measured ticks (freeze is applied at the start of the next tick)");
        sim.Run(1);
        var m1 = sim.M(1);
        Check(m1.Mode == FactoryMode.Frozen && m1.ModeSince == T0 + 5400 && m1.Freezes == 1, $"steady factory frozen exactly after K x W = 5400 ticks (mode {m1.Mode}, since {m1.ModeSince - T0})");
        var c = m1.Core;
        int im = Array.IndexOf(c.StatItems, Mx), ia = Array.IndexOf(c.StatItems, A), iw = Array.IndexOf(c.StatItems, Wp);
        Check(c.Den == 5400 && c.NumCount[0] == -14040 && c.NumCount[1] == 7200 && c.NumCount[2] == -5400 && c.NumWarp[0] == 6,
            $"measured station rates exact: A {c.NumCount[0]}/{c.Den} (-2.6 a tick), matrix {c.NumCount[1]} (+4/3), B {c.NumCount[2]} (-1), belt warpers {c.NumWarp[0]} (ships' deliveries excluded)");
        Check(c.NumProd[im] == 7200 && c.NumCons[ia] == 14040 && (iw < 0 || c.NumCons[iw] == 0) && c.NumPower[4] == 5_400_000,
            $"measured statistics: matrix product {c.NumProd[im]}, A consume {c.NumCons[ia]}, warper consume excluded ({(iw < 0 ? "none" : c.NumCons[iw].ToString())}), hash {c.NumPower[4]}");
        Check(c.Class[0] == SlotClass.High && c.Class[1] == SlotClass.Low && c.Class[2] == SlotClass.Mid && c.Slack[0] == 1560 && c.Slack[2] == 600,
            $"slot classes high / low / mid ({c.Class[0]}, {c.Class[1]}, {c.Class[2]}), slack = |rate| x 600 >= 64 ({c.Slack[0]}, {c.Slack[1]}, {c.Slack[2]})");
        Check(sim.M(2).Mode == FactoryMode.Frozen && sim.M(3).Mode == FactoryMode.Frozen && sim.M(3).Core.NumMineral[0] == 1350,
            $"noisy factory frozen (within tolerance); vein collector frozen with mineral {sim.M(3).Core.NumMineral[0]}/5400");
        Check(sim.M(0).Mode == FactoryMode.Normal && sim.M(4).Mode == FactoryMode.Normal && sim.M(5).Mode == FactoryMode.Normal,
            "local factory, gas giant and the factory with an EM-rail ejector stay Normal");
        Check(sim.M(6).Mode == FactoryMode.Measuring && sim.M(6).Core.LastUnstable.StartsWith("item " + A),
            $"ramping factory keeps measuring (last check: {sim.M(6).Core.LastUnstable})");
        Check(MainManager.AnyIdle && sim.WorkCount == 4, $"N = 1 with frozen factories: the work array is used (AnyIdle), {sim.WorkCount} of 7 factories work");
        Check(FreezeManager.StatDivisor(1) == 0 && FreezeManager.StatDivisor(6) == 1 && FreezeManager.StatDivisor(0) == 1 && FreezeManager.StatDivisor(4) == 1,
            "StatDivisor: frozen 0, measuring 1, local 1, gas giant 1 (N = 1)");

        sim.Run(20000);
        bool stays = sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Frozen && sim.M(3).Mode == FactoryMode.Frozen;
        Check(stays && sim.M(6).Mode == FactoryMode.Measuring, "20000 ticks later: the three still frozen (no wake), the ramping one still measuring");
        foreach (int i in new[] { 1, 2, 3 })
            Check(sim.ExactFrozen(i, out string why), $"factory {i}, {sim.FrozenTicks[i]} frozen ticks: every slot, inc, warpers, mineral, statistics (product, consume, hash) moved exactly trunc(ticks x sum / (K x W)); warper statistics = the real transport use{why}");
        var s1 = St(sim.F[1]);
        Check(s1.storage[0].count > 8000 && s1.storage[0].count <= 10000 && s1.storage[1].count < 600 && s1.storage[2].count > 4700 && s1.storage[2].count < 5300,
            $"frozen station keeps its levels with the ships still running (A {s1.storage[0].count}, matrix {s1.storage[1].count}, B {s1.storage[2].count})");
        Check(sim.IdleHashOk, "research hash of idle factories handed to Lab_IdleTick == the registers (every tick)");
        string report = FreezeManager.Report();
        var diag = FreezeManager.GetDiagnostics();
        var d1 = diag[1];
        Check(d1.Mode == "Frozen" && d1.Freezes == 1 && d1.TicksMeasuring == 5400 && d1.TicksFrozen == 20001 && d1.TopItemsPerMinute.Count == 3
              && d1.TopItemsPerMinute[0].Key == A && Math.Abs(d1.TopItemsPerMinute[0].Value + 9360) < 1e-9 && d1.FrozenHashPerMinute == 3_600_000
              && report.Contains("4 frozen") == false && report.Contains("3 frozen, 1 measuring, 3 normal"),
            $"diagnostics: mode, ticks per mode, freezes, top items per minute (A {d1.TopItemsPerMinute.FirstOrDefault().Value}), hash per minute; report: {report.Split('\n').Last(x => x.Length > 0).Trim()}");
        Console.WriteLine("        " + report.Split('\n')[2].Trim());
        FreezeManager.Shares(diag, out double tickShare, out double entityShare);
        Check(Math.Abs(entityShare - 3.0 / 7) < 1e-9 && diag.All(x => x.EntityCount == 100) && Math.Abs(tickShare - 3 * 20001.0 / (7 * 25401)) < 1e-9 && report.Contains("entities"),
            $"entity-weighted frozen share {entityShare:P1} (3 of 7 equal factories), tick share {tickShare:P1}");
        Check(diag[6].WorstItems.Count == 2 && diag[6].WorstItems[0].StartsWith("item " + A) && diag[6].WorstItems[0].Contains("tolerance"),
            $"measuring factory shows the two worst items of the last check: {string.Join("; ", diag[6].WorstItems)}");
        Check(diag[0].InserterCount == 5 && diag[1].InserterCount == 3 && report.Contains("active sorters 5"), "sorter count per factory; active (not frozen) sorters in the summary");
    }

    static void Wakes()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var ow = O(12000); ow.ThrottleWake = 0.25;   // starved B: s = 1 / 3.6 of the pooled input flow
        FreezeManager.Configure(FreezeMode.Auto, "", ow);
        var sim = World(7, (i, s) => s.F[i] = MakeFactory(i, 201 + i));
        Console.WriteLine("        world: 7 steady factories, none local; MaxTicks = 12000");
        sim.Run(5401);
        Check(Enumerable.Range(0, 7).All(i => sim.M(i).Mode == FactoryMode.Frozen), "all seven frozen");
        long tf = sim.T;
        long tLocal = -1, tEntity = -1, tSlot = -1, tMax = -1;
        var wakeTick = new long[7];
        long minB2 = long.MaxValue;
        sim.EveryTick = s =>
        {
            minB2 = Math.Min(minB2, St(s.F[2]).storage[2].count);
            for (int i = 0; i < 7; i++) if (wakeTick[i] == 0 && s.M(i).Mode != FactoryMode.Frozen) wakeTick[i] = s.T;
        };
        sim.P[1].DeliverA = false;                 // regime: high slot drains
        sim.P[2].DeliverB = false;                 // bounds: mid slot runs negative
        SetLocal(sim.F[3].planet); tLocal = sim.T; // the player arrives
        sim.F[4].entityCursor++; tEntity = sim.T;  // something built
        sim.Run(100);
        St(sim.F[5]).storage[2].itemId = 1199; tSlot = sim.T;  // a slot's item changed
        sim.Run(1);
        SetLocal(null);
        long until = tf - 1 + 12000 + 6 * 12000 / 7 + 5;   // factory 6's deadline carries the stagger offset 6/7 x MaxTicks
        while (sim.T < until) sim.Tick();
        tMax = wakeTick[6];
        var m = Enumerable.Range(0, 7).Select(sim.M).ToArray();
        Check(m[1].Wakes[(int)WakeReason.Regime] >= 1 && m[1].Wakes[(int)WakeReason.Bounds] == 0,
            $"regime: high-class slot below 0.5 max wakes it (wakes {W(m[1])}, first after {wakeTick[1] - tf} ticks)");
        Check(m[2].Wakes[(int)WakeReason.Throttle] == 1 && m[2].Wakes[(int)WakeReason.Bounds] == 0 && m[2].Wakes[(int)WakeReason.Regime] == 0 && m[2].Freezes == 2 && minB2 >= 0,
            $"starved input: the mid slot stops at 0 (lowest {minB2}), the throttle (s 0.28 > ThrottleWake 0.25, RegimeTicks 1 here) wakes it, not Bounds / Regime; at zero flow it freezes again and stays (wakes {W(m[2])}, after {wakeTick[2] - tf} ticks, freezes {m[2].Freezes})");
        var bd = m[2].LastWakes.First();
        Check(bd.Reason == WakeReason.Throttle && bd.StationId == 1 && bd.Slot == 2 && bd.ItemId == B && bd.Count == 0 && bd.Max == 10000 && Math.Abs(bd.RatePerMinute + 3600) < 1e-9 && bd.Class == "Mid",
            $"throttle wake detail (starved input): {bd}");
        var rd = m[1].LastWakes.First();
        Check(rd.Reason == WakeReason.Regime && rd.Slot == 0 && rd.ItemId == A && rd.Count * 2 < 10000 && rd.Class == "High" && Math.Abs(rd.RatePerMinute + 9360) < 1e-9,
            $"regime wake detail: {rd}");
        var ld = m[5].LastWakes.First();
        Check(ld.Reason == WakeReason.Layout && ld.Slot == 2 && ld.ItemId == 1199 && ld.Note.Contains("1102") && m[3].LastWakes.First().Note == "local planet" && m[6].LastWakes.First().Reason == WakeReason.MaxTicks,
            $"layout / local / max-ticks details: {ld}; {m[3].LastWakes.First()}; {m[6].LastWakes.First()}");
        Check(m[3].Wakes[(int)WakeReason.Local] == 1 && wakeTick[3] == tLocal && m[3].Freezes == 2,
            $"local: the player's planet wakes on the next tick to Normal (wakes {W(m[3])}), measuring again after the player left ({m[3].Mode}, freezes {m[3].Freezes})");
        Check(m[4].Wakes[(int)WakeReason.Layout] == 1 && wakeTick[4] - tEntity < 60,
            $"layout: entity count change wakes it within 60 ticks ({wakeTick[4] - tEntity}; wakes {W(m[4])})");
        Check(m[5].Wakes[(int)WakeReason.Layout] == 1 && wakeTick[5] == tSlot + 1 && m[5].Core != null && m[5].Core.Layout.ItemId[2] == 1199,
            $"layout: a slot's item change wakes it at once ({wakeTick[5] - tSlot} ticks), the new measurement has the new item (wakes {W(m[5])})");
        Check(m[6].Wakes[(int)WakeReason.MaxTicks] == 1 && tMax == tf - 1 + 12000 + 6 * 12000 / 7 && m[6].Wakes.Sum() == 1,
            $"max ticks: factory 6 of 7 re-measured MaxTicks + 6/7 MaxTicks after freezing ({tMax - (tf - 1)}; wakes {W(m[6])})");
        Check(m[0].Wakes[(int)WakeReason.MaxTicks] == 1 && m[0].Wakes.Sum() == 1, $"untouched factory only re-measured by MaxTicks (wakes {W(m[0])})");
        // after its regime wake, factory 1 runs dry: the flow becomes 0 and it freezes again with a low slot
        for (int k = 0; k < 30000 && !(m[1].Mode == FactoryMode.Frozen && m[1].Freezes >= 2); k++) sim.Tick();
        Check(m[1].Mode == FactoryMode.Frozen && m[1].Freezes >= 2 && m[1].Core.NumCount[0] == 0 && m[1].Core.Class[0] == SlotClass.Low,
            $"the drained factory freezes again at zero flow of A, slot class low (freezes {m[1].Freezes}, mode {m[1].Mode})");
        sim.P[1].DeliverA = true;
        int w0 = m[1].Wakes[(int)WakeReason.Regime];
        sim.Run(300);
        Check(m[1].Wakes[(int)WakeReason.Regime] == w0 + 1, $"deliveries resume: the low slot above 0.5 max wakes it again (regime wakes {m[1].Wakes[(int)WakeReason.Regime]})");
    }
    // the options the round-1 scenarios were written for (W 1800, RelTol 0.03, slack 600, regime at once, no growth, no low-flow rule)
    static FreezeOptions O(int maxTicks = 36000) => new FreezeOptions { WindowTicks = 1800, RelTol = 0.03, PlanetRelTol = 0, MaxTicks = maxTicks, SlackTicks = 600, RegimeTicks = 1, GrowAfter = 1000, LowFlowPerMin = 0, UnstableAfter = 1000, Model = FreezeModel.C, CatchUp = true };

    static void Defaults()
    {
        var o = new FreezeOptions();
        Check(!o.Launchers, "1.2.0: FreezeLaunchers off by default");
        Check(o.WindowTicks == 3600 && o.StableWindows == 3 && o.RelTol == 0.15 && o.AbsTol == 30 && o.PlanetRelTol == 0.01 && o.SlackTicks == 3600 && o.MaxTicks == 36000 && o.RegimeTicks == 1800 && o.GrowAfter == 4 && o.MaxWindowMult == 4 && o.LowFlowPerMin == 30000 && o.ThrottleWake == 2 && o.ThrottleAvgWake == 2 && o.UnstableAfter == 4 && o.UnstableN == 1 && o.QuickRefreeze && o.Model == FreezeModel.H && !o.CatchUp && o.TrendTol == 0.03,
            "defaults: W 3600, K 3, RelTol 0.15, AbsTol 30, PlanetRelTol 0.01, SlackTicks 3600, MaxTicks 36000, RegimeTicks 1800, GrowAfter 4, MaxWindowMult 4, LowFlowPerMin 30000, throttle wakes off (2), UnstableAfter 4, UnstableN 1 (slow measuring off), QuickRefreeze on, FreezeModel G, catch-up off, TrendTol 0.03");
        string t2 = FreezeManager.SetOption("RegimeTicks", 900) + FreezeManager.SetOption("GrowAfter", 3) + FreezeManager.SetOption("MaxWindowMult", 8) + FreezeManager.SetOption("LowFlowPerMin", 12345);
        var oo = FreezeManager.Options;
        FreezeManager.SetOption("UnstableN", 4);
        Check(FreezeManager.Options.UnstableN == 5, "UnstableN even -> made odd (5)");
        Check(oo.RegimeTicks == 900 && oo.GrowAfter == 3 && oo.MaxWindowMult == 8 && oo.LowFlowPerMin == 12345 && t2.Contains("LowFlowPerMin=12345"), "SetOption RegimeTicks / GrowAfter / MaxWindowMult / LowFlowPerMin");
        FreezeManager.Configure(FreezeMode.Auto, "", new FreezeOptions());
        string t = FreezeManager.SetOption("FreezePlanetRelTol", 0.02);
        Check(FreezeManager.Options.PlanetRelTol == 0.02 && t.Contains("PlanetRelTol=0.02"), $"SetOption PlanetRelTol ({t})");
    }

    static WindowRecord Win3(SlotLayout l, long a, long b, long c, long hash)
    {
        var w = new WindowRecord(l);
        w.Count[0] = a; w.Count[1] = b; w.Count[2] = c; w.Power[4] = hash;
        w.Close(l);
        return w;
    }

    static void PlanetTerm()
    {
        var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { new[] { 1112, Ore, 1210 } }, new List<int[]> { new[] { 100, 100, 100 } });
        // small buffer item changing sign next to a big flow (the half-size white planet of the run)
        var w = new[] { Win3(l, -343, -300000, 50, 1000), Win3(l, 2153, -302000, 60, 1000), Win3(l, 400, -301000, 55, 1000) };
        var worst = new List<FreezeCore.PairCheck>();
        bool with = FreezeCore.WindowsStable(w, 30, 0.15, 0.01, out _, worst);
        bool without = !FreezeCore.WindowsStable(w, 30, 0.15, 0, out string why);
        Check(with && without && worst.Count == 2 && worst[0].ItemId == 1112 && worst[0].A == -343 && worst[0].B == 2153 && Math.Abs(worst[0].Tol - (30 + 0.15 * 2153 + 0.01 * 302000)) < 1e-6,
            $"planet term: item 1112 -343 vs 2153 passes with 0.01 x 302000 (worst: {string.Join("; ", worst)}), fails without it ({why})");
        // the pair rule uses max(|a|, |b|) of that pair: 1000 vs 1200 is 16.7 % of the larger -> outside 0.15 unless abs / planet terms help
        var w2 = new[] { Win3(l, 1000, 1, 0, 0), Win3(l, 1200, 1, 0, 0), Win3(l, 1000, 1, 0, 0) };
        bool pair = !FreezeCore.WindowsStable(w2, 0, 0.15, 0, out _) && FreezeCore.WindowsStable(w2, 0, 0.17, 0, out _);
        // the planet term does not apply to the research hash
        var w3 = new[] { Win3(l, 0, -300000, 0, 1_000_000), Win3(l, 0, -300000, 0, 1_200_000), Win3(l, 0, -300000, 0, 1_000_000) };
        var worst3 = new List<FreezeCore.PairCheck>();
        bool hash = !FreezeCore.WindowsStable(w3, 30, 0.15, 0.5, out string why3, worst3) && worst3[0].ItemId == -1;
        Check(pair && hash, $"pair tolerance uses max(|a|,|b|) of the pair; the planet term does not cover the hash ({why3})");
    }

    static void ClassRule()
    {
        var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { new[] { A, Mx, B, Ore } }, new List<int[]> { new[] { 10000, 10000, 10000, 10000 } });
        var core = new FreezeCore(l, O());
        for (int k = 0; k < 3; k++)
        {
            var w = new WindowRecord(l);
            // slot 0 always above 0.85, slot 1 always below 0.15, slot 2 averages ~0.95 but dips to 7000 once (a ship load),
            // slot 3 averages ~0.05 but peaks at 1600 once
            for (int t = 0; t < 1800; t++)
            {
                w.Sample(0, 9000 + t % 900); w.Sample(1, t % 1400);
                w.Sample(2, k == 1 && t == 900 ? 7000 : 9600); w.Sample(3, k == 2 && t == 5 ? 1600 : 400);
            }
            w.Close(l);
            core.Recent.Add(w);
        }
        core.Freeze(new int[1]);
        Check(core.Class[0] == SlotClass.High && core.Class[1] == SlotClass.Low && core.Class[2] == SlotClass.Mid && core.Class[3] == SlotClass.Mid
              && core.MinSeen[2] == 7000 && core.MaxSeen[3] == 1600,
            $"class low / high only if every sample of the K windows stayed below 0.15 / above 0.85 of max ({core.Class[0]}, {core.Class[1]}, {core.Class[2]}, {core.Class[3]}); one dip / peak makes it mid");
        Check(core.CheckSlot(2, 1000) == null && core.CheckSlot(3, 9000) == null && core.CheckSlot(0, 4000) == WakeReason.Regime && core.CheckSlot(1, 6000) == WakeReason.Regime,
            "mid slots never wake by regime; high / low ones still do (rule unchanged)");
    }

    static void TechMining()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(3, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 351 + i);
            if (i == 1) { var fs = s.F[i].factorySystem; fs.minerCursor = 2; fs.minerPool = new MinerComponent[2]; fs.minerPool[1].id = 1; }
            else { s.F[i].factorySystem.minerCursor = 1; s.F[i].veinCursor = 12; s.F[i].veinPool = new VeinData[12]; }
        });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        Check(sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Frozen, "factory with a mining machine and one without frozen");
        GameMain.data.history.miningSpeedScale += 1;
        sim.Run(1);
        Check(sim.M(1).Wakes[(int)WakeReason.Tech] == 1 && sim.M(1).Mode == FactoryMode.Measuring && sim.M(2).Mode == FactoryMode.Frozen,
            $"mining speed changed: only the factory with vanilla miners wakes; one with veins only (PlanetMiner mines it live) stays frozen ({sim.M(1).LastWakes.Last()})");
    }

    static void SlackAndRegime()
    {
        var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { new[] { 1143, A } }, new List<int[]> { new[] { 20000, 10000 } });
        var core = new FreezeCore(l, new FreezeOptions());
        for (int k = 0; k < 3; k++)
        {
            var w = new WindowRecord(l);
            w.Count[0] = 11333 * 3600 / 3600; // +11333 a minute: a pinned output slot
            for (int t = 0; t < 3600; t++) { w.Sample(0, 16691 + t % 3300); w.Sample(1, 9000); }
            w.Close(l);
            core.Recent.Add(w);
        }
        core.Freeze(new int[1]);
        Check(core.Slack[0] == 11333 && core.CheckSlot(0, 20000 + 6000) == null && core.CheckSlot(0, 20000 + 11400, 1) == WakeReason.Bounds,
            $"slack default 3600 ticks of the rate: +11333/min -> slack {core.Slack[0]}; 6000 over max (10 s without a ship) no wake, 11400 over wakes");
        bool early = false;
        for (int t = 0; t < 1799; t++) if (core.CheckSlot(1, 1491) != null) early = true;
        bool reset = core.CheckSlot(1, 9000) == null;
        int wakeAt = -1;
        for (int t = 1; t <= 2000 && wakeAt < 0; t++) if (core.CheckSlot(1, 1491) == WakeReason.Regime) wakeAt = t;
        Check(!early && reset && wakeAt == 1800, $"regime needs RegimeTicks = 1800 consecutive ticks: 1799 below half then a recovery -> no wake; then wakes on tick {wakeAt}");
    }

    static void RegimeSim()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.RegimeTicks = 1800;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => s.F[i] = MakeFactory(i, 801 + i));
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1);
        Check(m.Mode == FactoryMode.Frozen && m.Core.Class[0] == SlotClass.High, "high slot frozen");
        St(sim.F[1]).storage[0].count = 3000;   // one big drop, the ships refill it within ~60 ticks
        sim.Run(3000);
        Check(m.Mode == FactoryMode.Frozen && m.Wakes.Sum() == 0, "a single short dip below half max does not wake (RegimeTicks 1800)");
        sim.P[1].DeliverA = false;
        long below = -1, woke = -1;
        sim.EveryTick = s => { if (below < 0 && St(s.F[1]).storage[0].count * 2 < 10000) below = s.T; if (woke < 0 && s.M(1).Mode != FactoryMode.Frozen) woke = s.T; };
        sim.Run(6000);
        Check(m.Wakes[(int)WakeReason.Regime] == 1 && woke - below >= 1800 && woke - below <= 1801, $"a lasting drain wakes it {woke - below} ticks after crossing half max");
    }

    static void AdaptiveAndLowFlow()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        // A's consumption alternates 2 / 4 a tick every 1800 ticks: 1800-tick windows always disagree, 3600-tick ones agree
        var o = O(); o.GrowAfter = 2; o.MaxWindowMult = 4;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 851 + i); s.P[i].Alternate = true; });
        SetLocal(sim.F[0].planet);
        sim.Run(7201);
        var m = sim.M(1);
        Check(m.Mode == FactoryMode.Measuring && m.WindowMult == 2 && m.Core.Window == 3600 && m.MeasureRestarts == 1,
            $"after 2 failed comparisons the window doubles to {m.Core?.Window} and the windows restart (restarts {m.MeasureRestarts})");
        sim.Run(3 * 3600 + 1);
        Check(m.Mode == FactoryMode.Frozen && m.Core.Den == 3 * 3600 && m.Core.NumCount[0] == -3 * 3 * 3600 && !m.Core.LowFlowFreeze,
            $"with 3600-tick windows it freezes on the true average (A {m.Core.NumCount[0]}/{m.Core.Den} = -3 a tick)");
        SetLocal(sim.F[1].planet); sim.Run(1); SetLocal(sim.F[0].planet); sim.Run(1);
        Check(m.WindowMult == 1 && m.Core.Window == 1800, "after a wake the window is back to W");

        var o2 = O(); o2.LowFlowPerMin = 30000;
        FreezeManager.Configure(FreezeMode.Auto, "", o2);
        var sim2 = World(2, (i, s) => { s.F[i] = MakeFactory(i, 861 + i); s.P[i].Alternate = true; });
        SetLocal(sim2.F[0].planet);
        sim2.Run(5401);
        var m2 = sim2.M(1);
        Check(m2.Mode == FactoryMode.Frozen && m2.Core.LowFlowFreeze && m2.Core.Den == 5400 && m2.Core.NumCount[0] == -(2 * 1800 + 4 * 1800 + 2 * 1800),
            $"low-flow rule: windows disagree but every item is below 30000/min -> frozen after K windows on their average ({m2.Core.LastUnstable})");
        var o3 = O(); o3.LowFlowPerMin = 5000;
        FreezeManager.Configure(FreezeMode.Auto, "", o3);
        var sim3 = World(2, (i, s) => { s.F[i] = MakeFactory(i, 871 + i); s.P[i].Alternate = true; });
        SetLocal(sim3.F[0].planet);
        sim3.Run(9001);
        Check(sim3.M(1).Mode == FactoryMode.Measuring, $"an item above LowFlowPerMin (A ~10800/min > 5000) keeps it measuring ({sim3.M(1).Core.LastUnstable})");
    }

    // 1.3.2: a factory frozen on grown windows re-measures with that window length after MaxTicks (quick refreeze armed);
    // each confirming quick refreeze after MaxTicks doubles the next interval up to MaxTicksBackoff
    static void GrownWindowQuickAndBackoff()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(8000); o.GrowAfter = 2; o.MaxWindowMult = 4; o.MaxTicksBackoff = 4;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 881 + i); s.P[i].Alternate = true; });
        SetLocal(sim.F[0].planet);
        sim.Run(7201 + 3 * 3600 + 1);
        var m = sim.M(1);
        Check(m.Mode == FactoryMode.Frozen && m.WindowMult == 2 && m.Core.Window == 3600 && m.MaxTicksMult == 1,
            $"frozen on 3600-tick windows (x{m.WindowMult}), next re-measure x{m.MaxTicksMult}");
        long due = m.ModeSince + m.MaxTicksDeadline(8000);
        while (sim.T <= due) sim.Tick();
        bool armed = m.Mode == FactoryMode.Measuring && m.WindowMult == 2 && m.Core.Window == 3600 && m.Core.QuickRef != null;
        Check(armed, $"MaxTicks wake: re-measures with the 3600-tick window it was frozen on, quick refreeze armed (x{m.WindowMult}, window {m.Core?.Window}, armed {m.Core?.QuickRef != null})");
        sim.Run(3601);
        Check(m.Mode == FactoryMode.Frozen && m.QuickFreezes == 1 && m.MaxTicksMult == 2 && m.Core.Den == 3 * 3600,
            $"one agreeing 3600-tick window: quick refreeze ({m.QuickFreezes}), next re-measure x{m.MaxTicksMult}");
        long since = m.ModeSince;
        while (sim.T <= since + m.MaxTicksDeadline(8000) + 10) sim.Tick();
        bool stillFrozen = m.Mode == FactoryMode.Frozen && m.ModeSince == since;
        while (sim.T <= since + m.MaxTicksDeadline(16000)) sim.Tick();
        Check(stillFrozen && m.Mode == FactoryMode.Measuring && m.Wakes[(int)WakeReason.MaxTicks] == 2,
            $"x2: no re-measure at 1 x MaxTicks ({stillFrozen}), re-measure at 2 x MaxTicks (MaxTicks wakes {m.Wakes[(int)WakeReason.MaxTicks]})");
        sim.Run(3601);
        Check(m.MaxTicksMult == 4 && m.QuickFreezes == 2, $"second confirming re-measure: x{m.MaxTicksMult} (MaxTicksBackoff 4 caps it), quick {m.QuickFreezes}");
        // any other wake that needs a full measurement goes back to x1
        SetLocal(sim.F[1].planet); sim.Run(1); SetLocal(sim.F[0].planet);
        sim.Run(7201 + 3 * 3600 + 1);
        Check(m.Mode == FactoryMode.Frozen && m.MaxTicksMult == 1, $"after a full measurement (local planet visit) back to x{m.MaxTicksMult}");
        // backoff off (1): every MaxTicks
        var o2 = O(8000); o2.GrowAfter = 2; o2.MaxWindowMult = 4;
        FreezeManager.Configure(FreezeMode.Auto, "", o2);
        var sim2 = World(2, (i, s) => { s.F[i] = MakeFactory(i, 891 + i); s.P[i].Alternate = true; });
        SetLocal(sim2.F[0].planet);
        sim2.Run(7201 + 3 * 3600 + 1);
        var m2 = sim2.M(1);
        bool f2 = m2.Mode == FactoryMode.Frozen;
        long due2 = m2.ModeSince + m2.MaxTicksDeadline(8000);
        while (sim2.T <= due2) sim2.Tick();
        sim2.Run(3601);
        Check(f2 && m2.Mode == FactoryMode.Frozen && m2.QuickFreezes == 1 && m2.MaxTicksMult == 1, $"MaxTicksBackoff 1 (library default): stays x{m2.MaxTicksMult} (frozen before {f2}, now {m2.Mode}, quick {m2.QuickFreezes})");
    }

    // 1.3.2: noisy rule: windows that never agree within RelTol, at the longest window, within NoisyRelTol, steady
    static void NoisyRule()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FactoryManager Run(double noisy, int maxMult, int seed)
        {
            var o = O(400000); o.AbsTol = 0; o.RelTol = 0.0001; o.NoisyRelTol = noisy; o.MaxWindowMult = maxMult; o.GrowAfter = 1000;
            FreezeManager.Configure(FreezeMode.Auto, "", o);
            var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, seed + i); s.P[i].Noise = true; });
            SetLocal(sim.F[0].planet);
            sim.Run(5 * 1800 + 1);
            return sim.M(1);
        }
        var off = Run(0, 1, 901);
        Check(off.Mode == FactoryMode.Measuring, $"NoisyRelTol 0: noisy windows keep it measuring ({off.Core.LastUnstable})");
        var on = Run(0.05, 1, 911);
        Check(on.Mode == FactoryMode.Frozen && on.Core.NoisyFreeze && on.NoisyFreezes == 1 && on.Core.Den == 3 * 1800,
            $"NoisyRelTol 0.05 at the longest window: frozen on the average of 3 windows ({on.Core.LastUnstable})");
        var shortW = Run(0.05, 2, 921);
        Check(shortW.Mode == FactoryMode.Measuring && !shortW.Core.NoisyFreeze, "not at the longest window yet (MaxWindowMult 2, no growth): still measuring");
        var tight = Run(0.000001, 1, 931);
        Check(tight.Mode == FactoryMode.Measuring, "NoisyRelTol below RelTol: rule off");
    }

    // 1.3.3: FreezeExcludePlanets by id and by the name the game shows; taking a planet off the list lets it freeze again
    static void ExcludeList()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(3, (i, s) => s.F[i] = MakeFactory(i, 941 + i));
        sim.F[2].planet.overrideName = "毕宿六 - 5号星";
        SetLocal(sim.F[0].planet);
        FreezeManager.SetExclude("942，  毕宿六-5号星 ");
        sim.Run(5401);
        Check(sim.M(1).Mode == FactoryMode.Normal && sim.M(1).NotCandidateReason == "in FreezeExcludePlanets" && sim.M(2).Mode == FactoryMode.Normal,
            $"excluded by id (942) and by shown name with other spacing / full-width comma: both Normal ({sim.M(1).Mode} / {sim.M(2).Mode})");
        FreezeManager.SetExclude("");
        sim.Run(5401);
        bool frozen = sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Frozen;
        FreezeManager.SetExclude("943");
        sim.Run(2);
        Check(frozen && sim.M(2).Mode == FactoryMode.Normal && sim.M(2).Wakes[(int)WakeReason.Config] == 1 && sim.M(1).Mode == FactoryMode.Frozen,
            $"off the list: both freeze ({frozen}); put back on: the frozen one wakes at once ({sim.M(2).Mode}, Config wakes {sim.M(2).Wakes[(int)WakeReason.Config]})");
        FreezeManager.SetExclude("");
    }

    // 1.3.3: an input starved while measured (lumpy deliveries: Mid class, no Low-class regime) that fills up once frozen wakes
    static void RecoverWake(FreezeModel model)
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FactoryManager Run(bool on, int seed, out Sim sim)
        {
            var o = O(400000); o.Model = model; o.CatchUp = false; o.RegimeTicks = 600; o.RecoverWake = on;
            FreezeManager.Configure(FreezeMode.Auto, "", o);
            sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, seed + i); s.P[i].DeliverAEvery = 900; s.P[i].DeliverAAmount = 1800; });
            St(sim.F[1]).storage[0].count = 0;
            SetLocal(sim.F[0].planet);
            sim.Run(5401);
            for (int k = 0; k < 6 && sim.M(1).Mode != FactoryMode.Frozen; k++) sim.Run(1800);   // the first window is a start-up transient
            return sim.M(1);
        }
        var m = Run(true, 951, out var s1);
        bool frozen = m.Mode == FactoryMode.Frozen;
        int s0 = 0;
        string info = frozen ? $"class {m.Core.Class[s0]}, empty share {m.Core.Sigma[s0]:0.00}, avg {m.Core.LevelAvg[s0]:0}, rate {m.Core.EffNum[s0] * 1.0 / m.Core.Den:0.00}/tick" : m.Core?.LastUnstable;
        Check(frozen && m.Core.Class[s0] == SlotClass.Mid, $"{model}: starved input frozen as a Mid slot ({info})");
        s1.P[1].DeliverAEvery = 20; s1.P[1].DeliverAAmount = 500;   // supply recovered: 25 a tick
        long t0 = s1.T;
        while (s1.T < t0 + 4000 && m.Mode == FactoryMode.Frozen) s1.Tick();
        var last = m.LastWakes.Count > 0 ? m.LastWakes[m.LastWakes.Count - 1].ToString() : "";
        Check(m.Mode == FactoryMode.Measuring && m.Wakes[(int)WakeReason.Regime] == 1 && last.Contains("supply recovered"),
            $"{model}: supply recovered -> Regime wake after {s1.T - t0} ticks ({last})");
        var off = Run(false, 961, out var s2);
        s2.P[1].DeliverAEvery = 20; s2.P[1].DeliverAAmount = 500;
        s2.Run(4000);
        Check(off.Mode == FactoryMode.Frozen, $"{model}: RecoverWake off (library default): stays frozen at the starved rate ({off.Mode})");
    }

    static void Throttle()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(100000); o.RegimeTicks = 1800; o.ThrottleAvgWake = 2; o.ThrottleWake = 0.95;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        // factory 1 makes 4/3 matrices a tick, ships take 500 every 395 ticks (about 95 %): the output slot fills and pins
        // factory 2: its input B stops arriving after the freeze
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 901 + i, maxM: i == 1 ? 1500 : 10000); if (i == 1) s.P[i].TakeEvery = 395; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m1 = sim.M(1); var m2 = sim.M(2);
        Check(m1.Mode == FactoryMode.Frozen && m2.Mode == FactoryMode.Frozen, "overproducing factory and the one to be starved frozen");
        sim.P[2].DeliverB = false;
        long maxM = 0, minB = long.MaxValue, pinnedTicks = 0, aStart = 0, prodStart = 0, aAppliedPinned = 0;
        double sumB = 0, sumF = 0;
        long starvedTick = -1, aDuringStarve = -1, prodDuringStarve = -1;
        bool reachedMax = false;
        double sDuring = 0; long aTakenDuringStarve = -1;
        sim.EveryTick = s =>
        {
            var c1 = m1.Core;
            maxM = Math.Max(maxM, St(s.F[1]).storage[1].count);
            minB = Math.Min(minB, St(s.F[2]).storage[2].count);
            if (St(s.F[1]).storage[1].count >= 1500) reachedMax = true;
            if (m1.Mode == FactoryMode.Frozen && reachedMax) { pinnedTicks++; sumB += c1.CurB; sumF += c1.SlotFactor[0] / (double)FreezeCore.Q; }
            if (m2.Mode == FactoryMode.Frozen && starvedTick < 0 && m2.Core.CurS > 0.2) { starvedTick = s.T; aDuringStarve = s.Applied[2][0]; sDuring = m2.Core.CurS; }
            if (starvedTick > 0 && s.T == starvedTick + 3000) { prodStart = Sim.Total(s.Pool[2], Mx, 6); aDuringStarve = s.Applied[2][0]; }
            if (starvedTick > 0 && s.T == starvedTick + 3100 && m2.Mode == FactoryMode.Frozen)
            {
                prodDuringStarve = Sim.Total(s.Pool[2], Mx, 6) - prodStart;
                aTakenDuringStarve = aDuringStarve - s.Applied[2][0];
            }

        };
        sim.Run(40000);
        double meanB = pinnedTicks > 0 ? sumB / pinnedTicks : -1, meanF = pinnedTicks > 0 ? sumF / pinnedTicks : -1;
        Check(maxM <= 1500 && pinnedTicks > 5000 && m1.Mode == FactoryMode.Frozen && m1.Wakes.Sum() == 0,
            $"pinned output: never above max (highest {maxM}/1500), {pinnedTicks} ticks near max, no wake at all (wakes {W(m1)})");
        Check(meanB > 0.005 && meanB < 0.1 && Math.Abs(meanF - (1 - meanB)) < 1e-3 && m1.Core.AverageLoss < 0.2,
            $"blocked share while pinned {meanB:0.###} (blocked about 5 % of the time x the matrix share of P + R); input A taken at 1 - b ({meanF:0.###}); average loss since freeze {m1.Core.AverageLoss:0.###}");
        Check(minB >= 0 && starvedTick > 0 && aTakenDuringStarve >= 0 && aTakenDuringStarve <= 15 && prodDuringStarve >= 0 && prodDuringStarve <= 8
              && m2.Wakes[(int)WakeReason.Throttle] == 1 && m2.LastWakes.Last().ItemId == B,
            $"critical input B cut off (only 1 of 3.6 input a tick): 3000 ticks later A is taken {aTakenDuringStarve} and matrices registered {prodDuringStarve} in 100 ticks (was 260 / 133); B never below 0; sustained throttle wake ({m2.LastWakes.Last()})");
    }

    // one station, the given slots with a per-minute rate (W = 3600, so a window sum = the rate a minute)
    static FreezeCore Rated(int[] items, long[] perMin, int[] max, long hashPerTick)
    {
        var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { items }, new List<int[]> { max });
        var o = O(); o.WindowTicks = 3600;
        var core = new FreezeCore(l, o);
        for (int k = 0; k < 3; k++)
        {
            var w = new WindowRecord(l);
            for (int s = 0; s < items.Length; s++) { w.Count[s] = perMin[s]; w.Sample(s, max[s] / 2); }
            w.Power[4] = hashPerTick * 3600;
            w.Close(l);
            core.Recent.Add(w);
        }
        core.Freeze(new int[1]);
        return core;
    }

    static double F(FreezeCore c, int s) => c.SlotFactor[s] / (double)FreezeCore.Q;

    static void WeightedShares()
    {
        // 1. a negligible pinned output (2 a minute) next to a 65 000-a-minute product
        var c1 = Rated(new[] { Mx, 1206, A }, new long[] { 65000, 2, -65000 }, new[] { 10000, 5000, 10000 }, 0);
        c1.Bank[1] = c1.Cap[1]; c1.ComputeThrottle(new long[] { 100, 5002, 5000 });
        Check(c1.CurB < 1e-4 && F(c1, 0) == 1 && F(c1, 1) == 0 && F(c1, 2) > 0.99 && c1.StatFactor / (double)FreezeCore.Q > 0.99 && c1.FlowText().Contains("P_b 2"),
            $"negligible pinned output: b {c1.CurB:0.######}, the product and the input keep > 99 % ({F(c1, 0):0.####}, {F(c1, 2):0.####}); {c1.FlowText()}");
        // 1b. research planet: no station output but the tiny by-product; research (hash) counts as an output that never blocks
        var c1r = Rated(new[] { 1206, 6006 }, new long[] { 2, -65000 }, new[] { 5000, 10000 }, 100000);
        c1r.Bank[0] = c1r.Cap[0]; c1r.ComputeThrottle(new long[] { 5002, 5000 });
        var c1n = Rated(new[] { 1206, 6006 }, new long[] { 2, -65000 }, new[] { 5000, 10000 }, 0);
        c1n.Bank[0] = c1n.Cap[0]; c1n.ComputeThrottle(new long[] { 5002, 5000 });
        Check(c1r.CurB < 1e-4 && F(c1r, 1) > 0.99 && c1n.CurB == 1 && F(c1n, 1) == 0,
            $"research planet with one tiny full by-product keeps > 99 % (b {c1r.CurB:0.######}); without research that by-product is its only output and stops it (b {c1n.CurB})");
        // 2. a negligible starved input next to the main input
        var c2 = Rated(new[] { Mx, A, 1102 }, new long[] { 65000, -65000, -2 }, new[] { 10000, 10000, 5000 }, 0);
        c2.Bank[2] = -c2.Cap[2]; int ib = c2.ItemIndexOf[1102]; c2.TakenE[ib] = 0; c2.WantE[ib] = 1;   // B has delivered nothing for a while
        c2.ComputeThrottle(new long[] { 100, 5000, 0 });
        bool critical = c2.CurS == 1 && F(c2, 0) == 0 && F(c2, 1) == 0 && F(c2, 2) == 0 && c2.StatFactor == 0;
        c2.Opt.CriticalMinShare = 0.001; c2.ComputeThrottle(new long[] { 100, 5000, 0 });
        Check(critical && c2.CurS == 0 && F(c2, 0) == 1 && F(c2, 1) == 1 && F(c2, 2) == 0,
            "a starved input stops the planet however small its share (critical by default); with FreezeCriticalMinShare 0.001 a 0.003 % input is ignored");
        // 3. eight equal input towers of the main item, one starved; a second input item; one product
        var items = new List<int>(); var rates = new List<long>(); var maxs = new List<int>();
        for (int k = 0; k < 8; k++) { items.Add(A); rates.Add(-8125); maxs.Add(10000); }
        items.Add(B); rates.Add(-10000); maxs.Add(10000);
        items.Add(Mx); rates.Add(65000); maxs.Add(10000);
        var c3 = Rated(items.ToArray(), rates.ToArray(), maxs.ToArray(), 0);
        var counts = new long[10]; for (int k = 0; k < 10; k++) counts[k] = 5000; counts[0] = 0; counts[9] = 100;
        c3.Bank[0] = -c3.Cap[0]; int ia3 = c3.ItemIndexOf[A]; c3.TakenE[ia3] = 7; c3.WantE[ia3] = 8;   // 7 of 8 towers deliver
        c3.ComputeThrottle(counts);
        double s = 1.0 / 8;
        Check(Math.Abs(c3.CurS - s) < 1e-9 && F(c3, 0) == 0 && Math.Abs(F(c3, 1) - 1) < 1e-3 && Math.Abs(F(c3, 8) - (1 - s)) < 1e-3 && Math.Abs(F(c3, 9) - (1 - s)) < 1e-3
              && Math.Abs(c3.StatFactor / (double)FreezeCore.Q - (1 - s)) < 1e-3,
            $"one of eight main-item towers starved: the item delivers 7/8 of what is wanted, s = {c3.CurS:0.####}; the other main towers keep 1, the other input and the product run at {1 - s:0.####}");
    }

    static void BankedOutput()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.RegimeTicks = 400000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        // output slot max 600, the factory could make 4/3 a tick, ships take 360 every 300 ticks (1.2): pinned most of the time,
        // so the measured rate is what the ships took (1.2)
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 1601 + i, maxM: 600); s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 360; });
        SetLocal(sim.F[0].planet);
        sim.Run(14000);
        var m1 = sim.M(1); var m2 = sim.M(2);
        Check(m1.Mode == FactoryMode.Frozen && Math.Abs((double)m1.Core.EffNum[1] / m1.Core.Den - 1.2) < 0.01, $"pinned output measured at the ships' rate ({(double)m1.Core.EffNum[1] / m1.Core.Den:0.###} a tick)");
        sim.P[2].TakeAmount = 324;   // factory 2: ships now take 10 % less than measured
        long a0 = sim.Applied[1][1], f0 = sim.FrozenTicks[1];
        double maxB1 = 0, sumB2 = 0; long n2 = 0; long aA2start = 0, aM2start = 0, t2 = 0;
        sim.EveryTick = s =>
        {
            maxB1 = Math.Max(maxB1, m1.Core.CurB);
            if (s.T - (T0 + 14000) == 30000) { aA2start = s.Applied[2][0]; aM2start = s.Applied[2][1]; t2 = s.FrozenTicks[2]; }
            if (s.T - (T0 + 14000) > 30000) { sumB2 += m2.Core.CurB; n2++; }
        };
        sim.Run(60000);
        long applied = sim.Applied[1][1] - a0, ticks = sim.FrozenTicks[1] - f0;
        Check(m1.Mode == FactoryMode.Frozen && Math.Abs(applied - 1.2 * ticks) <= 400 && maxB1 == 0 && St(sim.F[1]).storage[1].count <= 600,
            $"ships take exactly the measured rate in bursts: applied {applied} in {ticks} ticks (1.2 x = {1.2 * ticks:0}), within one ship load; b stays 0 (the bank absorbs the full moments)");
        long dM = sim.Applied[2][1] - aM2start, dA = sim.Applied[2][0] - aA2start, dt = sim.FrozenTicks[2] - t2;
        double meanB = n2 > 0 ? sumB2 / n2 : 0;
        double expectA = -2.6 * dt * (1 - meanB);
        Check(m2.Mode == FactoryMode.Frozen && Math.Abs(dM - 1.08 * dt) <= 400 && meanB > 0 && Math.Abs(dA - expectA) <= 0.01 * Math.Abs(expectA) + 10,
            $"ships take 10 % less: once the bank is at its cap the applied flow follows the ships ({dM} in {dt} ticks, 1.08 x = {1.08 * dt:0}); b {meanB:0.###} on average, input A taken x (1 - b) ({dA} vs {expectA:0})");
    }

    // 0.8.0, model E: an output that cannot be delivered any more (5403: only the output pinned after measuring) wakes the
    // factory (Bank) after RegimeTicks at its bank cap; until then the statistics register only what really moved
    static void BankWake()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.Model = FreezeModel.E; o.CatchUp = false; o.RegimeTicks = 1800;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(4, (i, s) => { s.F[i] = MakeFactory(i, 2301 + i, maxM: 600); s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 360; });
        SetLocal(sim.F[0].planet);
        sim.Run(14000);
        var m1 = sim.M(1); var m2 = sim.M(2); var m3 = sim.M(3);
        Check(m1.Mode == FactoryMode.Frozen && m2.Mode == FactoryMode.Frozen && m3.Mode == FactoryMode.Frozen && m1.Core.Opt.Model == FreezeModel.E, "three pinned-output factories frozen with model E");
        sim.P[2].TakeM = false;       // factory 2: nobody takes the output any more
        sim.P[3].DeliverB = false;    // factory 3: input B stops arriving
        long stop = sim.T, capTick = -1, prodAtCap = 0, prodAfter = -1, appliedAtCap = 0, appliedAfter = -1, woke2 = -1, woke3 = -1;
        sim.EveryTick = s =>
        {
            var c2 = m2.Core;
            if (m2.Mode == FactoryMode.Frozen && capTick < 0 && c2.Bank[1] >= c2.Cap[1]) { capTick = s.T; prodAtCap = Sim.Total(s.Pool[2], Mx, 6); appliedAtCap = s.Applied[2][1]; }
            if (capTick > 0 && s.T == capTick + 1000 && m2.Mode == FactoryMode.Frozen) { prodAfter = Sim.Total(s.Pool[2], Mx, 6) - prodAtCap; appliedAfter = s.Applied[2][1] - appliedAtCap; }
            if (woke2 < 0 && m2.Mode != FactoryMode.Frozen) woke2 = s.T;
            if (woke3 < 0 && m3.Mode != FactoryMode.Frozen) woke3 = s.T;
        };
        sim.Run(8000);
        var w2 = m2.LastWakes.LastOrDefault(); var w3 = m3.LastWakes.LastOrDefault();
        Check(m1.Wakes.Sum() == 0 && m1.Mode == FactoryMode.Frozen, $"ships still take the measured rate: no wake (bursts stay inside the bank) ({W(m1)})");
        Check(w2 != null && w2.Reason == WakeReason.Bank && w2.ItemId == Mx && w2.StationId == 1 && w2.Slot == 1 && w2.Note.Contains("undeliverable") && capTick > 0 && woke2 - capTick >= 1799 && woke2 - capTick <= 1802,
            $"output undeliverable: bank at its cap after {capTick - stop} ticks, Bank wake {woke2 - capTick} ticks later ({w2})");
        Check(prodAfter >= 0 && prodAfter <= 1 && appliedAfter == 0,
            $"while the output bank is at its cap the matrix statistics register what moved: {prodAfter} in 1000 ticks (applied {appliedAfter}, at most the carried fraction; measured rate would give 1333)");
        Check(w3 != null && w3.Reason == WakeReason.Bank && w3.ItemId == B && w3.Note.Contains("input missing"),
            $"input missing: Bank wake with item / station / slot ({w3})");
    }

    // 0.8.0: PlanetMiner's own registrations (TakeMined) are left out of the measured average; frozen, the miner registers
    // live (StatDivisor 1), so mined ore counts once and stops counting when mining stops (ore planets showed 2x in shadow)
    static void MinedOre()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.Model = FreezeModel.E; o.CatchUp = false; o.RegimeTicks = 400000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        Proc.MinedLog.Clear();
        FreezeManager.minerResolved = true;
        FreezeManager.minerTake = (idx, into) =>
        {
            if (!Proc.MinedLog.TryGetValue(idx, out var lg) || lg.Count == 0) return false;
            if (into != null) foreach (var kv in lg) { into.TryGetValue(kv.Key, out long v); into[kv.Key] = v + kv.Value; }
            lg.Clear(); return true;
        };
        try
        {
            var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 2501 + i); s.P[i].DeliverA = false; s.P[i].MineA = true; s.P[i].PatA = new[] { 2, 3, 3, 2, 3 }; });
            SetLocal(sim.F[0].planet);
            sim.Run(5401);
            var m = sim.M(1);
            int si = Array.IndexOf(m.Core.StatItems, A);
            Check(m.Mode == FactoryMode.Frozen && si > 0 && m.Core.NumProd[si] == 0 && FreezeManager.StatDivisor(1) == 1,
                $"measured average leaves the miner's registrations out (A produced {(si > 0 ? m.Core.NumProd[si] : -1)} in {m.Core.Den} ticks, mined {2.6 * m.Core.Den:0}); StatDivisor of a frozen factory 1");
            long p0 = Sim.Total(sim.Pool[1], A, 6);
            sim.Run(2000);
            long p1 = Sim.Total(sim.Pool[1], A, 6);
            sim.P[1].MineA = false;   // mining stops (slots full / veins gone): the frozen statistics must stop with it
            sim.Run(1000);
            long p2 = Sim.Total(sim.Pool[1], A, 6);
            Check(m.Mode == FactoryMode.Frozen && p1 - p0 == 2000 * 52 / 20 && p2 - p1 == 0,
                $"frozen: A registered as mined, live: {p1 - p0} in 2000 ticks (mined {2000 * 52 / 20}); after mining stops {p2 - p1} in 1000 ticks (the measured average would have kept 2600)");
        }
        finally { FreezeManager.ResetMinerLookup(); Proc.MinedLog.Clear(); }
    }

    // 1.1.0: frozen factories call PlanetMiner once every FreezeMineEveryTicks ticks (rounded down to a multiple of its pass
    // interval), staggered by factory index; the first call after a freeze is made at once; FreezeSlowPath calls every tick
    static void MineSchedule()
    {
        Check(FreezeManager.MineEveryTicks == 10 && FreezeManager.DefaultMineEveryTicks == 10, $"FreezeMineEveryTicks default 10 ({FreezeManager.MineEveryTicks})");
        Check(FreezeManager.MinePeriod(1, 10) == 10 && FreezeManager.MinePeriod(2, 10) == 10 && FreezeManager.MinePeriod(3, 10) == 9 && FreezeManager.MinePeriod(16, 10) == 16
              && FreezeManager.MinePeriod(120, 10) == 120 && FreezeManager.MinePeriod(1, 1) == 1 && FreezeManager.MinePeriod(4, 1) == 4 && FreezeManager.MinePeriod(0, 10) == 10,
            "MinePeriod: FreezeMineEveryTicks rounded down to a multiple of the pass interval, at least one interval");
        FreezeManager.MineEveryTicks = 0; bool lo = FreezeManager.MineEveryTicks == 1;
        FreezeManager.MineEveryTicks = 1000; bool hi = FreezeManager.MineEveryTicks == FreezeManager.MaxMineEveryTicks;
        FreezeManager.MineEveryTicks = FreezeManager.DefaultMineEveryTicks;
        Check(lo && hi, "FreezeMineEveryTicks clamped to 1 .. 60");

        const int n = 40;
        var entry = typeof(FreezeManager).GetField("minerEntry", All);
        var calls = new Dictionary<int, List<long>>();
        var perTick = new Dictionary<long, int>();
        try
        {
            foreach (var (scale, every, slow) in new[] { (104.6f, 10, false), (30f, 10, false), (7.5f, 10, false), (104.6f, 1, false), (104.6f, 10, true) })
            {
                SetupGame(n);
                MainManager.Factories.Clear();
                for (int i = 0; i < n; i++)
                {
                    var f = MakeFactory(i, 3001 + i);
                    var m = new FactoryManager(i, f) { Mode = i == 7 ? FactoryMode.Measuring : FactoryMode.Frozen };
                    m.MinerCatchUp = i == 5;   // just frozen: called at once
                    MainManager.Factories.Add(m);
                }
                calls.Clear(); perTick.Clear();
                FreezeManager.minerResolved = true;
                entry.SetValue(null, (Action<FactorySystem>)(fs =>
                {
                    int idx = fs.factory.index;
                    if (!calls.TryGetValue(idx, out var l)) calls[idx] = l = new List<long>();
                    l.Add(GameMain.gameTick);
                    perTick.TryGetValue(GameMain.gameTick, out int c); perTick[GameMain.gameTick] = c + 1;
                }));
                GameMain.data.history.miningSpeedScale = scale;
                FreezeManager.MineEveryTicks = every;
                FreezeManager.SlowPath = slow;
                const int ticks = 3600;
                for (long t = T0; t < T0 + ticks; t++) { GameMain.gameTick = t; FreezeManager.MineFrozenFactories(); }
                int interval = Math.Max(1, (int)(120f / scale));
                int period = slow ? 1 : FreezeManager.MinePeriod(interval, every);
                bool onSchedule = true, measuringSkipped = !calls.ContainsKey(7), catchUp = calls.TryGetValue(5, out var c5) && c5[0] == T0;
                for (int i = 0; i < n; i++)
                {
                    if (i == 7) continue;
                    if (!calls.TryGetValue(i, out var l)) { onSchedule = false; continue; }
                    foreach (long t in l) if (!(i == 5 && t == T0) && (t + i) % period != 0) onSchedule = false;
                    int expected = ticks / period;
                    if (Math.Abs(l.Count - (i == 5 ? 1 : 0) - expected) > 1) onSchedule = false;
                    if (!slow && (period % interval != 0)) onSchedule = false;
                }
                int peak = perTick.Count == 0 ? 0 : perTick.Values.Max();
                int peakOk = (int)Math.Ceiling((n - 1) / (double)period) + 1;
                Check(onSchedule && measuringSkipped && catchUp && peak <= peakOk,
                    $"mining speed {scale} (interval {interval}), FreezeMineEveryTicks {every}{(slow ? ", FreezeSlowPath" : "")}: each frozen factory called every {period} ticks on (tick + index) % {period} == 0 (= pass ticks), a just frozen one at once, measuring ones never; at most {peak} calls in one tick ({n - 1} frozen)");
            }
        }
        finally
        {
            FreezeManager.SlowPath = false;
            FreezeManager.MineEveryTicks = FreezeManager.DefaultMineEveryTicks;
            FreezeManager.ResetMinerLookup();
            MainManager.Factories.Clear();
        }
    }

    // 0.8.1, model F: E plus a slow activity factor a driven by persistent bank overflow; Bank wake only when a < 0.5
    static void AdaptModel()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.Model = FreezeModel.F; o.CatchUp = false; o.RegimeTicks = 1800;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(4, (i, s) => { s.F[i] = MakeFactory(i, 2601 + i, maxM: i == 3 ? 100000 : 600); s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 360; });
        SetLocal(sim.F[0].planet);
        sim.Run(14000);
        var m1 = sim.M(1); var m2 = sim.M(2); var m3 = sim.M(3);
        Check(m1.Mode == FactoryMode.Frozen && m2.Mode == FactoryMode.Frozen && m3.Mode == FactoryMode.Frozen && m1.Core.Opt.Model == FreezeModel.F,
            "model F: three factories frozen");
        double ceil1 = m1.Core.AdaptCeil, beta1 = m1.Core.Beta[1];
        sim.P[2].TakeM = false;   // factory 2: the output cannot be delivered any more
        long stop = sim.T, woke2 = -1; double minA1 = 9, maxA1 = 0, a2At8000 = -1, sf2 = -1;
        sim.EveryTick = s =>
        {
            if (m1.Mode == FactoryMode.Frozen) { minA1 = Math.Min(minA1, m1.Core.Adapt); maxA1 = Math.Max(maxA1, m1.Core.Adapt); }
            if (s.T == stop + 8000 && m2.Mode == FactoryMode.Frozen) { a2At8000 = m2.Core.Adapt; sf2 = (double)m2.Core.StatFactor / FreezeCore.Q; }
            if (woke2 < 0 && m2.Mode != FactoryMode.Frozen) woke2 = s.T;
        };
        sim.Run(26000);
        var w2 = m2.LastWakes.LastOrDefault();
        Check(m3.Core != null && m3.Core.AdaptCeil == 1 && m3.Core.Adapt == 1 && m3.Wakes.Sum() == 0,
            $"never blocked while measured (output max 100000): ceiling 1, a stays 1 ({(m3.Core != null ? m3.Core.Adapt : -1)})");
        Check(m1.Wakes.Sum() == 0 && minA1 >= 0.999 && maxA1 <= 1.001 && ceil1 > 1 && ceil1 <= 1.5,
            $"ships take the measured rate in bursts: no wake, a stays 1 (ceiling {ceil1:0.###}: the room after each ship load is shorter than 600 ticks) (measured full share {beta1:0.###}; a seen {minA1:0.###}..{maxA1:0.###})");
        Check(a2At8000 > 0.7 && a2At8000 < 0.9 && Math.Abs(sf2 - a2At8000) < 1e-3,
            $"output undeliverable: a falls 0.02 every 600 ticks at the cap (a {a2At8000:0.###} after 8000 ticks), statistics and hash scale by a ({sf2:0.###})");
        Check(w2 != null && w2.Reason == WakeReason.Bank && w2.Note.Contains("activity a") && woke2 - stop > 14000 && woke2 - stop < 26000,
            $"Bank wake only once a stayed below 0.5 for 1800 ticks: {woke2 - stop} ticks after the stop ({w2})");
    }

    // shadow: variant F next to E on the 5403 case; big-planet would-be frozen share and absolute numbers in the report
    static void ShadowAdapt()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.RegimeTicks = 1800; o.CatchUp = false;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        FreezeManager.InitShadow(true, "E,F,G");
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 2701 + i, maxM: 600); s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 360; });
        SetLocal(sim.F[0].planet);
        sim.Run(14000);
        var m2 = sim.M(2);
        sim.P[2].TakeM = false;
        sim.Run(9000);
        var e = m2.ShadowAccs['E']; var f = m2.ShadowAccs['F'];
        FreezeManager.ReportBigSorters = 0; string rep = FreezeManager.ShadowReport(); FreezeManager.ReportBigSorters = FreezeManager.BigSorters;
        double fe = 1 - (double)e.DownTicks / e.Ticks, ff = 1 - (double)f.DownTicks / f.Ticks;
        Check(e.Wakes[(int)WakeReason.Bank] >= 2 && f.Wakes.Sum() == 0 && fe < ff && ff == 1 && f.AdaptSum / f.Ticks < 0.99,
            $"shadow: E would wake {e.Wakes[(int)WakeReason.Bank]} times (would-be frozen {fe:0.###}), F none (would-be frozen {ff:0.###}, mean a {f.AdaptSum / f.Ticks:0.###})");
        var g = m2.ShadowAccs['G'];
        Check(g.Wakes[(int)WakeReason.Bank] >= 1 && rep.Contains("== variant G") && rep.Contains("worst station flow") && rep.Contains("(split ") && rep.Contains("pool out a minute measured") && rep.Contains("zero-room") && rep.Contains("outside the 1700-1800 window 0/min"), "variant G in the shadow: the pinned-for-good output wakes it (Bank " + g.Wakes[(int)WakeReason.Bank] + "); big-planet lines name the worst station flows with split error: " + rep.Split('\n').FirstOrDefault(x => x.Contains("worst station flow"))?.Trim());
        Check(rep.Contains("would-be frozen share") && rep.Contains("a minute, real / model: hash") && rep.Contains("宇宙矩阵 6006 made"),
            "report: big-planet would-be frozen share and absolute numbers a minute: " + rep.Split('\n').FirstOrDefault(x => x.Contains("a minute"))?.Trim());
        FreezeManager.InitShadow(false, null);
    }

    // 1.0.1: items that leave a tower take THAT tower's points (as the game's split_inc), not the measured ratio. Seen in a
    // real game 2026-12-02: two fuel towers of one planet feeding the same stars, one at 0 points, its twin at 30–39 an item.
    static void TakePoints()
    {
        Check(FreezeCore.TakeInc(10, 4, 1) == 2 && FreezeCore.TakeInc(10, 4, 3) == 7 && FreezeCore.TakeInc(10, 4, 4) == 10 && FreezeCore.TakeInc(0, 4, 2) == 0 && FreezeCore.TakeInc(7, 0, 2) == 0,
            "TakeInc gives what the game's split_inc gives (10 points on 4 items: 1 -> 2, 3 -> 7, all -> 10)");
        foreach (var m in new[] { FreezeModel.H, FreezeModel.G, FreezeModel.E })
        {
            // input towers (belts take 0.5 a tick from each), measured at 4 points an item; stocks: one at 0 points, one at 8
            var c = TwoTowers(m, A, -1.0, max: 20000);
            long[] cnt = { 10000, 10000 }, inc = { 0, 80000 }, ap = new long[2], ai = new long[2];
            long minInc = 0;
            for (int t = 0; t < 36000; t++)
            {
                c.Step(cnt, inc, ap, ai, null, out int ws);
                for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; inc[s] += ai[s]; minInc = Math.Min(minInc, inc[s]); }
                if (t % 600 == 599) { cnt[0] += 300; cnt[1] += 300; inc[0] += 1200; inc[1] += 1200; }   // ships bring 4-point items
            }
            double r0 = (double)inc[0] / cnt[0], r1 = (double)inc[1] / cnt[1];
            Check(minInc >= 0 && r0 >= 0 && r0 <= 4.0001 && r1 <= 8.0001 && r1 >= 4,
                $"{m}: items leaving towers take each tower's own points: never below 0 (lowest {minInc}), the 0-point tower stays at or below 4 ({r0:0.00} an item), the 8-point one moves toward 4, never above 8 ({r1:0.00}); stocks {cnt[0]}/{cnt[1]}");
        }
        // output towers (belts bring 4-point items): points still arrive exactly in the measured ratio
        {
            var c = TwoTowers(FreezeModel.H, Mx, 1.0, max: 100000);
            long[] cnt = { 500, 500 }, inc = { 0, 0 }, ap = new long[2], ai = new long[2];
            long sum = 0, isum = 0;
            for (int t = 0; t < 36000; t++) { c.Step(cnt, inc, ap, ai, null, out int ws); for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; inc[s] += ai[s]; sum += ap[s]; isum += ai[s]; } }
            Check(sum > 0 && Math.Abs(isum - 4 * sum) <= 2, $"H output towers: arriving items bring 4 points each ({isum} for {sum})");
        }
        // slow output (under one item a tick): before the fix the points' own carry put every point that came due on an
        // item-less tick on the FIRST tower (seen: first 黄棒 supply tower at 6.6-7.8 points an item, the others 1.8-3.8)
        foreach (var m in new[] { FreezeModel.H, FreezeModel.G })
        {
            var c = TwoTowers(m, Mx, 0.94, max: 100000);
            long[] cnt = { 500, 500 }, inc = { 2000, 2000 }, ap = new long[2], ai = new long[2];
            for (int t = 0; t < 36000; t++) { c.Step(cnt, inc, ap, ai, null, out int ws); for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; inc[s] += ai[s]; } }
            bool ok = true; for (int s = 0; s < 2; s++) if (cnt[s] <= 500 || Math.Abs(inc[s] - 4 * cnt[s]) > 4) ok = false;
            Check(ok, $"{m} slow output pool: every tower's arriving items bring 4 points each (tower 0 {inc[0]} points / {cnt[0]} items, tower 1 {inc[1]} / {cnt[1]})");
        }
    }

    // 1.0.1: pooled moves are counted for the statistics in the POOL's direction. Two belt-fed output towers; only tower 0
    // was filled while measured (tower 1 joined by its port, own rate 0); tower 0 is full, so tower 1 gets everything.
    static void PoolStatsDirection()
    {
        var ids = new List<int> { 1, 2 }; var vein = new List<bool> { false, false };
        var l = SlotLayout.Build(ids, vein, new List<int[]> { new[] { Mx }, new[] { Mx } }, new List<int[]> { new[] { 1000 }, new[] { 100000 } });
        l.SetPorts(new List<bool> { true, true }, new List<bool[]> { new[] { false }, new[] { false } });
        var o = O(); o.WindowTicks = 3600; o.Model = FreezeModel.H; o.CatchUp = false; o.RegimeTicks = 1000000; o.SlackTicks = 600;
        var c = new FreezeCore(l, o);
        for (int w = 0; w < 3; w++) { var r = new WindowRecord(l); r.Count[0] = 1800; r.Inc[0] = 7200; r.Sample(0, 500); r.Sample(1, 500); r.Close(l); c.Recent.Add(r); }
        c.Freeze(new int[1]);
        long[] cnt = { 1000, 0 }, inc = { 4000, 0 }, ap = new long[2], ai = new long[2];
        double gain = 0; long moved = 0;
        for (int t = 0; t < 3600; t++)
        {
            c.Step(cnt, inc, ap, ai, null, out int ws);
            for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; inc[s] += ai[s]; moved += ap[s]; }
            gain += c.GainE[0];
        }
        Check(c.PoolSlots.Length == 1 && moved == 1800 && cnt[1] == 1800 && Math.Abs(gain - moved) < 1e-6,
            $"H: items a pool hands to a tower that joined by its port count as output ({gain:0} counted of {moved} moved, tower 1 holds {cnt[1]})");
    }

    // 1.0.1: a supply tower fed by a belt of 4-point items that ships of OTHER planets also emptied while it was measured
    // (their loading lands outside the planet's transport window). Net: +1800 items, +12600 points (7 an item); arriving
    // items must still get 4 each. Seen 2026-12-02: 奇异湮灭燃料棒 supply towers filled at 2.5 points an item while frozen.
    static void ArrivalPoints()
    {
        foreach (var m in new[] { FreezeModel.H, FreezeModel.G, FreezeModel.E })
        {
            var l = SlotLayout.Build(new List<int> { 1, 2 }, new List<bool> { false, false }, new List<int[]> { new[] { Mx }, new[] { Mx } }, new List<int[]> { new[] { 100000 }, new[] { 100000 } });
            var o = O(); o.WindowTicks = 3600; o.Model = m; o.CatchUp = false; o.RegimeTicks = 1000000; o.SlackTicks = 600;
            var c = new FreezeCore(l, o);
            for (int k = 0; k < 3; k++)
            {
                var w = new WindowRecord(l);
                for (int s = 0; s < 2; s++) { w.Count[s] = 900; w.Inc[s] = 6300; w.InCount[s] = 1800; w.InInc[s] = 7200; w.Sample(s, 50000); }
                w.Close(l); c.Recent.Add(w);
            }
            c.Freeze(new int[1]);
            long[] cnt = { 50000, 50000 }, inc = { 0, 0 }, ap = new long[2], ai = new long[2];
            long sum = 0, isum = 0;
            for (int t = 0; t < 36000; t++) { c.Step(cnt, inc, ap, ai, null, out int ws); for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; inc[s] += ai[s]; sum += ap[s]; isum += ai[s]; } }
            Check(sum > 0 && Math.Abs(isum - 4 * sum) <= 2, $"{m}: items arriving at a tower that ships also emptied while measured get the arrival ratio 4 ({isum} points for {sum}), not the net 7");
        }
    }

    // two stations with one slot of the same item each, measured at perTick / 2 each (inc 4 a item), frozen with model m
    static FreezeCore TwoTowers(FreezeModel m, int item, double perTick, int max = 1000, int regime = 1000000)
    {
        var l = SlotLayout.Build(new List<int> { 1, 2 }, new List<bool> { false, false }, new List<int[]> { new[] { item }, new[] { item } }, new List<int[]> { new[] { max }, new[] { max } });
        var o = O(); o.WindowTicks = 3600; o.Model = m; o.CatchUp = false; o.RegimeTicks = regime; o.SlackTicks = 600;
        var core = new FreezeCore(l, o);
        for (int k = 0; k < 3; k++)
        {
            var w = new WindowRecord(l);
            for (int s = 0; s < 2; s++) { w.Count[s] = (long)(perTick / 2 * 3600); w.Inc[s] = 4 * w.Count[s]; w.Sample(s, max / 2); }
            w.Close(l); core.Recent.Add(w);
        }
        core.Freeze(new int[1]);
        return core;
    }

    // 0.8.2, model G: per-item pooling
    static void Pooling()
    {
        // outputs: ships take only from tower 0 (600 every 600 ticks, the measured total of 1 a tick); tower 1 is never emptied
        long RunOut(FreezeModel m, out FreezeCore core, out long incSum, out long bankEnd)
        {
            var c = TwoTowers(m, Mx, 1.0);
            long[] cnt = { 500, 500 }, inc = { 2000, 2000 }, ap = new long[2], ai = new long[2];
            long sum = 0; incSum = 0;
            for (int t = 0; t < 36000; t++)
            {
                if (t % 600 == 599) cnt[0] = Math.Max(0, cnt[0] - 600);
                c.Step(cnt, inc, ap, ai, null, out int ws);
                for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; inc[s] += ai[s]; sum += ap[s]; incSum += ai[s]; }
            }
            core = c; bankEnd = m == FreezeModel.G ? c.PoolBank[0] : c.Bank[0] + c.Bank[1];
            return sum;
        }
        long gOut = RunOut(FreezeModel.G, out var g, out long gInc, out long gBank), eOut = RunOut(FreezeModel.E, out var e, out long eInc, out long eBank);
        Check(Math.Abs(gOut + gBank - 36000) <= 1 && gOut >= 36000 - 600 && eOut < 0.8 * 36000 && g.PoolSlots.Length == 1 && g.PoolSlots[0].Length == 2,
            $"two output towers, ships take only from tower 0: G applies the measured total ({gOut} of 36000, pool bank {gBank}; applied + bank exact), E loses flow at the full tower ({eOut}, banks {eBank})");
        Check(Math.Abs(gInc - 4 * gOut) <= 2, $"G: proliferator points go with the items in the measured ratio 4 ({gInc} for {gOut})");
        // inputs: drones empty tower 1 every tick; tower 0 is refilled
        long RunIn(FreezeModel m)
        {
            var c = TwoTowers(m, A, -1.0);
            long[] cnt = { 800, 800 }, inc = { 0, 0 }, ap = new long[2], ai = new long[2];
            long taken = 0;
            for (int t = 0; t < 36000; t++)
            {
                cnt[1] = 0; if (cnt[0] < 400) cnt[0] += 500;
                c.Step(cnt, inc, ap, ai, null, out int ws);
                for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; inc[s] += ai[s]; taken -= ap[s]; }
            }
            return taken;
        }
        long gIn = RunIn(FreezeModel.G), eIn = RunIn(FreezeModel.E);
        Check(gIn >= 36000 - 2 && eIn < 0.6 * 36000, $"input pool, tower 1 emptied by drones: G keeps consuming from tower 0 ({gIn} of 36000), E only half ({eIn})");
        // conservation, random ships / room over both towers: sum applied + pool bank = the pool's carried total, every tick
        {
            var c = TwoTowers(FreezeModel.G, Mx, 0.73);
            var rnd = new Random(3);
            long[] cnt = { 500, 500 }, inc = { 0, 0 }, ap = new long[2], ai = new long[2];
            long sum = 0, worst = 0;
            for (int t = 1; t <= 50000; t++)
            {
                if (rnd.NextDouble() < 0.01) cnt[rnd.Next(2)] = rnd.Next(0, 1000);
                c.Step(cnt, inc, ap, ai, null, out int ws);
                for (int s = 0; s < 2; s++) { cnt[s] += ap[s]; sum += ap[s]; if (cnt[s] > 1000 || cnt[s] < 0) worst = 99999; }
                long expect = (long)Math.Floor(t * (double)c.PoolNum[0] / c.Den);
                worst = Math.Max(worst, Math.Abs(sum + c.PoolBank[0] - expect));
            }
            Check(worst <= 1, $"G conservation: applied + pool bank = carried pool total every tick (worst {worst}), slots never outside [0, max]");
        }
        // pinned for good: both towers full, nobody takes -> pool bank at its cap -> Bank wake after RegimeTicks
        {
            var c = TwoTowers(FreezeModel.G, Mx, 1.0, regime: 1800);
            long[] cnt = { 1000, 1000 }, inc = { 0, 0 }, ap = new long[2], ai = new long[2];
            WakeReason? w = null; int at = -1, wsl = -1;
            for (int t = 0; t < 5000 && w == null; t++) { w = c.Step(cnt, inc, ap, ai, null, out wsl); at = t; }
            Check(w == WakeReason.Bank && at >= 2096 && at <= 2100 && c.PoolBank[0] == c.PoolCap[0] && c.PoolText(wsl, cnt).Contains("pool item 6001"),
                $"G: an output pinned for good ends in a Bank wake on the pool ({w} at tick {at}: {c.PoolText(wsl, cnt)})");
        }
    }

    // 0.8.3: pool membership by belt ports. 8 belt-fed output towers of a surplus producer: 6 pinned full all through
    // measuring (rate 0), ships visited 2 (0.5 a tick each); afterwards ships visit the 6 others. A 9th tower holds the item
    // without any belt port (an unconnected store) and must stay out.
    static void PoolPorts()
    {
        long Run(FreezeModel m, out FreezeCore core, out long store)
        {
            var ids = new List<int>(); var vein = new List<bool>(); var items = new List<int[]>(); var max = new List<int[]>();
            var inPort = new List<bool>(); var outAt = new List<bool[]>();
            for (int k = 0; k < 9; k++) { ids.Add(k + 1); vein.Add(false); items.Add(new[] { Mx }); max.Add(new[] { 1000 }); inPort.Add(k < 8); outAt.Add(new bool[1]); }
            var l = SlotLayout.Build(ids, vein, items, max);
            l.SetPorts(inPort, outAt);
            var o = O(); o.WindowTicks = 3600; o.Model = m; o.CatchUp = false; o.RegimeTicks = 1000000; o.SlackTicks = 600;
            var c = new FreezeCore(l, o);
            for (int w = 0; w < 3; w++)
            {
                var r = new WindowRecord(l);
                for (int s = 0; s < 9; s++)
                {
                    r.Count[s] = s < 2 ? 1800 : 0;
                    r.Sample(s, s < 2 ? 500 : s < 8 ? 1000 : 0);
                }
                r.Close(l); c.Recent.Add(r);
            }
            c.Freeze(new int[1]);
            var cnt = new long[9]; var inc = new long[9]; var ap = new long[9]; var ai = new long[9];
            for (int s = 0; s < 9; s++) cnt[s] = s < 2 ? 500 : s < 8 ? 1000 : 0;
            long sum = 0;
            for (int t = 0; t < 36000; t++)
            {
                if (t % 600 == 599) { int v = 2 + (t / 600) % 6; cnt[v] = Math.Max(0, cnt[v] - 600); }
                c.Step(cnt, inc, ap, ai, null, out int ws);
                for (int s = 0; s < 9; s++) { cnt[s] += ap[s]; sum += ap[s]; }
            }
            core = c; store = cnt[8];
            return sum;
        }
        long g = Run(FreezeModel.G, out var gc, out long gStore), e = Run(FreezeModel.E, out var ec, out long eStore);
        Check(gc.PoolSlots.Length == 1 && gc.PoolSlots[0].Length == 8 && !gc.IsPooled[8] && gStore == 0,
            $"G membership by belt ports: one output pool of the 8 belt-fed towers (6 of them rate 0 while measured); the store without a port stays out (stock {gStore})");
        Check(Math.Abs(g + gc.PoolBank[0] - 36000) <= 1 && g >= 36000 - 600 && e < 0.6 * 36000,
            $"surplus producer, ships move to the 6 towers that were full while measured: G applies the measured total ({g} of 36000, pool bank {gc.PoolBank[0]}), E loses it ({e})");
    }

    // 0.8.4 diagnosis: a surplus producer as the game runs it. Belts (task 1321, before transport) put up to 5 cargo of 4
    // into every tower whose count is below max (UpdateNeeds), so towers sit up to 19 over max; the factory makes more
    // than ships take (belt buffer backs up); ships (task 1751) take a vessel load from a random tower every 150 ticks.
    // Measured like the fork does (non-transport per slot), then the model runs on virtual stocks driven by the real
    // transport deltas, as in the shadow. Returns real belt input and model applied over the run.
    static void SurplusRun(FreezeModel m, int seed, out long real, out long model, out FreezeCore core, int towers = 16, int load = 3000, int every = 150, double make = 30)
    {
        var ids = new List<int>(); var vein = new List<bool>(); var items = new List<int[]>(); var max = new List<int[]>();
        var inPort = new List<bool>(); var outAt = new List<bool[]>();
        for (int k = 0; k < towers; k++) { ids.Add(k + 1); vein.Add(false); items.Add(new[] { Mx }); max.Add(new[] { 20000 }); inPort.Add(true); outAt.Add(new bool[1]); }
        var l = SlotLayout.Build(ids, vein, items, max); l.SetPorts(inPort, outAt);
        var rnd = new Random(seed);
        var cnt = new long[towers]; for (int k = 0; k < towers; k++) cnt[k] = 20015;
        double buffer = 0, made = 0;
        long[] beltIn = new long[towers];
        void RealBelts()
        {
            made += make; long avail = (long)made; made -= avail; buffer = Math.Min(5000, buffer + avail);
            Array.Clear(beltIn, 0, towers);
            int start = rnd.Next(towers);
            for (int j = 0; j < towers; j++)
            {
                int k = (start + j) % towers;
                if (cnt[k] >= 20000) continue;              // needs[] from UpdateNeeds: only while count < max
                for (int port = 0; port < 5 && buffer >= 4; port++) { cnt[k] += 4; beltIn[k] += 4; buffer -= 4; }
            }
        }
        long tick = 0;
        long[] Ships()
        {
            var tr = new long[towers];
            if (tick % every == 0) { int k = rnd.Next(towers); long take = Math.Min(load, Math.Max(0, cnt[k])); cnt[k] -= take; tr[k] -= take; }
            return tr;
        }
        for (int w = 0; w < 7200; w++, tick++) { RealBelts(); Ships(); }
        var o = O(); o.WindowTicks = 3600; o.Model = m; o.CatchUp = false; o.RegimeTicks = 1000000; o.SlackTicks = 3600;
        var c = new FreezeCore(l, o);
        for (int w = 0; w < 3; w++)
        {
            var r = new WindowRecord(l);
            for (int x = 0; x < 3600; x++, tick++)
            {
                RealBelts(); Ships();
                for (int k = 0; k < towers; k++) { r.Count[k] += beltIn[k]; r.Sample(k, cnt[k]); if (cnt[k] >= 20000) r.FullTicks[k]++; }
            }
            r.Close(l); c.Recent.Add(r);
        }
        c.Freeze(new int[1]);
        var v = (long[])cnt.Clone(); var inc = new long[towers]; var ap = new long[towers]; var ai = new long[towers];
        real = 0; model = 0;
        for (int x = 0; x < 36000; x++, tick++)
        {
            RealBelts(); var tr = Ships();
            for (int k = 0; k < towers; k++) { real += beltIn[k]; v[k] += tr[k]; }
            c.Step(v, inc, ap, ai, null, out int ws);
            for (int k = 0; k < towers; k++) { v[k] += ap[k]; model += ap[k]; }
        }
        core = c;
    }

    static void SurplusProducer()
    {
        SurplusRun(FreezeModel.G, 7, out long rg, out long mg, out var cg);
        SurplusRun(FreezeModel.E, 7, out long re, out long me, out var ce);
        long measured = (long)Math.Round(36000.0 * cg.PoolNum[0] / cg.Den);
        Console.WriteLine($"        surplus producer, 16 towers: measured {measured}, real {rg}, G applied {mg} (pool bank {cg.PoolBank[0]} cap {cg.PoolCap[0]}, zero-room ticks {cg.PoolZeroRoom[0]}, dropped {cg.PoolDropped[0]}); E applied {me}");
        Check(Math.Abs(mg - rg) <= 0.03 * rg, $"surplus producer (belts push up to 19 over max, ships take random towers): G applies the real flow ({mg} of {rg}, measured {measured})");
        // ships now take a third of the measured rate in small, frequent pickups: the bank reaches its cap but every pickup
        // pulls it just below for a tick. 0.8.3 never woke (cap for RegimeTicks in a row) and dropped two thirds silently.
        {
            var c = TwoTowers(FreezeModel.G, Mx, 1.0, max: 1000, regime: 1800);
            long[] cnt = { 1000, 1000 }, inc = { 0, 0 }, ap = new long[2], ai = new long[2];
            WakeReason? w = null; int at = -1, wsl = -1;
            for (int t = 0; t < 6000 && w == null; t++)
            {
                if (t % 3 == 0) cnt[0] -= 1;
                w = c.Step(cnt, inc, ap, ai, null, out wsl); at = t;
                for (int s = 0; s < 2; s++) cnt[s] += ap[s];
            }
            Check(w == WakeReason.Bank && at < 3000 && c.PoolDropped[0] > 0,
                $"G: a pool that keeps dropping flow at its cap wakes (Bank at tick {at}, dropped {c.PoolDropped[0]}; bank above half its cap for RegimeTicks)");
        }
    }

    // 0.8.5: storage changes between two ticks (task 701: a supplier's own vessel loaded at dispatch) are not belt flow:
    // the measuring windows leave them out; the shadow feeds them to the virtual slots (they are transport)
    static void Dispatch701()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.Model = FreezeModel.E; o.CatchUp = false; o.RegimeTicks = 400000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 2901 + i); });
        SetLocal(sim.F[0].planet);
        long taken = 0;
        sim.BeforeFrame = s => { if (s.T % 50 == 0 && St(s.F[1]).storage[1].count >= 40) { St(s.F[1]).storage[1].count -= 40; taken += 40; } };
        sim.Run(5401);
        var m1 = sim.M(1); var m2 = sim.M(2);
        Check(m1.Mode == FactoryMode.Frozen && taken > 0 && m1.Core.NumCount[1] == m2.Core.NumCount[1] && m1.Core.NumCount[1] == m1.Core.Den * 4 / 3,
            $"measuring: {taken} taken from the matrix slot between ticks (task 701) is not belt flow: measured {m1.Core.NumCount[1]} = the other planet's {m2.Core.NumCount[1]} = 4/3 x {m1.Core.Den}");
        // shadow: the same dispatches must reach the virtual slots
        FreezeManager.InitShadow(true, "E,G");
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sh = World(3, (i, s) => { s.F[i] = MakeFactory(i, 2911 + i); });
        SetLocal(sh.F[0].planet);
        sh.BeforeFrame = s => { if (MainManager.Factories.Count > 1 && s.M(1).Mode == FactoryMode.Shadow && s.T % 50 == 0 && St(s.F[1]).storage[1].count >= 40) St(s.F[1]).storage[1].count -= 40; };
        sh.Run(5401 + 20000);
        var e1 = sh.M(1).ShadowAccs['E']; var e2 = sh.M(2).ShadowAccs['E']; var g1 = sh.M(1).ShadowAccs['G'];
        FreezeManager.ReportBigSorters = 0; string rep = FreezeManager.ShadowReport(); FreezeManager.ReportBigSorters = FreezeManager.BigSorters;
        string line = rep.Split('\n').FirstOrDefault(x => x.Contains("2912") && x.Contains("outside the 1700-1800 window"));
        Check(sh.M(1).Mode == FactoryMode.Shadow && e1.LevelMax <= e2.LevelMax + 50 && g1.LevelMax <= e2.LevelMax + 50 && line != null && line.Contains("1700-1800 window -"),
            $"shadow: dispatches between ticks reach the virtual slots (level difference max E {e1.LevelMax}, G {g1.LevelMax}; planet without them {e2.LevelMax}); reported as transport outside the window: {line?.Trim()}");
        FreezeManager.InitShadow(false, null);
    }

    // 0.9.0: a small output pool that sits full (one ship of 360 an hour-like gap): its bank wakes it, the re-measurement
    // gives the same rate (quick refreeze), again and again; after 3 such refreezes the pool is blocked and stops waking
    static void BlockedPool(FreezeModel model)
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(4000000); o.Model = model; o.CatchUp = false; o.RegimeTicks = 1800; o.QuickRefreeze = true; o.AbsTol = 5000;   // a big planet's tolerance covers the tiny item
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 3001 + i, maxM: 600); s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 360; });
        SetLocal(sim.F[0].planet);
        sim.Run(3 * 3600 + 2);
        var m = sim.M(1);
        bool frozen0 = m.Mode == FactoryMode.Frozen;
        sim.P[1].TakeM = false;   // nobody takes the matrices any more; re-measuring sees 0, within the tolerance of the old rate
        sim.Run(120000);
        int bank = m.Wakes[(int)WakeReason.Bank];
        string blocked = m.BlockedPoolsText();
        int other = m.Wakes.Sum() - bank;
        long p0 = Sim.Total(sim.Pool[1], Mx, 6); long a0 = sim.Applied[1][1];
        sim.Run(36000);
        Check(frozen0 && bank == FactoryManager.BlockAfterRefreezes && other == 0 && m.QuickFreezes >= FactoryManager.BlockAfterRefreezes && blocked.Contains("item 6001 out") && m.Mode == FactoryMode.Frozen && m.Wakes[(int)WakeReason.Bank] == bank,
            $"model {model}: a full output pool with a tiny rate: {bank} Bank wakes, each refrozen quickly with the same rates ({m.QuickFreezes} quick), then blocked and no more wakes ({blocked}); FreezeRead: {FreezeManager.Report(1).Split('\n').FirstOrDefault(x => x.Contains("pool blocked"))?.Trim().Substring(0, 60)}...");
        Check(Sim.Total(sim.Pool[1], Mx, 6) - p0 <= sim.Applied[1][1] - a0 + 64,
            $"blocked pool: matrices registered {Sim.Total(sim.Pool[1], Mx, 6) - p0} follow what moved ({sim.Applied[1][1] - a0}) in 36000 ticks");
        // 0.9.1: the blocked-pool counts survive save / load (state file version 9)
        string dir = Path.Combine(Path.GetTempPath(), "PlanetFreezeOfflineState", Guid.NewGuid().ToString("N"));
        FreezeState.DirectoryOverride = dir; FreezeState.StateFile = ""; FreezeState.IgnoreTick = false;
        long T = GameMain.gameTick;
        FreezeState.TryWrite(T, out _);
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T + 1;
        MainManager.SetFactories(new PlanetFactory[2], new PlanetFactory[2], new long[2]);
        var mr = sim.M(1);
        Check(mr.Mode == FactoryMode.Frozen && mr.BlockedPoolsText().Contains("item 6001 out") && mr.Core.BlockedPoolKeys != null && mr.Core.BlockedPoolKeys.Count == 1,
            $"blocked pool still blocked after save / load ({mr.BlockedPoolsText()}; {FreezeState.LastRead})");
        FreezeState.DirectoryOverride = null;
        try { Directory.Delete(dir, true); } catch { }
        // 0.9.1: a layout change reported by the postfixes (FreezeLayoutPatch) wakes the frozen planet at the next tick start
        mr.LayoutChanged = "entity 12 removed";
        long t0 = GameMain.gameTick;
        sim.Run(1);
        Check(mr.Mode == FactoryMode.Measuring && mr.LastWakes.Last().Reason == WakeReason.Layout && mr.LastWakes.Last().Tick == t0 && mr.LastWakes.Last().Note.Contains("entity 12 removed"),
            $"layout change wakes at the next tick start, not at the 60-tick check ({mr.LastWakes.Last()})");
    }

    // 0.9.2, model H: own measured share per slot first, the pool only for the shortfall
    static void OwnFirst()
    {
        // inputs: three belt-fed demand towers of A, measured draws 0.5 / 0.5 / 0 a tick; all stocked
        FreezeCore Make(FreezeModel m)
        {
            var ids = new List<int> { 1, 2, 3 }; var vein = new List<bool> { false, false, false };
            var items = new List<int[]> { new[] { A }, new[] { A }, new[] { A } }; var max = new List<int[]> { new[] { 10000 }, new[] { 10000 }, new[] { 10000 } };
            var l = SlotLayout.Build(ids, vein, items, max);
            l.SetPorts(new List<bool> { false, false, false }, new List<bool[]> { new[] { true }, new[] { true }, new[] { true } });
            var o = O(); o.WindowTicks = 3600; o.Model = m; o.CatchUp = false; o.RegimeTicks = 1000000; o.SlackTicks = 600;
            var c = new FreezeCore(l, o);
            for (int w = 0; w < 3; w++)
            {
                var r = new WindowRecord(l);
                r.Count[0] = -1800; r.Count[1] = -1800; r.Count[2] = 0;
                for (int s = 0; s < 3; s++) r.Sample(s, 5000);
                r.Close(l); c.Recent.Add(r);
            }
            c.Freeze(new int[1]);
            return c;
        }
        long[] Run(FreezeCore c, Func<int, long[], bool> dry, out long sum)
        {
            long[] cnt = { 6000, 6000, 6000 }, inc = new long[3], ap = new long[3], ai = new long[3];
            sum = 0;
            for (int t = 0; t < 3600; t++)
            {
                dry(t, cnt);
                c.Step(cnt, inc, ap, ai, null, out int ws);
                for (int s = 0; s < 3; s++) { cnt[s] += ap[s]; sum -= ap[s]; }
            }
            return cnt;
        }
        var h = Make(FreezeModel.H); var g = Make(FreezeModel.G);
        long sh, sg;
        var ch = Run(h, (t, c) => false, out sh); var cg = Run(g, (t, c) => false, out sg);
        Check(h.PoolSlots.Length == 1 && h.PoolSlots[0].Length == 3 && ch[2] == 6000 && ch[0] == 6000 - 1800 && ch[1] == 6000 - 1800 && sh == 3600 && cg[2] < 6000 && sg == 3600,
            $"H: towers are drawn at their own measured rates (stocks {string.Join("/", ch)}; the tower never drawn while measured untouched), G draws all by stock ({string.Join("/", cg)}); both take the measured total ({sh}, {sg})");
        // tower 0 runs dry (drones empty it every tick): its share is borrowed from the others, the total stays
        var h2 = Make(FreezeModel.H);
        var c2 = Run(h2, (t, c) => { if (t > 0) c[0] = 0; return true; }, out long s2);
        Check(s2 == 3600 && c2[1] < 6000 - 1800 && c2[2] < 6000 && h2.PoolBank[0] == 0,
            $"H: a dry tower's share is borrowed from the others ({s2} of 3600 taken; stocks {string.Join("/", c2)}), the pool bank stays 0");
        Check(h.PoolApplied[0] == -3600 && h.PoolTicks[0] == 3600 && h2.PoolTransport[0] < 0,
            $"ledger: applied {h.PoolApplied[0]} in {h.PoolTicks[0]} ticks; transport seen by the dry pool {h2.PoolTransport[0]} (the drones' takes)");
    }

    // model G through the whole frozen path (fast FrozenEnd, statistics): a steady planet stays frozen and exact
    static void PoolingSim()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.Model = FreezeModel.G; o.CatchUp = false; o.RegimeTicks = 1800;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 2801 + i); });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1);
        long p0 = Sim.Total(sim.Pool[1], Mx, 6), a0 = sim.Applied[1][1], f0 = sim.FrozenTicks[1];
        sim.Run(20000);
        long dp = Sim.Total(sim.Pool[1], Mx, 6) - p0, da = sim.Applied[1][1] - a0, dt = sim.FrozenTicks[1] - f0;
        Check(m.Mode == FactoryMode.Frozen && m.Core.Opt.Model == FreezeModel.G && m.Wakes.Sum() == 0 && m.Core.PoolSlots != null && Math.Abs(dp - 4.0 / 3 * dt) <= 2 && Math.Abs(da - 4.0 / 3 * dt) <= 600,
            $"G on the frozen path: no wake, matrices registered {dp} and applied {da} in {dt} ticks (4/3 a tick = {4.0 / 3 * dt:0}; pools {m.Core.PoolSlots?.Length})");
    }

    // shadow tool, variant E: the 5403 case (the output pinned after measuring) wakes the variant (Bank)
    static void ShadowBankWake()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.RegimeTicks = 1800; o.CatchUp = false;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        FreezeManager.InitShadow(true, "B,E");
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 2401 + i, maxM: 600); s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 360; });
        SetLocal(sim.F[0].planet);
        sim.Run(14000);
        var m2 = sim.M(2);
        Check(m2.Mode == FactoryMode.Shadow, "shadow: pinned-output factory in mode Shadow");
        sim.P[2].TakeM = false;
        sim.Run(6000);
        var e = m2.ShadowAccs['E']; var b = m2.ShadowAccs['B'];
        double Pr(ShadowAcc acc, int id) { acc.ModelProd.TryGetValue(id, out double mv); acc.RealProd.TryGetValue(id, out double rv); return rv != 0 ? mv / rv : (mv == 0 ? 1 : 99); }
        Check(e.Wakes[(int)WakeReason.Bank] >= 1 && e.LastWake.StartsWith("Bank") && b.Wakes[(int)WakeReason.Bank] == 0,
            $"variant E: output pinned after measuring -> Bank wake ({e.LastWake}); variant B throttles instead (wakes {string.Join(",", b.Wakes)})");
        FreezeManager.InitShadow(false, null);
    }

    static void QuickLowFlowAndReasons()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(12000); o.LowFlowPerMin = 30000; o.UnstableN = 5;   // slow re-measure (off by default since 0.9.1)
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 1701 + i, ejector: i == 2); s.P[i].Alternate = i == 1; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m1 = sim.M(1);
        Check(m1.Mode == FactoryMode.Frozen && m1.Core.LowFlowFreeze, "standby-like planet frozen by the low-flow rule");
        var diag = FreezeManager.GetDiagnostics();
        Check(diag[0].ActiveReason == "Normal: local planet" && diag[2].ActiveReason.Contains("ejector") && diag[1].ActiveReason == "",
            $"active reasons: [{diag[0].ActiveReason}] [{diag[2].ActiveReason}] frozen [{diag[1].ActiveReason}]");
        long until = m1.ModeSince + m1.MaxTicksDeadline(12000) + 1;
        while (sim.T < until) sim.Tick();
        bool slow = m1.Mode == FactoryMode.Measuring && m1.SlowPeriod == 5;
        string reason = FreezeManager.GetDiagnostics()[1].ActiveReason;
        sim.Run(1801);
        Check(slow && reason.Contains("slow 1 in 5") && reason.Contains("quick refreeze armed"), $"the re-measure of a low-flow-frozen factory runs 1 tick in 5 ({reason})");
        Check(m1.Mode == FactoryMode.Frozen && m1.QuickFreezes == 1 && m1.Core.LowFlowFreeze && m1.Core.Den == 1800 && m1.SlowPeriod == 0,
            $"its first window disagrees with the stored ones but every item is below LowFlowPerMin: refrozen on that window alone (quick {m1.QuickFreezes}, refused {m1.QuickFailed})");
    }

    // ================================================================== 0.9.3: mass balance (steady-state) test

    static void BalanceOptions()
    {
        var o = new FreezeOptions();
        Check(o.BalanceRelTol == 0.25 && o.BalanceAbsPerMin == 120 && !o.BalanceGate, "defaults: FreezeBalanceRelTol 0.25, FreezeBalanceAbsPerMin 120, FreezeBalanceGate off");
        FreezeManager.Configure(FreezeMode.Auto, "", new FreezeOptions());
        string t = FreezeManager.SetOption("FreezeBalanceRelTol", 0.3) + FreezeManager.SetOption("BalanceAbsPerMin", 200) + FreezeManager.SetOption("FreezeBalanceGate", 1);
        var oo = FreezeManager.Options;
        bool set = oo.BalanceRelTol == 0.3 && oo.BalanceAbsPerMin == 200 && oo.BalanceGate && t.Contains("BalanceRelTol=0.3 BalanceAbsPerMin=200 BalanceGate=True");
        FreezeManager.SetOption("BalanceGate", 0); FreezeManager.SetOption("BalanceRelTol", -1); FreezeManager.SetOption("BalanceAbsPerMin", -5);
        bool back = !FreezeManager.Options.BalanceGate && FreezeManager.Options.BalanceRelTol == 0 && FreezeManager.Options.BalanceAbsPerMin == 0;
        Check(set && back, $"SetOption BalanceRelTol / BalanceAbsPerMin / BalanceGate round trip (with and without the Freeze prefix), negatives sanitized to 0 ({t.Substring(t.LastIndexOf("BalanceRelTol"))})");
        FreezeManager.Configure(FreezeMode.Auto, "", new FreezeOptions());
    }

    static void BalanceUnit()
    {
        // station 1 (vein collector): Ore in slot 0; station 2: A, warpers, B
        var l = SlotLayout.Build(new List<int> { 1, 2 }, new List<bool> { true, false }, new List<int[]> { new[] { Ore }, new[] { A, Wp, B } }, new List<int[]> { new[] { 1000 }, new[] { 1000, 1000, 1000 } });
        var core = new FreezeCore(l, new FreezeOptions { WindowTicks = 3600 });
        core.StatItemIds = new[] { 0, A, B, Ore, Wp };
        WindowRecord W(long a, long consA, long ore, long mineral, long prodOre, long wp, long b, long prodB)
        {
            var w = new WindowRecord(l);
            w.Count[0] = ore; w.Count[1] = a; w.Count[2] = wp; w.Count[3] = b; w.Mineral[0] = mineral;
            w.EnsureStat(5); w.Cons[1] = consA; w.Prod[3] = prodOre; w.Prod[2] = prodB;
            w.Close(l);
            return w;
        }
        // balanced: A taken ~ consumed; ore collected into slot 0 (Mineral, transport step) ~ registered by the miner (factory step)
        var ok = new[] { W(-5000, 5000, 0, 900, 900, 0, 0, 0), W(-4000, 4100, 0, 1100, 1000, 0, 0, 0) };
        bool b1 = core.WindowsBalanced(ok, out string w1);
        // warpers leave a slot unregistered (to the warper count): exempt; B enters the towers, produced 1000 of 1000
        var exempt = new[] { W(-5000, 5000, 0, 0, 0, -3000, 1000, 1000) };
        bool b2 = core.WindowsBalanced(exempt, out string w2);
        // A leaves the towers, nothing consumes it: not steady; tolerance 120 x 1 min x 1 + 0.25 x 5000 = 1370
        var drain = new[] { W(-5000, 3500, 0, 0, 0, 0, 0, 0) };
        bool b3 = !core.WindowsBalanced(drain, out string w3) && w3 == "item 1101 left towers 5000, consumed 3500, produced 0 (piled up 1500, tolerance 1370)";
        var edge = new[] { W(-5000, 3631, 0, 0, 0, 0, 0, 0) };   // piled up 1369 <= 1370
        bool b4 = core.WindowsBalanced(edge, out _);
        // ore registered by the miner but never reaching the tower (Mineral 0): piles up in the collector -> not steady
        bool b5 = !core.WindowsBalanced(new[] { W(0, 0, 0, 0, 2000, 0, 0, 0) }, out string w5) && w5.StartsWith("item " + Ore);
        // what PlanetMiner mined is exempt; no statistics table at all: the test passes (nothing known)
        core.MinedItems = new HashSet<int> { A };
        bool b6 = core.WindowsBalanced(drain, out _);
        core.MinedItems = null; core.StatItemIds = null;
        bool b7 = core.WindowsBalanced(drain, out _) && core.BalanceWorst == "";
        Check(b1 && b2 && b3 && b4 && b5 && b6 && b7,
            $"WindowsBalanced: consumption / production / vein-collector mineral balance ({w1}); warpers exempt ({w2}); an unconsumed drain is not steady ({w3}); the tolerance is inclusive; ore registered but not delivered fails ({w5}); PlanetMiner items exempt; no statistics table = pass");
    }

    /// <summary>The bug of 2026-11-29: a dark planet frozen at zero flow, fuel slot changed, the tower fills the empty belts.</summary>
    static void BalanceTransient()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.LowFlowPerMin = 30000; o.RegimeTicks = 400000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 3101 + i);
            if (i == 1) { var p = s.P[i]; p.PatA = new[] { 0, 0, 0, 0, 0 }; p.PatM = new[] { 0, 0, 0 }; p.ConsB = 0; p.Hash = 0; }   // no power: nothing runs
        });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1);
        Check(m.Mode == FactoryMode.Frozen && m.Core.NumCount.All(v => v == 0) && !m.Core.LowFlowFreeze, "dark planet frozen with every flow 0");
        long tw = sim.T;
        sim.P[1].FillA = new long[] { 3191, 2700, 1796 }; sim.P[1].FillStart = tw;   // A pushed onto the empty belts, falling, consumed 0
        m.LayoutChanged = "station 1 slot 0 set";
        sim.Run(1);
        Check(m.Mode == FactoryMode.Measuring && m.Wakes[(int)WakeReason.Layout] == 1 && m.Core.QuickRef == null, $"Layout wake ({m.LastWakes.Last()}), measuring, no quick refreeze");
        sim.Run(3 * 1800);
        var rec = m.Core.Recent;
        bool sums = rec.Count == 3 && rec[0].ItemTotals[A] == -3191 && rec[1].ItemTotals[A] == -2700 && rec[2].ItemTotals[A] == -1796;
        Check(sums && m.Mode == FactoryMode.Measuring && !m.PendingFreeze && m.Core.LastUnstable.StartsWith("low flow (5125/min) but not steady: item 1101 left towers 7687, consumed 0, produced 0"),
            $"three windows A -3191 / -2700 / -1796, consumed 0: below LowFlowPerMin but NOT frozen ({m.Core.LastUnstable})");
        var d = FreezeManager.GetDiagnostics()[1];
        Check(d.Mode == "Measuring" && !d.BalanceOk && d.BalanceWorst.StartsWith("item 1101 left towers 7687") && FreezeManager.Report().Contains("but not steady"),
            $"diagnostics while measuring: balance not ok, worst {d.BalanceWorst}");
        sim.Run(3 * 1800 + 1);
        Check(m.Mode == FactoryMode.Frozen && m.ModeSince == tw + 6 * 1800 && m.Core.NumCount.All(v => v == 0) && !m.Core.LowFlowFreeze && m.Core.BalanceOk && m.Freezes == 2,
            $"belts full, flow 0 for K windows: frozen again by the normal rule with every rate 0, {m.ModeSince - tw} ticks after the wake (nothing replayed into nothing)");
    }

    /// <summary>Quick path: a low-flow-frozen planet's MaxTicks re-measure sees an unconsumed drain: not refrozen on that window.</summary>
    static void BalanceQuick()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(12000); o.LowFlowPerMin = 30000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 3201 + i); s.P[i].Alternate = i == 1; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1);
        Check(m.Mode == FactoryMode.Frozen && m.Core.LowFlowFreeze && m.Core.BalanceOk, "bursty standby planet frozen by the low-flow rule (windows steady)");
        long due = m.ModeSince + m.MaxTicksDeadline(12000);
        sim.P[1].FillA = new long[] { 5000 }; sim.P[1].FillStart = due;
        while (sim.T <= due) sim.Tick();
        Check(m.Mode == FactoryMode.Measuring && m.Wakes[(int)WakeReason.MaxTicks] == 1 && m.Core.QuickRef != null, "MaxTicks wake, quick refreeze armed");
        sim.Run(1800);
        Check(m.Mode == FactoryMode.Measuring && m.QuickFreezes == 0 && m.QuickFailed == 1 && m.LastQuickFail.Contains("but not steady: item 1101 left towers")
              && m.Core.LastUnstable.StartsWith("quick refreeze refused: low flow"),
            $"new window below LowFlowPerMin but A drained 5000 more than consumed: not refrozen on it ({m.LastQuickFail})");
    }

    /// <summary>A standby planet: bursty but balanced (outflow = consumption, inflow = production) still freezes by the low-flow rule, rates as before.</summary>
    static void BalanceStandby()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.LowFlowPerMin = 30000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 3301 + i); s.P[i].Alternate = i == 1; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1); var c = m.Core;
        var d = FreezeManager.GetDiagnostics()[1];
        Check(m.Mode == FactoryMode.Frozen && c.LowFlowFreeze && c.Den == 5400 && c.NumCount[0] == -(2 * 1800 + 4 * 1800 + 2 * 1800) && c.NumCount[1] == 7200 && c.NumCount[2] == -5400
              && c.BalanceOk && c.BalanceWorst.Length > 0 && d.LowFlowFreeze && d.BalanceOk && d.BalanceWorst == c.BalanceWorst && FreezeManager.Report().Contains("(low-flow freeze)") && FreezeManager.Report().Contains("balance ok"),
            $"windows disagree (A 2 / 4 / 2 a tick) but balance: frozen by the low-flow rule on the same rates as 0.9.2 (A {c.NumCount[0]}, matrix {c.NumCount[1]}, B {c.NumCount[2]} / {c.Den}); diagnostics LowFlowFreeze, balance ok ({c.BalanceWorst})");
    }

    /// <summary>Normal stable freeze with an imbalance: frozen as before with BalanceWorst set; FreezeBalanceGate on: not frozen.</summary>
    static void BalanceNormalGate()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        Action<int, Sim> make = (i, s) => { s.F[i] = MakeFactory(i, 3401 + i); if (i == 1) { s.P[i].FillA = Enumerable.Repeat(3600L, 60).ToArray(); s.P[i].FillStart = T0; } };
        var sim = World(3, make);
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1); var c = m.Core;
        Check(m.Mode == FactoryMode.Frozen && !c.LowFlowFreeze && c.NumCount[0] == -(14040 + 10800) && c.NumCons[Array.IndexOf(c.StatItems, A)] == 14040 && !c.BalanceOk
              && c.BalanceWorst == "item 1101 left towers 24840, consumed 14040, produced 0 (piled up 10800, tolerance 6390)" && FreezeManager.GetDiagnostics()[1].BalanceWorst == c.BalanceWorst
              && sim.M(2).Mode == FactoryMode.Frozen && sim.M(2).Core.BalanceOk,
            $"stable windows with A drained 2 a tick unconsumed: frozen by the normal rule as before (A {c.NumCount[0]}/{c.Den}), diagnostic BalanceWorst: {c.BalanceWorst}");
        sim.Run(3000);
        Check(sim.ExactFrozen(1, out string why), "its frozen replay is the unchanged exact carry" + why);
        var og = O(); og.BalanceGate = true;
        FreezeManager.Configure(FreezeMode.Auto, "", og);
        var sim2 = World(3, make);
        SetLocal(sim2.F[0].planet);
        sim2.Run(5401 + 1800);
        var m2 = sim2.M(1);
        Check(m2.Mode == FactoryMode.Measuring && m2.Freezes == 0 && m2.Core.LastUnstable.StartsWith("stable but not steady: item 1101") && m2.Core.FailStreak == 2
              && sim2.M(2).Mode == FactoryMode.Frozen,
            $"FreezeBalanceGate on: the unbalanced one is not frozen ({m2.Core.LastUnstable}, fails {m2.Core.FailStreak}); the balanced one still is");
    }

    /// <summary>A low-flow freeze in a state file (as 0.9.2 wrote it) whose windows are not steady is not restored.</summary>
    static void BalanceRestore()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PlanetFreezeOfflineState", Guid.NewGuid().ToString("N"));
        FreezeState.DirectoryOverride = dir; FreezeState.StateFile = ""; FreezeState.IgnoreTick = false;
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.LowFlowPerMin = 30000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 3501 + i); s.P[i].Alternate = i >= 1; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401 + 100);
        bool both = sim.M(1).Core.LowFlowFreeze && sim.M(2).Core.LowFlowFreeze && sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Frozen;
        foreach (var r in sim.M(1).Core.Recent) r.ItemTotals[A] -= 3000;   // stored windows as if A had also filled belts
        long T = GameMain.gameTick;
        FreezeState.TryWrite(T, out _);
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T + 1;
        MainManager.SetFactories(new PlanetFactory[3], new PlanetFactory[3], new long[3]);
        Check(both && sim.M(1).Mode == FactoryMode.Measuring && sim.M(2).Mode == FactoryMode.Frozen && FreezeState.LastRejectReasons.Contains("low-flow freeze not steady: item 1101"),
            $"load: the unsteady low-flow freeze measures again, the steady one is restored ({FreezeState.LastRejectReasons})");
        FreezeState.DirectoryOverride = null;
        try { Directory.Delete(dir, true); } catch { }
    }

    static void Relay()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.RegimeTicks = 1800;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        o.RegimeTicks = 100000; FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 951 + i, relay: i == 1); s.P[i].Relay = i == 1; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1);
        var c = m.Core;
        int sa = Array.FindIndex(Enumerable.Range(0, c.Layout.SlotCount).ToArray(), s => c.Layout.StationIds[c.Layout.SlotStation[s]] == 1 && c.Layout.ItemId[s] == Xr);
        int sb = Array.FindIndex(Enumerable.Range(0, c.Layout.SlotCount).ToArray(), s => c.Layout.StationIds[c.Layout.SlotStation[s]] == 2);
        Check(m.Mode == FactoryMode.Frozen && c.EffNum[sa] > 0 && c.EffNum[sb] < 0, $"collect-then-hand-out towers frozen: tower A in +{c.EffNum[sa]}, tower B out {c.EffNum[sb]} (same item, two slots)");
        sim.Run(5000);
        var A1 = St(sim.F[1]); var B1 = sim.F[1].transport.stationPool[2];
        B1.storage[0].count = 300;   // tower B lower, so it starves while tower A still has room
        sim.P[1].PauseDrones = true;
        long maxA = 0, minBc = long.MaxValue; bool aGrewWhileBStarved = false; long aAtStarve = -1; double maxS = 0, maxBlock = 0;
        sim.EveryTick = s =>
        {
            maxA = Math.Max(maxA, A1.storage[3].count); minBc = Math.Min(minBc, B1.storage[0].count);
            maxS = Math.Max(maxS, m.Core.CurS); maxBlock = Math.Max(maxBlock, m.Core.CurB);
            if (B1.storage[0].count == 0 && aAtStarve < 0) aAtStarve = A1.storage[3].count;
            if (aAtStarve >= 0 && A1.storage[3].count > aAtStarve + 50) aGrewWhileBStarved = true;
        };
        sim.Run(2000);
        sim.P[1].PauseDrones = false;
        sim.Run(3000);
        Check(maxA <= 1000 && minBc >= 0 && maxS > 0.2 && maxBlock > 0.1 && aGrewWhileBStarved,
            $"drones paused 2000 ticks: B starves (s {maxS:0.##}), A keeps collecting its own item (no self-throttle) until blocked at max (b {maxBlock:0.##}); counts stay in [0, max] (A <= {maxA}, B >= {minBc})");
        sim.Run(2000);
        Check(m.Mode == FactoryMode.Frozen && m.Wakes.Sum() == 0 && m.Core.CurB == 0 && m.Core.CurS < 0.01 && A1.storage[3].count < 1000 && B1.storage[0].count > 0,
            $"drones back: both towers recover, throttle 0 again, no deadlock and no wake (A {A1.storage[3].count}, B {B1.storage[0].count}, average loss {m.Core.AverageLoss:0.###})");
    }

    static void SlowMeasuring()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.UnstableAfter = 2; o.UnstableN = 3;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => { s.F[i] = MakeFactory(i, 981 + i); s.P[i].Alternate = i == 1; });
        SetLocal(sim.F[0].planet);
        sim.Run(7201);
        var m = sim.M(1);
        bool pattern = true, div = true;
        sim.EveryTick = s =>
        {
            if (m.Mode != FactoryMode.Measuring) return;
            if (m.IsActive != ((1 + s.T) % 3 == 0)) pattern = false;
            if (FreezeManager.StatDivisor(1) != 3 || MainManager.IsEveryTick(1)) div = false;
        };
        Check(m.Mode == FactoryMode.Measuring && m.SlowPeriod == 3 && m.UnstableFails >= 2, $"after 2 failed comparisons: slow measuring 1 tick in 3 (UpdatePeriod 1, UnstableN 3; fails {m.UnstableFails})");
        sim.Run(1000);
        sim.P[1].Alternate = false;
        long until = sim.T + 20000;
        while (sim.T < until && m.Mode != FactoryMode.Frozen) sim.Tick();
        Check(pattern && div, "slow: simulated on (index + tick) % 3 == 0 only, StatDivisor 3, no real-time corrections");
        double rate = m.Mode == FactoryMode.Frozen ? (double)m.Core.NumCount[0] / m.Core.Den : 0;
        double prod = m.Mode == FactoryMode.Frozen ? (double)m.Core.NumProd[Array.IndexOf(m.Core.StatItems, Mx)] / m.Core.Den : 0;
        Check(m.Mode == FactoryMode.Frozen && Math.Abs(rate + 2.6) < 0.03 && Math.Abs(prod - (double)m.Core.NumCount[1] / m.Core.Den) < 0.01 && m.SlowPeriod == 0,
            $"steady again: the windows built from what the stations really got (replays included) agree and it freezes on the true rates (A {rate:0.###} a tick; matrix statistics {prod:0.###} = station gain {(double)m.Core.NumCount[1] / m.Core.Den:0.###}: the registers kept on idle ticks are counted every tick)");
    }

    static void SlowFromStart()
    {
        // 1.1.0: UnstableAfter 0 = every measurement simulated 1 tick in N from its first window; the local planet stays live
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.UnstableAfter = 0; o.UnstableN = 3;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => s.F[i] = MakeFactory(i, 1101 + i));
        SetLocal(sim.F[0].planet);
        sim.Run(10);
        var m = sim.M(1);
        bool pattern = true;
        sim.EveryTick = s => { if (m.Mode == FactoryMode.Measuring && m.IsActive != ((1 + s.T) % 3 == 0)) pattern = false; };
        Check(m.Mode == FactoryMode.Measuring && m.SlowPeriod == 3 && FreezeManager.StatDivisor(1) == 3 && sim.M(0).SlowPeriod == 0,
            $"UnstableAfter 0: slow 1 in 3 from the first window (SlowPeriod {m.SlowPeriod}), local planet not slowed");
        long until = sim.T + 20000;
        while (sim.T < until && m.Mode != FactoryMode.Frozen) sim.Tick();
        double rate = m.Mode == FactoryMode.Frozen ? (double)m.Core.NumCount[0] / m.Core.Den : 0;
        Check(pattern && m.Mode == FactoryMode.Frozen && Math.Abs(rate + 2.6) < 0.03 && m.SlowPeriod == 0,
            $"slow from the start freezes on the true rates (A {rate:0.###} a tick) and leaves slow mode when frozen");
    }

    static void QuickRefreeze()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O(20000));
        var sim = World(5, (i, s) => s.F[i] = MakeFactory(i, 1001 + i));
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = Enumerable.Range(0, 5).Select(sim.M).ToArray();
        Check(Enumerable.Range(1, 4).All(i => m[i].Mode == FactoryMode.Frozen), "four researching factories frozen");
        // tech switch: hash per matrix changes (factory 1 and 2: 1000 -> 1860 a tick), flows unchanged
        sim.P[1].Hash = 1860; sim.P[2].Hash = 1860; sim.P[3].Hash = 1860;
        sim.P[3].PatA = new[] { 4, 4, 4, 4, 4 };    // factory 3: its flows change too
        var oq = O(20000); oq.QuickRefreeze = false;
        SetTech(7);
        long tw = sim.T;
        sim.Run(1);
        Check(m[1].Wakes[(int)WakeReason.Tech] == 1 && m[1].Core.QuickRef != null && m[3].Core.QuickRef != null, "tech changed: they wake, the quick refreeze is armed");
        sim.Run(1800);
        var c1 = m[1].Core;
        Check(m[1].Mode == FactoryMode.Frozen && m[1].ModeSince == tw + 1800 && m[1].QuickFreezes == 1 && c1.NumPower[4] == 1860L * c1.Den && c1.NumCount[0] == -2.6 * c1.Den,
            $"first window agrees with the frozen item rates: refrozen after ONE window ({m[1].ModeSince - tw} ticks), hash = the new window's (1860 a tick), item rates from the stored windows + the new one");
        Check(m[3].Mode == FactoryMode.Measuring && m[3].Core.QuickRefusedWhy != null && m[3].Core.LastUnstable.StartsWith("quick refreeze refused") && m[3].QuickFreezes == 0,
            $"flows changed: quick refreeze refused ({m[3].Core.LastUnstable}), the normal K-window path follows");
        sim.Run(3601);
        Check(m[3].Mode == FactoryMode.Frozen && m[3].Core.NumCount[0] == -4 * m[3].Core.Den && !m[3].Core.QuickFrozen, "... and freezes after K windows on the new flows");
        // MaxTicks with a changed hash: not exempt -> refused
        var m4 = m[4];
        sim.P[4].Hash = 3000;
        long until = m4.ModeSince + 20000 + 4 * 20000 / 5 + 1;
        while (sim.T < until) sim.Tick();
        sim.Run(1800);
        Check(m4.Wakes[(int)WakeReason.MaxTicks] == 1 && m4.Mode == FactoryMode.Measuring && m4.Core.QuickRefusedWhy != null && m4.Core.QuickRefusedWhy.Contains("hash"),
            $"MaxTicks wake: the hash is compared too, a different hash refuses the quick path ({m4.Core.LastUnstable})");
        // switched off
        FreezeManager.Configure(FreezeMode.Auto, "", oq);
        sim.Run(5402);
        long t2 = sim.T;
        SetTech(8);
        sim.Run(1802);
        Check(m[1].Mode == FactoryMode.Measuring && m[1].Core.QuickRef == null && m[1].QuickFreezes >= 1, "FreezeQuickRefreeze off: after a Tech wake the factory measures K windows again");
    }

    static void MatrixLimitedTech()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        // tech 1: 10 points of each matrix a hash; tech 2: 20 (hash per matrix halves); tech 3: two kinds only; tech 4: 10 / 20 pattern
        FreezeManager.TechItemPoints = id => id == 1 ? new[] { 10, 10, 10, 10, 10, 10 } : id == 2 ? new[] { 20, 20, 20, 20, 20, 20 }
            : id == 3 ? new[] { 10, 10, 0, 0, 0, 0 } : id == 4 ? new[] { 10, 20, 10, 10, 10, 10 } : null;
        FreezeManager.ResetTechPoints();
        var om = O(30000); om.RegimeTicks = 1800;
        FreezeManager.Configure(FreezeMode.Auto, "", om);
        var sim = World(3, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 1201 + i);
            if (i == 1)   // 10 research labs; techSpeed 1000 would give 10 000 hash a tick: the measured 1000 is matrix-limited
            {
                var fs = s.F[i].factorySystem; fs.labCursor = 11; fs.labPool = new LabComponent[11];
                for (int q = 1; q <= 10; q++) { fs.labPool[q].id = q; fs.labPool[q].researchMode = true; }
            }
        });
        GameMain.data.history.techSpeed = 1000;
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m1 = sim.M(1); var m2 = sim.M(2);
        Check(m1.Mode == FactoryMode.Frozen && m1.MatrixLimited && m1.Core.NumPower[4] == 1000L * 10 * 5400 && m2.Mode == FactoryMode.Frozen && !m2.MatrixLimited,
            $"frozen: factory 1 matrix-limited (research stored as matrix points: {m1.Core.NumPower[4]} = 1000 hash x 10 points x 5400), factory 2 without labs counts as speed-limited");
        SetTech(2);
        long h0 = sim.HashFrozen[1];
        sim.Run(1000);
        long h1 = sim.HashFrozen[1] - h0;
        Check(m1.Mode == FactoryMode.Frozen && m1.Wakes.Sum() == 0 && Math.Abs(h1 - 500 * 1000) <= 1 && m2.Wakes[(int)WakeReason.Tech] == 1,
            $"tech 1 -> 2 (same kinds, twice the points): matrix-limited factory stays frozen and adds {h1} hash in 1000 ticks (500 a tick); the speed-limited one wakes");
        SetTech(0);
        long h2 = sim.HashFrozen[1];
        sim.Run(300);
        Check(m1.Mode == FactoryMode.Frozen && sim.HashFrozen[1] == h2, "no tech for 300 ticks (AutoQueueTech gap): no wake, no hash");
        SetTech(4);
        sim.Run(1);
        Check(m1.Wakes[(int)WakeReason.Tech] == 1 && m1.LastWakes.Last().Note.Contains("pattern"), $"a tech with a different point pattern wakes it ({m1.LastWakes.Last()})");
        // back to tech 2 at once (matrix-limited labs: 10 000 points / 20 a hash = 500 hash a tick): quick refreeze on it
        SetTech(2); sim.P[1].Hash = 500;
        sim.Run(1801);
        Check(m1.Mode == FactoryMode.Frozen && m1.QuickFreezes == 1 && m1.MatrixLimited, $"refrozen after one window on tech 2 (quick {m1.QuickFreezes} of {m1.QuickTried})");
        SetTech(1); sim.P[1].Hash = 1000;   // the labs now make 1000 hash a tick again
        sim.Run(10);
        Check(m1.Mode == FactoryMode.Frozen && m1.Wakes[(int)WakeReason.Tech] == 1, "tech 2 -> 1: no wake");
        // MaxTicks re-measure under tech 1 after freezing under tech 2: the hash agrees in matrix points (not exempt)
        long until = m1.ModeSince + m1.MaxTicksDeadline(30000) + 1;
        while (sim.T < until) sim.Tick();
        int q0 = m1.QuickFreezes;
        sim.Run(1801);
        Check(m1.Wakes[(int)WakeReason.MaxTicks] >= 1 && m1.Mode == FactoryMode.Frozen && m1.QuickFreezes == q0 + 1,
            $"MaxTicks wake with another tech current: the hash agrees in matrix points, quick refreeze succeeds (quick {m1.QuickFreezes} of {m1.QuickTried}, refused {m1.QuickFailed}: {m1.LastQuickFail})");
        FreezeManager.TechItemPoints = id => id > 0 ? new[] { 1, 1, 1, 1, 1, 1 } : null;
        FreezeManager.ResetTechPoints();
    }

    static void Stagger()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O(8000));
        var sim = World(5, (i, s) => s.F[i] = MakeFactory(i, 1301 + i));
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        long tf = sim.T - 1;
        var wakes = new long[5];
        sim.EveryTick = s => { for (int i = 1; i < 5; i++) if (wakes[i] == 0 && s.M(i).Wakes[(int)WakeReason.MaxTicks] > 0) wakes[i] = s.T; };
        sim.Run(16000);
        bool ok = true;
        for (int i = 1; i < 5; i++) if (wakes[i] - tf != 8000 + 8000L * i / 5) ok = false;
        Check(ok, $"stagger: factories frozen on the same tick re-measure at MaxTicks + index/count x MaxTicks ({string.Join(", ", wakes.Skip(1).Select(w => w - tf))})");
    }

    static void OutsideAtFreeze()
    {
        // slow measuring's replays can leave an output above max when the freeze starts: no Bounds wake, the slot is blocked
        var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { new[] { Mx, A } }, new List<int[]> { new[] { 1000, 1000 } });
        var core = new FreezeCore(l, O());
        for (int k = 0; k < 3; k++) { var w = new WindowRecord(l); w.Count[0] = 60; w.Count[1] = -60; w.Sample(0, 500); w.Sample(1, 500); w.Close(l); core.Recent.Add(w); }
        core.Freeze(new int[1]);
        Check(core.CheckSlot(0, 1000 + 5000, 0) == null && core.CheckSlot(1, -5000, 0) == null && core.CheckSlot(0, 1000 + 5000, 1) == WakeReason.Bounds && core.CheckSlot(1, -5000, -1) == WakeReason.Bounds,
            "Bounds only when the freeze itself moved the slot out this tick; a slot already outside is no wake");
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.RegimeTicks = 100000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => s.F[i] = MakeFactory(i, 1101 + i, maxM: i == 1 ? 1000 : 10000));
        SetLocal(sim.F[0].planet);
        sim.Run(5400);           // the freeze is applied on the next tick
        var m = sim.M(1);
        var st = St(sim.F[1]);
        st.storage[1].count = 1000 + 3000;   // output already far above max + slack when the freeze starts
        st.storage[2].count = -3000;         // input already far below -slack
        long maxSeenM = 0; bool grewWhileOver = false; long prevM = st.storage[1].count;
        sim.EveryTick = s =>
        {
            long cm = St(s.F[1]).storage[1].count;
            if (prevM > 1000 && cm > prevM) grewWhileOver = true;
            prevM = cm; maxSeenM = Math.Max(maxSeenM, cm);
        };
        sim.Run(3000);
        Check(m.Mode == FactoryMode.Frozen && m.Freezes == 1 && m.Wakes.Sum() == 0 && !grewWhileOver && st.storage[1].count <= 1000 && st.storage[2].count > -3000,
            $"freeze starting with an output at 4000/1000 and an input at -3000: no wake on the first tick or later, the output only falls (ships), the input only rises (now {st.storage[1].count}, {st.storage[2].count})");
    }

    static byte[] CoreBytes(FreezeCore c)
    {
        using (var ms = new MemoryStream()) { using (var w = new BinaryWriter(ms)) c.WriteFrozen(w); return ms.ToArray(); }
    }

    static void StateFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PlanetFreezeOfflineState", Guid.NewGuid().ToString("N"));
        FreezeState.DirectoryOverride = dir; FreezeState.StateFile = ""; FreezeState.IgnoreTick = false;
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(4, (i, s) => { s.F[i] = MakeFactory(i, 1401 + i, veinCollector: i == 3); if (i == 3) s.P[i].Mineral = true; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401 + 2345);
        long T = GameMain.gameTick;   // the last simulated tick: what a save between frames holds
        var before = CoreBytes(sim.M(1).Core);
        long since = sim.M(1).ModeSince;
        Check(FreezeState.TryWrite(T, out string path) && File.Exists(path) && path.Contains("state-18684627-" + T), $"state file written for seed and tick: {Path.GetFileName(path)} ({FreezeState.LastWrite})");

        // "load" the same save: managers dropped, first tick T + 1
        MainManager.Init(); FreezeState.OnGameBegin();
        GameMain.gameTick = T + 1;
        var wf = new PlanetFactory[4]; var idf = new PlanetFactory[4]; var tf = new long[4];
        MainManager.SetFactories(wf, idf, tf);
        var after = CoreBytes(sim.M(1).Core);
        Check(sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Frozen && sim.M(3).Mode == FactoryMode.Frozen && sim.M(1).RestoredFromFile == 1
              && before.SequenceEqual(after) && sim.M(1).ModeSince == since && FreezeState.LastRestored == 3,
            $"after the load: frozen from the first tick, the restored state byte-identical (windows, numerators, carries, classes, throttle), ModeSince kept ({FreezeState.LastRead})");
        sim.Run(3000);
        bool e1 = sim.ExactFrozen(1, out string why), e3 = sim.ExactFrozen(3, out string why3);
        Check(e1 && e3,$"exact carry continues across save / load: every slot, warpers, mineral, statistics, hash = trunc(ticks x num / den) over the whole frozen period{why}{why3}");
        Check(sim.M(1).Wakes.Sum() == 0, "no wake after the load");

        // validation: tick, layout, damage
        long T2 = GameMain.gameTick;
        FreezeState.TryWrite(T2, out string p2);
        sim.F[2].entityCursor++;                               // factory 2: something built between save and load
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T2 + 1; MainManager.SetFactories(wf, idf, tf);
        Check(sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Measuring && FreezeState.LastRejectReasons.Contains("entities"),
            $"a factory whose entity count changed is not restored, it measures ({FreezeState.LastRejectReasons})");
        sim.F[2].entityCursor--;
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T2 + 6; MainManager.SetFactories(wf, idf, tf);
        Check(MainManager.Factories.All(f => f.Mode != FactoryMode.Frozen) && FreezeState.LastRead.StartsWith("no state file"), $"a load at another tick finds no file: everything measures ({FreezeState.LastRead})");
        FreezeState.IgnoreTick = true;
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T2 + 6; MainManager.SetFactories(wf, idf, tf);
        Check(sim.M(1).Mode == FactoryMode.Frozen && FreezeState.LastRead.Contains("IgnoreTick") && sim.M(1).ModeSince < T2,
            $"FreezeStateIgnoreTick (debug): the newest file of the galaxy is restored anyway ({FreezeState.LastRead})");
        FreezeState.IgnoreTick = false;
        var good = File.ReadAllBytes(p2);
        string[] cases = { "truncated", "garbage", "version", "seed", "record" };
        bool allIgnored = true; var msgs = new List<string>();
        foreach (string cse in cases)
        {
            byte[] bad = (byte[])good.Clone();
            if (cse == "truncated") bad = good.Take(good.Length / 2).ToArray();
            if (cse == "garbage") for (int i = 8; i < bad.Length; i++) bad[i] = (byte)(i * 37);
            if (cse == "version") bad[4] = 99;
            if (cse == "seed") bad[8] ^= 0x55;
            if (cse == "record") for (int i = 40; i < 72 && i < bad.Length; i++) bad[i] = 0xFF;   // one record damaged, structure intact
            File.WriteAllBytes(p2, bad);
            MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T2 + 1; MainManager.SetFactories(wf, idf, tf);
            if (MainManager.Factories.Any(f => f.Mode == FactoryMode.Frozen) || !FreezeState.LastRead.Contains("ignored")) allIgnored = false;
            msgs.Add(cse + ": " + FreezeState.LastRead.Split(':').Last().Trim());
        }
        Check(allIgnored, "truncated / garbage / other version / other galaxy / one damaged record (checksum): ignored with one line, everything measures (" + string.Join("; ", msgs) + ")");
        File.WriteAllBytes(p2, good);
        string over = Path.Combine(dir, "custom", "lab.pfz");
        FreezeState.StateFile = over;
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T2 + 1; MainManager.SetFactories(wf, idf, tf);
        sim.Run(5402);
        string w = FreezeManager.WriteStateNow();
        Check(File.Exists(over) && w.StartsWith("written"), $"FreezeStateFile override + WriteStateNow (FreezeRead savestate=1): {w}");
        DSPGame.IsMenuDemo = true; FreezeState.OnGameBegin(); bool demoSkipped = !FreezeState.LoadPending;
        DSPGame.IsMenuDemo = false; FreezeState.OnGameBegin(); bool realArmed = FreezeState.LoadPending; FreezeState.LoadPending = false;
        Check(demoSkipped && realArmed, "the title-screen demo galaxy does not try the state file (that was the 'other galaxy' line before the real load)");
        FreezeState.StateFile = ""; FreezeState.DirectoryOverride = null;
        try { Directory.Delete(dir, true); } catch { }
    }

    // lab preparation (2026-11-28): the state file with model G (pools: membership, carries, banks, blocked pools) and the prune rule
    static void StateFileG()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PlanetFreezeOfflineState", Guid.NewGuid().ToString("N"));
        FreezeState.DirectoryOverride = dir; FreezeState.StateFile = ""; FreezeState.IgnoreTick = false;
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.Model = FreezeModel.G; o.CatchUp = false;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(4, (i, s) => { s.F[i] = MakeFactory(i, 3101 + i, maxM: i == 2 ? 600 : 10000, veinCollector: i == 3); if (i == 3) s.P[i].Mineral = true; if (i == 2) { s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 360; } });
        SetLocal(sim.F[0].planet);
        sim.Run(5401 + 2345);
        long T = GameMain.gameTick;
        var m1 = sim.M(1); var m2 = sim.M(2);
        bool pooled = m1.Mode == FactoryMode.Frozen && m1.Core.PoolSlots != null && m2.Core?.PoolSlots != null;
        long bankBefore = m2.Core.PoolBank.Sum(), accBefore = m1.Core.PoolAcc.Sum();
        var b1 = CoreBytes(m1.Core); var b2 = CoreBytes(m2.Core);
        var pools1 = m1.Core.PoolSlots.Select(x => string.Join(",", x)).ToArray();
        FreezeState.TryWrite(T, out string path);
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T + 1;
        var wf = new PlanetFactory[4]; var idf = new PlanetFactory[4]; var tf = new long[4];
        MainManager.SetFactories(wf, idf, tf);
        var r1 = sim.M(1); var r2 = sim.M(2);
        bool same = r1.Mode == FactoryMode.Frozen && r2.Mode == FactoryMode.Frozen && CoreBytes(r1.Core).SequenceEqual(b1) && CoreBytes(r2.Core).SequenceEqual(b2)
                    && r1.Core.PoolAcc.Sum() == accBefore && r2.Core.PoolBank.Sum() == bankBefore;
        bool warm = r1.IsActive && r2.IsActive;
        r1.Core.BuildPools();
        bool samePools = r1.Core.PoolSlots.Select(x => string.Join(",", x)).SequenceEqual(pools1);
        Check(pooled && same && samePools && FreezeState.LastRestored == 3,
            $"model G across save / load: restored byte-identical incl. pool carries ({accBefore}) and banks ({bankBefore}), pool membership rebuilt the same ({FreezeState.LastRead})");
        sim.Run(1);
        Check(warm && !r1.IsActive && r1.Mode == FactoryMode.Frozen, "restored factories run one real tick first (power satisfaction of their stations: networkServes is not in the save), then the frozen replay");
        sim.Run(3000);
        Check(r1.Wakes.Sum() == 0 && r2.Wakes.Sum() == 0 && r1.Mode == FactoryMode.Frozen, "model G: no wake in 3000 ticks after the load");
        // prune: every save writes one file per seed and tick; the newest 20 (by write time) are kept
        for (int k = 0; k < 25; k++) { FreezeState.TryWrite(T + 100 + k, out _); System.Threading.Thread.Sleep(20); }
        FreezeState.TryWrite(T + 200, out _);
        var left = Directory.GetFiles(dir, "state-18684627-*.pfz").Select(Path.GetFileNameWithoutExtension).ToList();
        Check(left.Count == FreezeState.KeepFiles && left.Contains($"state-18684627-{T + 200}") && !left.Contains($"state-18684627-{T}") && !left.Contains($"state-18684627-{T + 100}"),
            $"prune: {left.Count} files kept (the newest {FreezeState.KeepFiles} by write time, per galaxy seed); the oldest are deleted");
        FreezeState.DirectoryOverride = null;
        try { Directory.Delete(dir, true); } catch { }
    }

    // lab E (2026-11-28): after a research-speed level-up 15 of 22 frozen factories were not restored, most without labs
    static void StateFileResearch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "PlanetFreezeOfflineState", Guid.NewGuid().ToString("N"));
        FreezeState.DirectoryOverride = dir; FreezeState.StateFile = ""; FreezeState.IgnoreTick = false;
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.Model = FreezeModel.G; o.CatchUp = false;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 3201 + i); if (i == 2) s.P[i].Hash = 0; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401 + 600);
        bool frozen = sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Mode == FactoryMode.Frozen && sim.M(2).Core.MeasuredHash == 0 && sim.M(1).Core.MeasuredHash > 0;
        long T = GameMain.gameTick;
        FreezeState.TryWrite(T, out _);
        int speed0 = GameMain.history.techSpeed;
        GameMain.history.techSpeed = speed0 + 1;          // a research-speed level-up between freeze and save / load
        MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T + 1;
        MainManager.SetFactories(new PlanetFactory[3], new PlanetFactory[3], new long[3]);
        bool noLabs = sim.M(2).Mode == FactoryMode.Frozen && sim.M(2).RestoredFromFile == 1;
        bool labs = sim.M(1).Mode == FactoryMode.Frozen || FreezeState.LastRejectReasons.Contains("research speed");
        GameMain.history.techSpeed = speed0;
        Check(frozen && noLabs && labs, $"research speed changed since the freeze: a factory without research is restored, one with speed-limited labs is not ({FreezeState.LastRead}; {FreezeState.LastRejectReasons})");
        FreezeState.DirectoryOverride = null;
        try { Directory.Delete(dir, true); } catch { }
    }

    static void Receivers()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.RegimeTicks = 1800;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(4, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 1501 + i);
            if (i >= 1) { var ps = s.F[i].powerSystem; ps.genCursor = 2; ps.genPool = new PowerGeneratorComponent[2]; ps.genPool[1].id = 1; ps.genPool[1].gamma = true; }
        });
        var sph = (DysonSphere)FormatterServices.GetUninitializedObject(typeof(DysonSphere));
        GameMain.data.dysonSpheres[0] = sph;
        sph.energyGenCurrentTick = 12000;     // requests 3 x 5000: response 0.8
        sim.Sphere = sph; sim.ReceiverReq = new long[] { 0, 5000, 5000, 5000 };
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        Check(sim.M(1).Mode == FactoryMode.Normal && sim.M(1).HasReceivers && sim.M(1).TicksMeasuring == 0, "FreezeRayReceivers off: receiver planets stay Normal");
        o.RayReceivers = true;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        sim.Run(5402);
        var m1 = sim.M(1); var m2 = sim.M(2); var m3 = sim.M(3);
        Check(m1.Mode == FactoryMode.Frozen && m1.Core.NumDysonReq == 5000L * m1.Core.Den && Math.Abs(m1.Core.AvgDysonCoef - 0.8) < 1e-6 && m1.Core.AvgDysonGen == 12000,
            $"FreezeRayReceivers on: frozen, averaged request {m1.Core.NumDysonReq / m1.Core.Den} a tick, sphere response {m1.Core.AvgDysonCoef} at generation {m1.Core.AvgDysonGen}");
        long r0 = sim.FrozenReqSum;
        sim.Run(1000);
        Check(sim.FrozenReqSum - r0 == 3 * 5000L * 1000 && Math.Abs(sph.energyRespCoef - 0.8) < 1e-6 && m1.Wakes.Sum() == 0,
            $"frozen: the three planets' averaged requests reach the sphere every tick at frame begin ({(sim.FrozenReqSum - r0) / 1000} a tick), so the response the receivers see stays 0.8");
        sph.energyGenCurrentTick = 12300;   // +2.5 %: inside the tolerance
        sim.Run(200);
        Check(m1.Mode == FactoryMode.Frozen, "sphere generation +2.5 %: no wake");
        sph.energyGenCurrentTick = 9000;    // response 0.6
        sim.Run(61);
        Check(m1.Wakes[(int)WakeReason.Dyson] == 1 && m1.LastWakes.Last().Note.Contains("response"), $"sphere response 0.8 -> 0.6: Dyson wake within 60 ticks ({m1.LastWakes.Last()})");
        sph.energyGenCurrentTick = 12000;
        sim.Run(5402 + 3600);
        GameMain.data.history.solarEnergyLossRate += 0.01f;
        sim.Run(2);
        Check(m2.Wakes[(int)WakeReason.Tech] >= 1 && m2.LastWakes.Last().Note.Contains("ray receiver"), $"receiver tech (solar energy loss) changed: wake ({m2.LastWakes.Last()})");
        // response pinned at 1 (plenty of energy): generation changes do not matter
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        sph.energyGenCurrentTick = 1_000_000;
        sim.Run(5402);
        Check(m3.Mode == FactoryMode.Frozen && Math.Abs(m3.Core.AvgDysonCoef - 1) < 1e-9, "frozen with response 1");
        int d0 = m3.Wakes.Sum();
        sph.energyGenCurrentTick = 2_000_000;
        sim.Run(200);
        Check(m3.Mode == FactoryMode.Frozen && m3.Wakes.Sum() == d0, $"response stays 1 while generation doubles: no wake ({m3.Mode}, wakes {W(m3)}, last {m3.LastWakes.LastOrDefault()})");
    }

    static void SharedSphere()
    {
        // two receiver planets on one sphere (requests 5000 + 6000, generation 9680: response 0.88); nothing records the
        // request per factory (EnergyReqCurrentTick stays 0): the fork computes it from the receivers
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(); o.RayReceivers = true; o.RegimeTicks = 100000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(3, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 1801 + i, ejector: i == 2);
            if (i >= 1) { var ps = s.F[i].powerSystem; ps.genCursor = 2; ps.genPool = new PowerGeneratorComponent[2]; ps.genPool[1].id = 1; ps.genPool[1].gamma = true; }
        });
        var sph = (DysonSphere)FormatterServices.GetUninitializedObject(typeof(DysonSphere));
        GameMain.data.dysonSpheres[0] = sph; sph.energyGenCurrentTick = 9680;
        sim.Sphere = sph; sim.ReceiverReq = new long[] { 0, 5000, 6000 };   // factory 2 has an ejector: stays Normal (always simulated)
        SetLocal(sim.F[0].planet);
        double minR = 1, maxR = 0;
        sim.EveryTick = s => { if (s.M(1).Mode == FactoryMode.Frozen) { double r = sph.energyRespCoef; minR = Math.Min(minR, r); maxR = Math.Max(maxR, r); } };
        sim.Run(5401 + 3000);
        var m1 = sim.M(1);
        Check(m1.Mode == FactoryMode.Frozen && m1.Core.NumDysonReq == 5000L * m1.Core.Den && sim.M(1).EnergyReqCurrentTick == 0 && Math.Abs(m1.Core.AvgDysonCoef - 0.88) < 1e-6
              && Math.Abs(minR - 0.88) < 1e-6 && Math.Abs(maxR - 0.88) < 1e-6 && m1.Wakes.Sum() == 0,
            $"two receiver planets on one sphere, one frozen: the frozen one's request (from its receivers, {m1.Core.NumDysonReq / m1.Core.Den} a tick) reaches the sphere every tick; response {minR:0.####}..{maxR:0.####} = the all-simulated 0.88; no wake");
    }

    static void ResearchSpeedMatrixLimited()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(3, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 1851 + i);
            if (i == 1) { var fs = s.F[i].factorySystem; fs.labCursor = 11; fs.labPool = new LabComponent[11]; for (int q = 1; q <= 10; q++) { fs.labPool[q].id = q; fs.labPool[q].researchMode = true; } }
        });
        GameMain.data.history.techSpeed = 1000;
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        GameMain.data.history.techSpeed += 1;
        sim.Run(2);
        Check(sim.M(1).MatrixLimited && sim.M(1).Mode == FactoryMode.Frozen && sim.M(2).Wakes[(int)WakeReason.Tech] == 1 && sim.M(2).LastWakes.Last().Note.Contains("speed-limited"),
            "research speed level-up: the matrix-limited factory stays frozen, the speed-limited one wakes");
    }

    static void CriticalHalf()
    {
        // large input A (2.6 a tick) and small critical input B (1 a tick): B's supply cut to 50 %
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.RegimeTicks = 400000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(2, (i, s) => s.F[i] = MakeFactory(i, 1901 + i));
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m = sim.M(1);
        sim.P[1].DeliverB = false;   // B now arrives at 0.5 a tick
        long bIn = 0;
        sim.EveryTick = s => { if (s.T % 20 == 7) { St(s.F[1]).storage[2].count += 10; bIn += 10; } };
        sim.Run(15000);
        long a0 = sim.Applied[1][0], b0 = sim.Applied[1][2], m0 = sim.Applied[1][1], p0 = Sim.Total(sim.Pool[1], Mx, 6), c0 = Sim.Total(sim.Pool[1], A, 13), bIn0 = bIn;
        sim.Run(20000);
        double fa = -(sim.Applied[1][0] - a0) / (2.6 * 20000), fb = -(sim.Applied[1][2] - b0) / (1.0 * 20000), fm = (sim.Applied[1][1] - m0) / (4.0 / 3 * 20000);
        double fp = (Sim.Total(sim.Pool[1], Mx, 6) - p0) / (4.0 / 3 * 20000), fc = (Sim.Total(sim.Pool[1], A, 13) - c0) / (2.6 * 20000);
        Check(m.Mode == FactoryMode.Frozen && Math.Abs(fb - 0.5) < 0.02 && Math.Abs(fa - 0.5) < 0.05 && Math.Abs(fm - 0.5) < 0.05 && Math.Abs(fp - 0.5) < 0.05 && Math.Abs(fc - 0.5) < 0.05,
            $"B supply 50 %: B taken {fb:0.###}, A taken {fa:0.###}, matrices out {fm:0.###}, matrix statistics {fp:0.###}, A consumption statistics {fc:0.###} of the measured rates");
    }

    static void CatchUp()
    {
        // output slot max 600, 4/3 a tick possible, ships take 320 every 300 ticks: pinned ~20 % of the measured ticks (beta);
        // then ships take 15 % more. A planet measured with beta = 0 (never full) does not exceed its rate.
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.RegimeTicks = 400000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(3, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 1951 + i, maxM: i == 1 ? 600 : 10000);
            s.P[i].TakeEvery = 300; s.P[i].TakeAmount = i == 1 ? 320 : 380;
        });
        SetLocal(sim.F[0].planet);
        sim.Run(14000);
        var m1 = sim.M(1); var m2 = sim.M(2);
        int sM = 1;
        double beta1 = m1.Core.Beta[sM], beta2 = m2.Core.Beta[sM], rate1 = (double)m1.Core.EffNum[sM] / m1.Core.Den, rate2 = (double)m2.Core.EffNum[sM] / m2.Core.Den;
        Check(m1.Mode == FactoryMode.Frozen && beta1 > 0.15 && m2.Mode == FactoryMode.Frozen && beta2 == 0, $"measured: factory 1 output full {beta1:P1} of the ticks at {rate1:0.###} a tick, factory 2 never full ({rate2:0.###} a tick)");
        sim.P[1].TakeAmount = 368; sim.P[2].TakeAmount = 437;   // +15 %
        sim.Run(10000);
        long a1 = sim.Applied[1][1], a2 = sim.Applied[2][1], ta = sim.T;
        sim.Run(30000);
        double out1 = (sim.Applied[1][1] - a1) / 30000.0, out2 = (sim.Applied[2][1] - a2) / 30000.0;
        Check(Math.Abs(out1 - 368.0 / 300) < 0.03 && out1 > rate1 * 1.1, $"beta {beta1:P0}: demand +15 % is followed ({out1:0.###} a tick, ships take {368.0 / 300:0.###}, measured {rate1:0.###})");
        Check(out2 <= rate2 + 0.005, $"beta 0: no catch-up beyond the measured rate ({out2:0.####} a tick, measured {rate2:0.####}) although ships would take {437.0 / 300:0.###}");
    }

    static string RunSignature(bool slow)
    {
        FreezeManager.SlowPath = slow;
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.RayReceivers = true; o.RegimeTicks = 400000; o.MaxTicks = 15000;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        var sim = World(7, (i, s) =>
        {
            s.F[i] = MakeFactory(i, 2001 + i, veinCollector: i == 3, ejector: i == 6, maxM: i == 4 ? 600 : 10000);
            if (i == 1) s.P[i].ConsB = 0;                       // a slot with no flow (inactive in the fast path)
            if (i == 2) s.P[i].Noise = true;
            if (i == 3) s.P[i].Mineral = true;
            if (i == 4) { s.P[i].TakeEvery = 300; s.P[i].TakeAmount = 320; }
            if (i == 5 || i == 6) { var ps = s.F[i].powerSystem; ps.genCursor = 2; ps.genPool = new PowerGeneratorComponent[2]; ps.genPool[1].id = 1; ps.genPool[1].gamma = true; }
            int sorters = 3; s.F[i].factorySystem.inserterCursor = sorters + 1; s.F[i].factorySystem.inserterPool = new InserterComponent[sorters + 1];
        });
        var sph = (DysonSphere)FormatterServices.GetUninitializedObject(typeof(DysonSphere));
        GameMain.data.dysonSpheres[0] = sph; sph.energyGenCurrentTick = 9000;
        sim.Sphere = sph; sim.ReceiverReq = new long[] { 0, 0, 0, 0, 0, 5000, 6000 };
        SetLocal(sim.F[0].planet);
        sim.Run(6000);
        sim.P[2].DeliverB = false;      // a critical input runs dry
        sim.P[4].TakeAmount = 368;      // demand +15 %: catch-up
        sim.Run(12000);
        sph.energyGenCurrentTick = 8000;
        St(sim.F[1]).storage[2].count = 0;   // an inactive slot changes (transport-like)
        sim.Run(18000);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 7; i++)
        {
            var st = St(sim.F[i]);
            sb.Append($"[{i} {sim.M(i).Mode} f{sim.M(i).Freezes} w{string.Join(",", sim.M(i).Wakes)}]");
            foreach (var x in st.storage) sb.Append($" {x.count}/{x.inc}");
            sb.Append($" warp {st.warperCount} hash {sim.HashFrozen[i]}");
            var pool = sim.Pool[i];
            for (int k = 1; k < pool.productCursor; k++) sb.Append($" {pool.productPool[k].itemId}:{pool.productPool[k].total[6]}/{pool.productPool[k].total[13]}");
            for (int k = 0; k < 6; k++) sb.Append($" p{k}:{pool.powerPool[k].total[6]}");
            sb.Append('\n');
        }
        sb.Append($"sphere requests {sim.FrozenReqSum}");
        FreezeManager.SlowPath = false;
        return sb.ToString();
    }

    static void FastSlowEqual()
    {
        string a = RunSignature(true), b = RunSignature(false);
        int frozen = a.Split('\n').Count(x => x.Contains("Frozen"));
        Check(a == b && frozen >= 3, $"FreezeSlowPath vs the optimised path over 36 000 ticks (steady, noisy, vein collector, pinned output with catch-up, starved critical input, receivers, ejector planet at N = 1, an inactive slot that changes): station storage, inc, warpers, statistics, power, hash and sphere requests identical ({frozen} factories frozen at the end)"
            + (a == b ? "" : "\n--- slow\n" + a + "\n--- fast\n" + b));
    }

    // ---------------------------------------------------------------- micro-benchmarks (mode "bench")
    public static int Bench()
    {
        PlanetFreeze.Log.Init(new BepInEx.Logging.ManualLogSource("PlanetFreeze"));
        FreezeManager.TechItemPoints = id => id > 0 ? new[] { 1, 1, 1, 1, 1, 1 } : null;
        FreezeManager.OverrideTechPoints(new[] { 1, 1, 1, 1, 1, 1 });
        SetupGame(1);
        var f = MakeFactory(0, 2101);
        // a white-planet-sized station set: 40 stations x 6 slots, 60 % of the slots with a flow
        var tr = f.transport;
        tr.stationPool = new StationComponent[41]; tr.stationCursor = 41;
        var ids = new List<int>(); var vein = new List<bool>(); var items = new List<int[]>(); var maxs = new List<int[]>();
        for (int sid = 1; sid <= 40; sid++)
        {
            var st = (StationComponent)FormatterServices.GetUninitializedObject(typeof(StationComponent));
            st.id = sid; st.storage = new StationStore[6]; st.warperCount = 50; st.warperMaxCount = 1000;
            var it = new int[6]; var mx = new int[6];
            for (int k = 0; k < 6; k++) { it[k] = 1101 + (sid * 6 + k) % 30; mx[k] = 10000; st.storage[k] = new StationStore { itemId = it[k], count = 5000, max = 10000 }; }
            tr.stationPool[sid] = st; ids.Add(sid); vein.Add(false); items.Add(it); maxs.Add(mx);
        }
        var layout = SlotLayout.Build(ids, vein, items, maxs);
        var core = new FreezeCore(layout, O());
        var rnd = new Random(3);
        for (int w = 0; w < 3; w++)
        {
            var win = new WindowRecord(layout);
            for (int s = 0; s < layout.SlotCount; s++) { win.Count[s] = s % 5 < 3 ? (s % 2 == 0 ? 1800 * 3 : -1800 * 2) : 0; win.Sample(s, 5000); }
            win.Power[4] = 1000 * 1800; win.Power[1] = 5_000_000L * 1800;
            win.EnsureStat(61);
            for (int i = 1; i < 61; i++) { win.Prod[i] = i % 3 == 0 ? 1800 * i : 0; win.Cons[i] = i % 4 == 0 ? 900 * i : 0; }
            win.Close(layout);
            core.Recent.Add(win);
        }
        var statItems = new int[61]; for (int i = 1; i < 61; i++) statItems[i] = 1100 + i;
        core.Freeze(statItems);
        MainManager.Init();
        var wf = new PlanetFactory[1]; var idf = new PlanetFactory[1]; var tf = new long[1];
        FreezeManager.Configure(FreezeMode.Off, "", O());
        MainManager.SetFactories(wf, idf, tf);
        var m = MainManager.Factories[0];
        m.Core = core; m.Mode = FactoryMode.Frozen;
        var stat = GameMain.data.statistics.production.factoryStatPool[0];
        const int T = 20000;
        double Time(Action a) { a(); var sw = System.Diagnostics.Stopwatch.StartNew(); for (int t = 0; t < T; t++) a(); return sw.Elapsed.TotalMilliseconds * 1000 / T; }
        FreezeManager.SlowPath = true; double eSlow = Time(() => m.FrozenEnd()); double pSlow = Time(() => m.FrozenPrepareStats(stat));
        FreezeManager.SlowPath = false; double eFast = Time(() => m.FrozenEnd()); double pFast = Time(() => m.FrozenPrepareStats(stat));
        Console.WriteLine($"FrozenEnd, 40 stations x 6 slots (60 % with a flow): {eSlow:0.0} -> {eFast:0.0} us a call");
        Console.WriteLine($"FrozenPrepareStats, 60 items (25 with an average): {pSlow:0.00} -> {pFast:0.00} us a call");
        // station snapshots of a Normal factory at N = 1 (always simulated)
        m.Mode = FactoryMode.Normal; m.Core = null; m.IsActive = true;
        Action snap = () => { m.StationBeforeTick(); m.StationBeforeTransport(); m.StationAfterTransport(); m.StationAfterTick(); };
        FreezeManager.SlowPath = true; double sSlow = Time(snap);
        FreezeManager.SlowPath = false; double sFast = Time(snap);
        Console.WriteLine($"station snapshots of a Normal N = 1 factory (4 passes, 40 stations): {sSlow:0.0} -> {sFast:0.00} us a tick");
        // the transport batch reset at task 1700 (ThreadManager_Patch.BeforeTransport): 63 factories, 40 working, 24 threads
        var ctx = new BatchTaskContext();
        ctx.Init(64, 24);
        var rw = new Random(5);
        double bt = Time(() => { ctx.ResetFrame(40, 24); for (int j = 0; j < 63; j++) ctx.batchValues[j] = rw.Next(1, 100000); ctx.SortValues(); });
        Console.WriteLine($"transport batch reset + fill + sort (63 factories): {bt:0.0} us a tick (not cached: the weights are the game's own per tick)");
        return 0;
    }

    static void ModelVariants()
    {
        // output slot 1 full this tick (count = max) with an empty bank; input slot 2 (B) starved (bank at its cap)
        FreezeCore Make(FreezeModel m)
        {
            var c0 = Rated(new[] { A, Mx, B }, new long[] { -60000, 40000, -5000 }, new[] { 10000, 10000, 10000 }, 0);
            c0.Opt.Model = m; c0.Opt.CatchUp = false;
            return c0;
        }
        var a = Make(FreezeModel.A); a.ComputeThrottle(new long[] { 5000, 10000, 3000 });
        var b = Make(FreezeModel.B); b.ComputeThrottle(new long[] { 5000, 10000, 3000 });
        Check(F(a, 1) == 0 && a.CurB == 1 && F(a, 0) == 0 && F(b, 1) == 1 && b.CurB == 0 && F(b, 0) == 1,
            "model A: an output full this tick is blocked at once (b 1, inputs stop); model B: the bank absorbs it (b 0)");
        var b2 = Make(FreezeModel.B); b2.Bank[2] = -b2.Cap[2]; b2.ComputeThrottle(new long[] { 5000, 100, 0 });
        var e = Make(FreezeModel.E); e.Bank[2] = -e.Cap[2]; e.ComputeThrottle(new long[] { 5000, 100, 0 });
        double sB = 5000.0 / 65000;
        Check(Math.Abs(b2.CurS - sB) < 1e-9 && Math.Abs(F(b2, 0) - (1 - sB)) < 1e-3 && Math.Abs(F(b2, 1) - (1 - sB)) < 1e-3 && F(b2, 2) == 0
              && e.CurS == 0 && F(e, 0) == 1 && F(e, 1) == 1 && F(e, 2) == 0 && e.StatFactor == FreezeCore.Q && b2.ThrottleCause().Contains("item 1102"),
            $"model B: starved B (5000 of 65000 input) scales the rest by {1 - sB:0.###} ({b2.ThrottleCause()}); model E: no throttle, the starved slot alone stops");
        // model D: B was empty 30 % of the measured ticks (it is often empty: never limits); a variant where it never was empty
        FreezeCore MakeD(double emptyShare, long maxRun)
        {
            var l = SlotLayout.Build(new List<int> { 1 }, new List<bool> { false }, new List<int[]> { new[] { A, Mx, B } }, new List<int[]> { new[] { 10000, 10000, 10000 } });
            var o = O(); o.WindowTicks = 3600; o.Model = FreezeModel.D; o.CatchUp = false;
            var core = new FreezeCore(l, o);
            for (int k = 0; k < 3; k++)
            {
                var w = new WindowRecord(l);
                w.Count[0] = -60000; w.Count[1] = 40000; w.Count[2] = -5000;
                for (int s = 0; s < 3; s++) w.Sample(s, 5000);
                w.EmptyTicks[2] = (long)(emptyShare * 3600); w.MaxEmptyRun[2] = maxRun;
                w.Close(l); core.Recent.Add(w);
            }
            core.Freeze(new int[1]);
            int ib = core.ItemIndexOf[B]; core.TakenE[ib] = 0; core.WantE[ib] = 1; core.Bank[2] = -10;
            return core;
        }
        var dOften = MakeD(0.3, 2000);
        for (int t = 0; t < 2500; t++) dOften.ComputeThrottle(new long[] { 5000, 100, 0 });
        var dRare = MakeD(0.0, 0);
        dRare.ComputeThrottle(new long[] { 5000, 100, 0 });
        bool rareLimits = dRare.CurS == 1 && F(dRare, 0) == 0;
        var dRun = MakeD(0.01, 500);
        dRun.ComputeThrottle(new long[] { 5000, 100, 0 }); bool early = dRun.CurS == 0;
        for (int t = 0; t < 500; t++) dRun.ComputeThrottle(new long[] { 5000, 100, 0 });
        Check(dOften.CurS == 0 && F(dOften, 0) == 1 && rareLimits && early && dRun.CurS == 1 && dRun.ThrottleCause().Contains("item 1102"),
            "model D: an input often empty while measured (30 %) never limits; one never empty limits when it runs dry; one empty at most 500 ticks limits only after 500 ticks empty");
    }

    static void ShadowMode()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        var o = O(400000); o.RegimeTicks = 400000; o.CatchUp = false;
        FreezeManager.Configure(FreezeMode.Auto, "", o);
        FreezeManager.InitShadow(true, "A,B,C,D,E");
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 2201 + i, veinCollector: i == 1); if (i == 1) s.P[i].Mineral = true; });
        SetLocal(sim.F[0].planet);
        bool alwaysActive = true;
        sim.EveryTick = s => { for (int i = 1; i < 3; i++) if (s.M(i).Mode == FactoryMode.Shadow && !s.M(i).IsActive) alwaysActive = false; };
        sim.Run(5401);
        var m1 = sim.M(1); var m2 = sim.M(2);
        Check(m1.Mode == FactoryMode.Shadow && m2.Mode == FactoryMode.Shadow && m1.Shadows.Length == 5, "shadow: the factories that would freeze are in mode Shadow with 5 model variants");
        sim.Run(3000);
        sim.P[2].DeliverB = false;   // factory 2: input B runs dry; the synthetic real factory keeps using A and making matrices
        sim.Run(15000);
        Check(alwaysActive && sim.WorkCount == 3, "shadow factories stay in the working array every tick (simulated for real)");
        string rep = FreezeManager.ShadowReport();
        var aB = m1.ShadowAccs['B'];
        double Fl(ShadowAcc acc, int id) { acc.ModelFlow.TryGetValue(id, out double mv); acc.RealFlow.TryGetValue(id, out double rv); return rv != 0 ? mv / rv : 0; }
        double Pr(ShadowAcc acc, int id) { acc.ModelProd.TryGetValue(id, out double mv); acc.RealProd.TryGetValue(id, out double rv); return rv != 0 ? mv / rv : 0; }
        Check(Math.Abs(Fl(aB, A) - 1) < 0.02 && Math.Abs(Fl(aB, Mx) - 1) < 0.02 && Math.Abs(Pr(aB, Mx) - 1) < 0.02 && Math.Abs(aB.ModelHash / aB.RealHash - 1) < 0.02 && aB.LevelMax < 1500,
            $"steady planet, variant B: station flow A {Fl(aB, A):0.###}, matrix {Fl(aB, Mx):0.###}, matrix statistics {Pr(aB, Mx):0.###}, hash {aB.ModelHash / aB.RealHash:0.###}, level difference max {aB.LevelMax} (incl. the vein collector's mineral)");
        var c2 = m2.ShadowAccs['C']; var e2 = m2.ShadowAccs['E'];
        Check(Fl(c2, A) < 0.8 && Math.Abs(Fl(e2, A) - 1) < 0.03 && rep.Contains("== variant C") && rep.Contains("2203") && rep.Contains("worst"),
            $"B runs dry on planet 2203: variant C stops A (station flow {Fl(c2, A):0.###} of the real), variant E keeps it ({Fl(e2, A):0.###}); the report names the planet: {rep.Split('\n').FirstOrDefault(x => x.Contains("worst") && x.Contains("2203"))?.Trim()}");
        Console.WriteLine("        " + rep.Replace("\n", "\n        "));
        FreezeManager.ShadowReset();
        Check(m1.ShadowAccs.Values.All(x => x.Ticks == 0 && x.RealFlow.Count == 0), "shadowreset clears the accumulators");
        FreezeManager.InitShadow(false, null);
    }

    static string W(FactoryManager m) => string.Join(" ", Enum.GetValues(typeof(WakeReason)).Cast<WakeReason>().Where(r => m.Wakes[(int)r] > 0).Select(r => r + "=" + m.Wakes[(int)r]));

    static void TechConfigOff()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(3, (i, s) => { s.F[i] = MakeFactory(i, 301 + i); if (i == 2) s.P[i].Hash = 0; });
        SetLocal(sim.F[0].planet);
        sim.Run(5401);
        var m1 = sim.M(1); var m2 = sim.M(2);
        Check(m1.Mode == FactoryMode.Frozen && m2.Mode == FactoryMode.Frozen && m1.Core.MeasuredHash > 0 && m2.Core.MeasuredHash == 0, "researching factory and a non-researching one frozen");
        SetTech(2);
        sim.Run(1);
        Check(m1.Wakes[(int)WakeReason.Tech] == 1 && m1.Mode == FactoryMode.Measuring && m2.Mode == FactoryMode.Frozen, "current tech changed: the factory with research hash wakes, the other stays frozen");
        Check(m1.LastWakes.Count == 1 && m1.LastWakes[0].Reason == WakeReason.Tech && m1.LastWakes[0].Note.Contains("current tech 1 -> 2"), $"wake detail: {m1.LastWakes[0]}");
        typeof(FreezeManager).GetMethod("OnTechUnlock", All).Invoke(null, null);
        sim.Run(1);
        Check(m2.Mode == FactoryMode.Frozen && m2.Wakes[(int)WakeReason.Tech] == 0, "a tech level-up / unlock (NotifyTechUnlock) that changes nothing the factory reads wakes nobody");
        GameMain.data.history.techSpeed += 1;
        sim.Run(1);
        Check(m2.Mode == FactoryMode.Frozen, "research speed changed: the frozen factory without research hash stays frozen");
        GameMain.data.history.inserterStackInput += 1;
        sim.Run(1);
        Check(m2.Wakes[(int)WakeReason.Tech] == 1 && m2.Mode == FactoryMode.Measuring && m2.LastWakes.Last().Note.Contains("sorter"),
            $"sorter stack changed: every frozen factory wakes ({m2.LastWakes.Last()})");
        sim.Run(5401);
        Check(m1.Mode == FactoryMode.Frozen && m2.Mode == FactoryMode.Frozen, "both frozen");
        GameMain.data.history.techSpeed += 1;
        sim.Run(1);
        Check(m1.Wakes[(int)WakeReason.Tech] == 2 && m1.Mode == FactoryMode.Measuring && m2.Mode == FactoryMode.Frozen && m1.LastWakes.Last().Note.Contains("research speed"),
            "research speed changed: the researching factory wakes, the other stays frozen");
        sim.Run(5401);
        Check(m1.Mode == FactoryMode.Frozen && m2.Mode == FactoryMode.Frozen, "both frozen again");
        string opt = FreezeManager.SetOption("FreezeRelTol", 0.04);
        sim.Run(1);
        Check(m1.Wakes[(int)WakeReason.Config] == 1 && m2.Wakes[(int)WakeReason.Config] == 1 && m1.Mode == FactoryMode.Measuring && Math.Abs(FreezeManager.Options.RelTol - 0.04) < 1e-12 && m1.Core.Opt.RelTol == 0.04,
            $"SetOption at run time: frozen factories wake (Config) and measure with the new option ({opt})");
        bool threw = false;
        try { FreezeManager.SetOption("Nonsense", 1); } catch (ArgumentException) { threw = true; }
        try { FreezeManager.SetMode("Sometimes"); threw &= false; } catch (ArgumentException) { }
        Check(threw, "unknown option / mode is refused");
        sim.Run(5401);
        FreezeManager.SetPlanets("303, 999");
        FreezeManager.SetMode("listed");
        sim.Run(1);
        Check(FreezeManager.Mode == FreezeMode.Listed && FreezeManager.PlanetsText == "303,999" && m1.Mode == FactoryMode.Normal && m1.Wakes[(int)WakeReason.Config] == 2 && m2.Mode == FactoryMode.Measuring,
            $"SetMode Listed + SetPlanets: the unlisted frozen factory goes Normal, the listed one re-measures ({m1.Mode}, {m2.Mode})");
        sim.Run(5401);
        Check(m2.Mode == FactoryMode.Frozen && m1.Mode == FactoryMode.Normal, "listed factory freezes again, unlisted stays Normal");
        FreezeManager.SetMode("Off");
        sim.Run(1);
        Check(Enumerable.Range(0, 3).All(i => sim.M(i).Mode == FactoryMode.Normal && sim.M(i).IsActive) && !MainManager.AnyIdle && m2.Wakes[(int)WakeReason.Config] == 3,
            "SetMode Off: every factory Normal and working (N = 1), the frozen one counted a Config wake");
        MainManager.Init();
        sim.Run(1);
        Check(MainManager.Factories.Count == 3 && MainManager.Factories.All(f => f.Mode == FactoryMode.Normal && f.Freezes == 0), "MainManager.Init (game start / N changed) drops every freeze state");
    }

    static void PeriodMix()
    {
        MainManager.UpdatePeriod = 3; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Auto, "", O());
        var sim = World(3, (i, s) => s.F[i] = MakeFactory(i, 401 + i, ejector: i == 2));
        SetLocal(sim.F[0].planet);
        bool measuringEvery = true, normalPeriod = true, divisor = true, everyTick = true;
        sim.EveryTick = s =>
        {
            var m1 = s.M(1); var m2 = s.M(2);
            if (m1.Mode == FactoryMode.Measuring && (!m1.IsActive || m1.IsNextIdle)) measuringEvery = false;
            bool w = (2 + s.T) % 3 == 0;
            if (m2.IsActive != w || m2.IsNextIdle != w) normalPeriod = false;
            int d1 = FreezeManager.StatDivisor(1);
            if (m1.Mode == FactoryMode.Measuring && d1 != 1 || m1.Mode == FactoryMode.Frozen && d1 != 0) divisor = false;
            if (FreezeManager.StatDivisor(2) != 3 || FreezeManager.StatDivisor(0) != 1) divisor = false;
            if (MainManager.IsEveryTick(1) != (m1.Mode == FactoryMode.Measuring) || MainManager.IsEveryTick(2) || !MainManager.IsEveryTick(0)) everyTick = false;
        };
        sim.Run(5401);
        Check(sim.M(1).Mode == FactoryMode.Frozen && sim.M(1).ModeSince == T0 + 5400, $"N = 3: the measuring factory runs every tick and freezes after 5400 ticks (no N x slow cold start)");
        sim.Run(3000);
        Check(measuringEvery, "N = 3: Measuring factory simulated every tick, never 'next idle'");
        Check(normalPeriod, "N = 3: the Normal factory (ejector) keeps upstream's (index + tick) % 3 schedule");
        Check(divisor, "StatDivisor with N = 3: Normal 3, focus 1, Measuring 1, Frozen 0");
        Check(everyTick, "IsEveryTick: focus and Measuring yes (real-time corrections), Normal remote no");
        Check(sim.ExactFrozen(1, out string why), $"N = 3: frozen factory moves exactly the carried average{why}");
    }

    static void Listed()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        FreezeManager.Configure(FreezeMode.Listed, "502", O());
        var sim = World(3, (i, s) => s.F[i] = MakeFactory(i, 501 + i, ejector: false));
        sim.Run(5401);
        Check(sim.M(0).Mode == FactoryMode.Normal && sim.M(2).Mode == FactoryMode.Normal && sim.M(1).Mode == FactoryMode.Frozen && sim.M(0).TicksMeasuring == 0,
            "Listed \"502\": only that planet measures and freezes");
        FreezeManager.Configure(FreezeMode.Listed, "503", O());
        var simE = World(4, (i, s) => s.F[i] = MakeFactory(i, 601 + i, ejector: i == 2));
        FreezeManager.Configure(FreezeMode.Listed, "603", O());
        simE.Run(200);
        Check(simE.M(2).Mode == FactoryMode.Normal && simE.M(2).TicksMeasuring == 0, "Listed: a listed planet with an EM-rail ejector stays Normal anyway");
    }

    // ================================================================== 2b. Off = upstream

    // ================================================================== 1.2.0 FreezeLaunchers

    /// <summary>A sphere with a swarm of two orbits (radius 25000 / 30000), one layer and one auto node (a rocket target).</summary>
    static DysonSphere LaunchSphere()
    {
        var sph = (DysonSphere)FormatterServices.GetUninitializedObject(typeof(DysonSphere));
        var sw = (DysonSwarm)FormatterServices.GetUninitializedObject(typeof(DysonSwarm));
        sph.swarm = sw; sw.dysonSphere = sph;
        sw.orbits = new SailOrbit[32]; sw.orbitCursor = 3;
        for (int o = 1; o <= 2; o++) sw.orbits[o] = new SailOrbit { id = o, enabled = true, radius = 20000 + 5000 * o, up = new UnityEngine.Vector3(0, 1, 0) };
        sph.autoNodes = new DysonNode[8];
        sph.autoNodes[0] = (DysonNode)FormatterServices.GetUninitializedObject(typeof(DysonNode));
        sph.autoNodeCount = 1;
        var layer = (DysonSphereLayer)FormatterServices.GetUninitializedObject(typeof(DysonSphereLayer));
        layer.id = 1; layer.nodeCursor = 5; layer.frameCursor = 3; layer.shellCursor = 2; layer.orbitRadius = 30000;
        sph.layersIdBased = new DysonSphereLayer[11]; sph.layersIdBased[1] = layer;
        GameMain.data.dysonSpheres[0] = sph;
        return sph;
    }

    static void SetTarget(DysonSphere sph, bool on)
    {
        sph.autoNodes[0] = on ? (DysonNode)FormatterServices.GetUninitializedObject(typeof(DysonNode)) : null;
        sph.autoNodeCount = on ? 1 : 0;
    }

    /// <summary>
    /// Factory 1 has an EM-rail ejector and a silo: a sail to orbit 1 every <paramref name="div1"/>[0] ticks, to orbit 2 every
    /// 3 ticks, a rocket every 10 ticks while the sphere has a target (what the transpilers report through LaunchHooks).
    /// </summary>
    static Sim LaunchWorld(int planetBase, DysonSphere sph, int[] div1)
    {
        var sim = World(3, (i, s) =>
        {
            s.F[i] = MakeFactory(i, planetBase + i, ejector: i == 1);
            if (i == 1)
            {
                var fs = s.F[i].factorySystem;
                fs.ejectorPool[1].orbitId = 1;
                fs.siloCursor = 2; fs.siloPool = new SiloComponent[2]; fs.siloPool[1].id = 1;
                var node = (DysonNode)FormatterServices.GetUninitializedObject(typeof(DysonNode));
                s.P[i].Launch = (f, t) =>
                {
                    if (t % div1[0] == 0) LaunchHooks.OnEjectorFired(f.planetId, default(UnityEngine.Vector3), 1, 1);
                    if (t % 3 == 0) LaunchHooks.OnEjectorFired(f.planetId, default(UnityEngine.Vector3), 0, 2);   // auto orbit: setting 0, flies to orbit 2
                    if (t % 10 == 0 && FactoryManager.HasRocketTarget(sph)) LaunchHooks.OnSiloFired(f.planetId, default(UnityEngine.Vector3), node);
                };
            }
        });
        GameMain.data.dysonSpheres[0] = sph;   // World made a new GameData
        SetLocal(sim.F[0].planet);
        return sim;
    }

    static void Launchers()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        LaunchHooks.EjectorHooked = true; LaunchHooks.SiloHooked = true; LaunchHooks.ReplayBroken = null;
        var sails = new long[64]; long rockets = 0;
        LaunchHooks.SailSink = (m, sw, o, n) => { if (m.Index == 1) sails[o] += n; };
        LaunchHooks.RocketSink = (m, sp, n) => { if (m.Index == 1) rockets += n; };
        try
        {
            var o = O(1_000_000); o.Model = FreezeModel.H; o.CatchUp = false; o.RegimeTicks = 1800;
            FreezeManager.Configure(FreezeMode.Auto, "", o);
            var sph = LaunchSphere();
            var div1 = new[] { 2 };
            var sim = LaunchWorld(1901, sph, div1);
            sim.OnFreezeStart = (s, i) => { if (i == 1) { Array.Clear(sails, 0, sails.Length); rockets = 0; } };
            sim.Run(5401);
            var m1 = sim.M(1);
            Check(m1.Mode == FactoryMode.Normal && m1.TicksMeasuring == 0 && m1.NotCandidateReason == "EM-rail ejector / vertical launching silo" && sim.M(2).Mode == FactoryMode.Frozen
                  && sails.Sum() == 0 && rockets == 0,
                $"FreezeLaunchers off: the ejector / silo planet stays Normal as before ({m1.NotCandidateReason}), nothing replayed; the plain planet freezes");

            o.Launchers = true;
            FreezeManager.Configure(FreezeMode.Auto, "", o);
            sim.Run(5402);
            var c = m1.Core;
            bool frozen = m1.Mode == FactoryMode.Frozen && c.HasLaunches;
            Check(frozen && m1.HasEjectors && m1.HasSilos && c.SailsPerMinute(1) == 1800 && c.SailsPerMinute(2) == 1200 && c.RocketsPerMinute == 360 && c.NumSails.Where((v, k) => k != 1 && k != 2).All(v => v == 0),
                $"FreezeLaunchers on: frozen; measured launches = what the hooks reported: {c.LaunchText()} (expected orbit 1 1800, orbit 2 1200 by the orbit flown to, rockets 360)");
            var diag = FreezeManager.GetDiagnostics().First(d => d.FactoryIndex == 1);
            Check(diag.HasEjectors && diag.HasSilos && diag.Launches.Contains("orbit 1 1800") && FreezeManager.OptionsText().Contains("Launchers=True"),
                $"diagnostics (FreezeRead): {diag.Launches}; options text has Launchers=True");

            sim.Run(3600);
            long mt = sim.FrozenTicks[1];
            bool exact = Enumerable.Range(1, 2).All(k => sails[k] == Trunc(mt, c.NumSails[k], c.Den)) && rockets == Trunc(mt, c.NumRockets, c.Den);
            double s1 = sails[1] * 3600.0 / mt, s2 = sails[2] * 3600.0 / mt, rk = rockets * 3600.0 / mt;
            Check(exact && Math.Abs(s1 / 1800 - 1) < 0.01 && Math.Abs(s2 / 1200 - 1) < 0.01 && Math.Abs(rk / 360 - 1) < 0.01 && m1.Wakes.Sum() == 0 && m1.SailsReplayed == sails.Sum() && m1.RocketsReplayed == rockets,
                $"frozen replay over {mt} ticks: sails orbit 1 {s1:0.#}/min, orbit 2 {s2:0.#}/min, rockets (structure points) {rk:0.#}/min = the measured windows (exact carry: trunc(ticks x num / den)); no wake");

            // save / load: the frozen launcher is restored and its carry continues exactly
            string dir = Path.Combine(Path.GetTempPath(), "PlanetFreezeOfflineState", Guid.NewGuid().ToString("N"));
            FreezeState.DirectoryOverride = dir; FreezeState.StateFile = ""; FreezeState.IgnoreTick = false;
            long T = GameMain.gameTick;
            var before = CoreBytes(m1.Core);
            FreezeState.TryWrite(T, out string path);
            var wf = new PlanetFactory[3]; var idf = new PlanetFactory[3]; var tf = new long[3];
            MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T + 1; MainManager.SetFactories(wf, idf, tf);
            var r1 = sim.M(1);
            bool restored = r1.Mode == FactoryMode.Frozen && r1.RestoredFromFile == 1 && CoreBytes(r1.Core).SequenceEqual(before);
            sim.Run(2000);
            c = r1.Core; mt = sim.FrozenTicks[1];
            exact = Enumerable.Range(1, 2).All(k => sails[k] == Trunc(mt, c.NumSails[k], c.Den)) && rockets == Trunc(mt, c.NumRockets, c.Den);
            Check(restored && exact && r1.Wakes.Sum() == 0, $"save / load: the frozen launcher is restored byte-identical and its launches continue exactly across the load ({FreezeState.LastRead})");
            // a load whose swarm differs from the freeze is not restored
            T = GameMain.gameTick;
            FreezeState.TryWrite(T, out _);
            sph.swarm.orbits[1].radius += 500;
            MainManager.Init(); FreezeState.OnGameBegin(); GameMain.gameTick = T + 1; MainManager.SetFactories(wf, idf, tf);
            Check(sim.M(1).Mode == FactoryMode.Measuring && FreezeState.LastRejectReasons.Contains("swarm orbits"), $"a load with other swarm orbits than at the freeze: not restored, it measures ({FreezeState.LastRejectReasons})");
            sph.swarm.orbits[1].radius -= 500;
            FreezeState.DirectoryOverride = null;
            try { Directory.Delete(dir, true); } catch { }

            // nothing to build: no rocket target -> the rockets wait, the sails go on, the factory wakes after 60 ticks
            m1 = sim.M(1);
            sim.Run(5402);
            Check(m1.Mode == FactoryMode.Frozen && m1.Core.NumRockets > 0, "measured again and frozen after the load");
            long rk0 = rockets, sl0 = sails[1];
            SetTarget(sph, false);
            long tOff = sim.T;
            long wakeAt = -1;
            sim.EveryTick = s => { if (wakeAt < 0 && s.M(1).Mode != FactoryMode.Frozen) wakeAt = s.T; };
            sim.Run(70);
            Check(rockets == rk0 && sails[1] > sl0 && m1.Wakes[(int)WakeReason.Dyson] == 1 && wakeAt - tOff <= FreezeCore.NoTargetWakeTicks + 1 && m1.LastWakes.Last().Note.Contains("nothing to build"),
                $"the sphere has nothing to build: no structure point replayed, sails go on, Dyson wake after {wakeAt - tOff} ticks ({m1.LastWakes.Last()})");
            // the silos idle while measured: frozen with sails only; a target appearing wakes it
            sim.EveryTick = null;
            sim.Run(5402);
            bool idleFrozen = m1.Mode == FactoryMode.Frozen && m1.Core.NumRockets == 0 && m1.Core.NumSails != null;
            rk0 = rockets;
            sim.Run(300);
            bool noRockets = rockets == rk0 && m1.Mode == FactoryMode.Frozen;
            SetTarget(sph, true);
            int d0 = m1.Wakes[(int)WakeReason.Dyson];
            sim.Run(61);
            Check(idleFrozen && noRockets && m1.Wakes[(int)WakeReason.Dyson] == d0 + 1 && m1.LastWakes.Last().Note.Contains("something to build"),
                $"silos idle while measured: frozen with sails only, no rockets replayed; the sphere gets something to build: wake within 60 ticks ({m1.LastWakes.Last()})");

            // swarm orbit edited / layer added / ejector orbit setting changed: wake within 60 ticks
            sim.Run(5402);
            bool f1 = m1.Mode == FactoryMode.Frozen;
            sph.swarm.orbits[2].radius += 1000;
            d0 = m1.Wakes[(int)WakeReason.Dyson];
            sim.Run(61);
            Check(f1 && m1.Wakes[(int)WakeReason.Dyson] == d0 + 1 && m1.LastWakes.Last().Note.Contains("swarm orbits"), $"swarm orbit edited: Dyson wake within 60 ticks ({m1.LastWakes.Last()})");
            sim.Run(5402);
            f1 = m1.Mode == FactoryMode.Frozen;
            sph.layersIdBased[1].nodeCursor++;
            d0 = m1.Wakes[(int)WakeReason.Dyson];
            sim.Run(61);
            Check(f1 && m1.Wakes[(int)WakeReason.Dyson] == d0 + 1 && m1.LastWakes.Last().Note.Contains("sphere layers"), $"sphere layer edited (node added): Dyson wake within 60 ticks ({m1.LastWakes.Last()})");
            sim.Run(5402);
            f1 = m1.Mode == FactoryMode.Frozen;
            sim.F[1].factorySystem.ejectorPool[1].orbitId = 2;
            int l0 = m1.Wakes[(int)WakeReason.Layout];
            sim.Run(61);
            Check(f1 && m1.Wakes[(int)WakeReason.Layout] == l0 + 1 && m1.LastWakes.Last().Note.Contains("ejector orbit"), $"an ejector's orbit setting changed (no entity / station change): Layout wake within 60 ticks ({m1.LastWakes.Last()})");
            // an orbit removed while frozen: no sail goes to it, wake at once
            sim.Run(5402);
            f1 = m1.Mode == FactoryMode.Frozen;
            long s2b = sails[2];
            sph.swarm.orbits[2].id = 0;
            d0 = m1.Wakes[(int)WakeReason.Dyson];
            sim.Run(4);   // a sail to orbit 2 is due every 3 ticks; the wake applies at the next tick start
            Check(f1 && sails[2] == s2b && m1.Wakes[(int)WakeReason.Dyson] == d0 + 1 && (m1.LastWakes.Last().Note.Contains("orbit 2 gone") || m1.LastWakes.Last().Note.Contains("swarm orbits")), $"orbit 2 removed: no sail replayed to it, wake at the tick after the next sail was due ({m1.LastWakes.Last()})");
            sph.swarm.orbits[2].id = 2;

            // launches reported while not measuring are not counted; switching the option off wakes it to Normal
            sim.Run(5402);
            o.Launchers = false;
            FreezeManager.Configure(FreezeMode.Auto, "", o);
            sim.Run(2);
            Check(m1.Mode == FactoryMode.Normal && m1.TicksFrozen > 0 && m1.NotCandidateReason == "EM-rail ejector / vertical launching silo", $"FreezeLaunchers switched off: the launcher planet goes back to Normal at once ({m1.LastWakes.Last()}; {m1.NotCandidateReason})");
        }
        finally { LaunchHooks.SailSink = null; LaunchHooks.RocketSink = null; FreezeState.DirectoryOverride = null; }
    }

    /// <summary>Launches count in the stability test like an item flow: a sail rate that changes from window to window does not freeze.</summary>
    static void LaunchersUnstable()
    {
        MainManager.UpdatePeriod = 1; MainManager.FocusLocalFactory = true;
        LaunchHooks.EjectorHooked = true; LaunchHooks.SiloHooked = true; LaunchHooks.ReplayBroken = null;
        LaunchHooks.SailSink = (m, sw, o, n) => { }; LaunchHooks.RocketSink = (m, sp, n) => { };
        try
        {
            var o = O(1_000_000); o.Model = FreezeModel.H; o.CatchUp = false; o.RegimeTicks = 1800; o.Launchers = true;
            FreezeManager.Configure(FreezeMode.Auto, "", o);
            var sph = LaunchSphere();
            var div1 = new[] { 2 };
            var sim = LaunchWorld(1951, sph, div1);
            sim.EveryTick = s => div1[0] = ((s.T - T0) / 1800) % 2 == 0 ? 2 : 3;   // 1800 / 1200 a window, alternating
            sim.Run(5400 + 3 * 1800 + 2);
            var m1 = sim.M(1);
            Check(m1.Mode == FactoryMode.Measuring && m1.Freezes == 0 && m1.Core.LastUnstable.Contains("sails to orbit 1"),
                $"sails to orbit 1 alternating 1800 / 1200 a window: never frozen; reason \"{m1.Core.LastUnstable}\"");
            div1[0] = 2; sim.EveryTick = null;
            sim.Run(4 * 1800 + 2);
            Check(m1.Mode == FactoryMode.Frozen && Math.Abs(m1.Core.SailsPerMinute(1) / 1800 - 1) < 0.01, $"the rate settles: frozen within 1 % of 1800 sails a minute to orbit 1 (the window the rate changed in may agree within the tolerance: {m1.Core.LaunchText()})");
        }
        finally { LaunchHooks.SailSink = null; LaunchHooks.RocketSink = null; }
    }

    static void OffEquivalence()
    {
        Assembly up = Assembly.Load(File.ReadAllBytes(Program.UpstreamDll));
        up.GetType("SampleAndHoldSim.Log").GetMethod("Init").Invoke(null, new object[] { new BepInEx.Logging.ManualLogSource("upstream") });
        Type umm = up.GetType("SampleAndHoldSim.MainManager", true);
        Check((string)up.GetType("SampleAndHoldSim.Plugin").GetField("VERSION").GetValue(null) == "0.7.7", "comparison assembly is upstream 0.7.7 (" + up.FullName + ")");
        PropertyInfo uN = umm.GetProperty("UpdatePeriod"), uF = umm.GetProperty("FocusLocalFactory"), uFi = umm.GetProperty("FocusFactoryIndex"), uFp = umm.GetProperty("FocusPlanetId");
        MethodInfo uInit = umm.GetMethod("Init"), uSet = umm.GetMethod("SetFactories");
        var uList = (System.Collections.IList)umm.GetProperty("Factories").GetValue(null);
        Type ufm = up.GetType("SampleAndHoldSim.FactoryManager", true);
        FieldInfo uAct = ufm.GetField("IsActive"), uNext = ufm.GetField("IsNextIdle");

        const int n = 8;
        SetupGame(n);
        for (int i = 0; i < n; i++) MakeFactory(i, 701 + i);
        FreezeManager.Configure(FreezeMode.Off, "", new FreezeOptions());
        int compared = 0, diff = 0;
        string firstDiff = "";
        for (int N = 1; N <= 10; N++)
            foreach (bool focus in new[] { true, false })
            {
                MainManager.UpdatePeriod = N; MainManager.FocusLocalFactory = focus; MainManager.Init();
                uN.SetValue(null, N); uF.SetValue(null, focus); uInit.Invoke(null, null);
                var fw = new PlanetFactory[n]; var fi = new PlanetFactory[n]; var ft = new long[n];
                var uw = new PlanetFactory[n]; var ui = new PlanetFactory[n]; var ut = new long[n];
                for (long t = T0; t < T0 + 1500; t++)
                {
                    GameMain.gameTick = t;
                    int k = (int)((t / 97) % (n + 1));
                    SetLocal(k == n ? null : GameMain.data.factories[k].planet);
                    int fc = MainManager.SetFactories(fw, fi, ft);
                    int uc = (int)uSet.Invoke(null, new object[] { uw, ui, ut });
                    bool same = fc == uc && (int)uFi.GetValue(null) == MainManager.FocusFactoryIndex && (int)uFp.GetValue(null) == MainManager.FocusPlanetId;
                    for (int j = 0; j < fc && same; j++) same &= fw[j] == uw[j] && ft[j] == ut[j];
                    for (int j = 0; j < n - fc && same; j++) same &= fi[j] == ui[j];
                    for (int j = 0; j < n && same; j++) same &= MainManager.Factories[j].IsActive == (bool)uAct.GetValue(uList[j]) && MainManager.Factories[j].IsNextIdle == (bool)uNext.GetValue(uList[j]);
                    same &= !MainManager.AnyIdle == (fc == n);
                    compared++;
                    if (!same) { diff++; if (firstDiff == "") firstDiff = $"N={N} focus={focus} t={t}"; }
                }
            }
        Check(diff == 0, $"FreezeMode Off: SetFactories outputs (work / idle lists, times, IsActive, IsNextIdle, focus index / planet) identical to upstream for N = 1..10, focus on / off, local planet switching: {compared} ticks compared, {diff} differ {firstDiff}");
        Check(MainManager.Factories.All(f => f.Mode == FactoryMode.Normal && f.TicksMeasuring == 0 && f.Core == null), "FreezeMode Off: no factory ever left Normal");
    }
}
