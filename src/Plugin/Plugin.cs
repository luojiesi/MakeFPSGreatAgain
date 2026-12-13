using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using System;
using System.Reflection;
using System.Linq;

[assembly: AssemblyTitle(PlanetFreeze.Plugin.NAME)]
[assembly: AssemblyVersion(PlanetFreeze.Plugin.VERSION)]
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("PlanetFreeze.OfflineTests")]

namespace PlanetFreeze
{
    [BepInPlugin(GUID, NAME, VERSION)]
    [BepInIncompatibility("starfi5h.plugin.SampleAndHoldSim")]   // the original patches the same code
    [BepInDependency(Compatibility.CommonAPI.GUID, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Compatibility.Multfunction_mod_Patch.GUID, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Compatibility.PlanetMiner.GUID, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Compatibility.CheatEnabler_Patch.GUID, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(Compatibility.GenesisBook_Patch.GUID, BepInDependency.DependencyFlags.SoftDependency)]
    public class Plugin : BaseUnityPlugin
    {
        public const string GUID = "com.github.jiesiluo.planetfreeze";
        // Planet Freeze (整星冻结): based on starfi5h's SampleAndHoldSim 0.7.7 (MIT); own GUID, assembly name and config file.
    // Whole-planet freezing added; the upstream frame-skipping (UpdatePeriod) is still there.
        public const string NAME = "Make FPS Great Again";   // 1.3.1: was "Planet Freeze"; GUID, assembly, namespace and config kept
        public const string VERSION = "1.4.0";
        public static Plugin instance;
        Harmony harmony;

        public ConfigEntry<int> UpdatePeriod;
        public ConfigEntry<bool> FocusLocalFactory;
        public ConfigEntry<int> SliderMaxUpdatePeriod;
        public ConfigEntry<int> UIStationStoragePeriod;
        public ConfigEntry<bool> UnitPerMinute;
        public ConfigEntry<bool> WarnIncompat;
        public ConfigEntry<bool> EnableRelayLanding;
        //public ConfigEntry<bool> EnableKillStatsFuzze;

        public void LoadConfig()
        {
            UpdatePeriod = Config.Bind("General", "UpdatePeriod", 1, "Compute actual factory simulation every x ticks.\n更新周期: 每x逻辑帧运行一次实际计算");
            FocusLocalFactory = Config.Bind("General", "FocusLocalFactory", true, "Let local planet factory always active.使本地工厂保持每帧运行\n");
            SliderMaxUpdatePeriod = Config.Bind("UI", "SliderMaxUpdatePeriod", 20, "Max value of upate period slider\n更新周期滑动条的最大值");
            UIStationStoragePeriod = Config.Bind("UI", "UIStationStoragePeriod", 600, "Display item count change rate in station storages in x ticks. 0 = no display\n显示过去x帧内物流塔货物的流入或流出速率, 0 = 不显示");
            UnitPerMinute = Config.Bind("UI", "UnitPerMinute", false, "If true, show rate in unit per minute. otherwise show rate in unit per second. \ntrue: 显示单位设为每分钟速率 false: 显示每秒速率");
            WarnIncompat = Config.Bind("UI", "WarnIncompat", true, "Show warning for incompatible mods\n显示不兼容mod的警告");
            EnableRelayLanding = Config.Bind("Combat", "EnableRelayLanding", true, "Allow Dark Fog relay to land on planet.\n允许黑雾中继器登陆星球");
            //EnableKillStatsFuzze = Config.Bind("Combat", "EnableKillStatsFuzze", false, "Allow kill count not precise to improve performance\n允许击杀统计不精确以提高性能");

            if (UpdatePeriod.Value < 1) UpdatePeriod.Value = 1;
            MainManager.UpdatePeriod = UpdatePeriod.Value;
            MainManager.FocusLocalFactory = FocusLocalFactory.Value;
            UIcontrol.SliderMax = SliderMaxUpdatePeriod.Value;
            UIstation.Period = (int)Math.Ceiling(UIStationStoragePeriod.Value / (float)UIstation.STEP);
            UIstation.UnitPerMinute = UnitPerMinute.Value;

            Log.Debug(string.Format("UpdatePeriod:{0} StationUI:{1}",
                MainManager.UpdatePeriod,
                UIstation.Period * UIstation.STEP
                ));
            if (!EnableRelayLanding.Value) Log.Info("Disable Dark Fog relay landing");

            // PlanetFreeze fork
            FreezeModeEntry = Config.Bind("Freeze", "FreezeMode", FreezeMode.Auto, "Off = upstream SampleAndHoldSim behaviour. Listed = only the planets in FreezePlanets. Auto = every remote factory without EM-rail ejector, vertical launching silo (unless FreezeLaunchers) or ray receiver (unless FreezeRayReceivers); gas giants never.");
            FreezePlanets = Config.Bind("Freeze", "FreezePlanets", "", "Comma list of planet ids that may be frozen (FreezeMode = Listed).");
            FreezeExcludeEntry = Config.Bind("Freeze", "FreezeExcludePlanets", "", "1.3.3: planets that are never frozen (any FreezeMode): planet names as the game shows them or planet ids, separated by commas, e.g. \"毕宿六 - 5号星, 103\". Spaces and case do not matter. A frozen planet added here wakes at once. 不冻结的星：写游戏里显示的星球名（或星球 id），逗号分隔。");
            FreezeManager.SetExclude(FreezeExcludeEntry.Value);
            FreezeExcludeEntry.SettingChanged += (s, e) => FreezeManager.SetExclude(FreezeExcludeEntry.Value);
            FreezeRecoverWakeEntry = Config.Bind("Freeze", "FreezeRecoverWake", true, "1.3.3: a frozen planet re-measures when an input that was starved while measured (often empty, low on average) now stays nearly full, or an output that was blocked (often full) now stays nearly empty, for 2 x FreezeRegimeTicks: it was frozen at a rate its supply / demand no longer limits. 测量时缺料（或出货堵住）的星，冻结后料够了（或出货空了）就重新测量，不再一直按低产量跑。");
            FreezeBoxesEntry = Config.Bind("Freeze", "FreezeBoxes", true, "1.4.0: storage boxes and fluid tanks of frozen planets keep filling / emptying at their measured rate, like the towers; a planet re-measures when a box is full or empty, or when somebody takes items out of a full box from far away. Off: boxes of frozen planets stand still (as before 1.4.0). 冻结的星球上，储物箱和储液罐按测到的速度继续增减；箱子满了、空了，或满箱被远程拿走东西时重新测量。");
            FreezeBoxWakeMinEntry = Config.Bind("Freeze", "FreezeBoxWakeMinTicks", 18000, "With FreezeBoxes: a planet stays frozen at least this many ticks before a box makes it re-measure (default 18000 = 5 game minutes), so a mall whose boxes fill one after the other does not re-measure all the time.");
            FreezeWindowTicks = Config.Bind("Freeze", "FreezeWindowTicks", 3600, "Ticks per measuring window.");
            FreezeStableWindows = Config.Bind("Freeze", "FreezeStableWindows", 3, "Number of consecutive windows that must agree before a factory freezes (also the averaging length).");
            FreezeAbsTol = Config.Bind("Freeze", "FreezeAbsTol", 30, "Absolute tolerance (items per window, per item summed over all stations; also hash).");
            FreezeRelTol = Config.Bind("Freeze", "FreezeRelTol", 0.15f, "Relative tolerance (fraction of max(|a|, |b|) of the two window sums compared).");
            FreezePlanetRelTol = Config.Bind("Freeze", "FreezePlanetRelTol", 0.04f, "Planet-relative tolerance for items: fraction of the largest |item window sum| of the planet (default 0.04 since 1.2.0; was 0.01).");
            FreezeTrendTol = Config.Bind("Freeze", "FreezeTrendTol", 0.03f, "Do not freeze a factory whose research hash or one of its three largest products rises through every window by more than this share (still ramping up: cold start, a jam just cleared). 0 = off. 产出还在一路上升（冷启动、刚清完堵带）的星先不冻。");
            FreezeSlackTicks = Config.Bind("Freeze", "FreezeSlackTicks", 3600, "Bounds slack of a frozen slot = |rate per tick| x this (at least 64): count below -slack or above max + slack wakes the factory.");
            FreezeMaxTicks = Config.Bind("Freeze", "FreezeMaxTicks", 108000, "A frozen factory is re-measured after this many ticks (default 108000 = 30 game minutes since 1.2.0; was 36000).");
            FreezeMaxTicksBackoff = Config.Bind("Freeze", "FreezeMaxTicksBackoff", 4, "1.3.2: when a periodic re-measure (FreezeMaxTicks) confirms the frozen rates at once (quick refreeze), the next one waits twice as long, up to this x FreezeMaxTicks. Any freeze that needed a full measurement goes back to x1. 1 = always FreezeMaxTicks. 定期复测一次就通过的星，下次复测间隔加倍（最多这么多倍）。");
            FreezeNoisyRelTol = Config.Bind("Freeze", "FreezeNoisyRelTol", 0.3f, "1.3.2: a planet whose windows still disagree at the longest window (FreezeMaxWindowMult) but agree within this share, are steady (mass balance) and not rising is frozen on their average (lumpy ship deliveries, proliferator swings kept such planets measuring for ever). Its quick refreeze uses the same tolerance. 0 = off. 最长窗口下仍有起伏、但总量平衡且没在上涨的星，按平均值冻结。");
            FreezeRegimeTicks = Config.Bind("Freeze", "FreezeRegimeTicks", 1800, "A low slot above half its max (or a high slot below half) must stay so this many consecutive ticks to wake the factory.");
            FreezeGrowAfter = Config.Bind("Freeze", "FreezeGrowAfter", 4, "After this many failed comparisons in a row the factory's window length doubles (windows restart).");
            FreezeMaxWindowMult = Config.Bind("Freeze", "FreezeMaxWindowMult", 4, "Window length at most this x FreezeWindowTicks; back to x1 after a wake.");
            FreezeThrottleWake = Config.Bind("Freeze", "FreezeThrottleWake", 2f, "Frozen: blocked share b or starved share s above this for FreezeRegimeTicks consecutive ticks wakes the factory (shares are <= 1: 2 = never).");
            FreezeThrottleAvgWake = Config.Bind("Freeze", "FreezeThrottleAvgWake", 2f, "Frozen: average activity loss 1 - (1-b)(1-s) since the freeze above this (after one full window) wakes the factory (2 = never).");
            FreezeQuickRefreeze = Config.Bind("Freeze", "FreezeQuickRefreeze", true, "After a Tech / MaxTicks / Config wake: refreeze after ONE window if it agrees with the frozen rates (hash exempt for Tech).");
            FreezeRayReceivers = Config.Bind("Freeze", "FreezeRayReceivers", true, "Factories with ray receivers may freeze (their averaged Dyson energy request is replayed; wake on sphere response / generation change or receiver tech).");
            FreezeLaunchers = Config.Bind("Freeze", "FreezeLaunchers", true, "Factories with EM-rail ejectors / vertical launching silos may freeze: their measured launches (sails per swarm orbit, rockets) go straight into the swarm / sphere every tick (no bullet / rocket flight); wake when the swarm orbits, the sphere's layers or the ejectors' orbit settings change, or the sphere has nothing left to build. 有电磁弹射器 / 垂直发射井的星也可以冻结。");
            FreezeDysonTol = Config.Bind("Freeze", "FreezeDysonTol", 100f, "Frozen receivers: relative change of the sphere's response ratio (or, below 1, its generation) that wakes the factory. Default 100 since 1.2.0 (was 0.05): the ratio jumps whenever towers elsewhere fill up, which woke every receiver planet at once for nothing; receivers are re-measured at FreezeMaxTicks instead.");
            FreezeCriticalMinShare = Config.Bind("Freeze", "FreezeCriticalMinShare", 0f, "Frozen: an input item below this share of the planet's input flow does not limit the planet when it runs short (0 = every input counts).");
            FreezeModelEntry = Config.Bind("Freeze", "FreezeDebugModel3", "H", "Debug: model of frozen factories. H (default since 0.9.2: per-item pools, each slot first moves its own measured share, the pool covers a dry / full slot). G (0.9.0 default: per-item pools over the towers a belt can feed / take from, split by stock / room). E (0.8.0 default: per slot, no throttle; banks, clamps, Bank wake), for comparison. F = E plus a slow activity factor driven by persistent bank overflow (FreezeAdapt*; rejected by shadow run 2). G = E with per-item pooling: one averaged flow per item for its output slots and one for its input slots, handed out by free room / stock (candidate). A..D are the throttle models kept for the shadow tool only (shadow validation showed each of them worse than E). Renamed from FreezeModel in 0.8.0 so an old B setting is not carried over.");
            FreezeAdaptStep = Config.Bind("Freeze", "FreezeAdaptStep", 0.02f, "Model F: change of the activity factor a per step.");
            FreezeAdaptTicks = Config.Bind("Freeze", "FreezeAdaptTicks", 600, "Model F: an output / input bank at its cap (down) or every output bank empty with room in an output pinned while measured (up) for this many consecutive ticks = one step.");
            FreezeAdaptMax = Config.Bind("Freeze", "FreezeAdaptMax", 1.5f, "Model F: ceiling of a (also at most 1 / (1 - measured full share of the outputs), so a planet never measured as blocked stays <= 1).");
            FreezeAdaptWakeLow = Config.Bind("Freeze", "FreezeAdaptWakeLow", 0.5f, "Model F: a below this for FreezeRegimeTicks wakes the factory (Bank).");
            FreezeCatchUp = Config.Bind("Freeze", "FreezeCatchUp", false, "Frozen: let outputs / inputs that were full / empty while measured catch up (beta / sigma).");
            FreezeDSigma = Config.Bind("Freeze", "FreezeDSigma", 0.02f, "Model D: an input that was empty more often than this while measured never limits.");
            FreezeShadowEntry = Config.Bind("Freeze", "FreezeShadow", false, "Shadow validation: factories that would freeze stay simulated; the model variants run on virtual stocks and are compared with reality (FreezeRead action=shadow).");
            FreezeShadowVariants = Config.Bind("Freeze", "FreezeShadowVariants", "E,G", "Model variants run in shadow mode (A..G; F rejected by shadow run 2, G = per-item pooling).");
            FreezeDysonLogEntry = Config.Bind("Freeze", "FreezeDysonLog", false, "Log every sphere with ray receivers every 600 ticks (request, generation, response, the planets' requests).");
            FreezeManager.InitShadow(FreezeShadowEntry.Value, FreezeShadowVariants.Value);
            FreezeManager.DysonLog = FreezeDysonLogEntry.Value;
            FreezeDysonLogEntry.SettingChanged += (s, e) => FreezeManager.DysonLog = FreezeDysonLogEntry.Value;
            FreezeMineEveryTicksEntry = Config.Bind("Freeze", "FreezeMineEveryTicks", FreezeManager.DefaultMineEveryTicks,
                "Frozen planets ask PlanetMiner for their mining once every this many ticks (rounded down to a multiple of its pass interval), planets taking turns; PlanetMiner mines all passes due since the last call in one go (same ore a minute, a fraction of the CPU; ore arrives in steps). 1 = every pass (1.0.2). At most "
                + FreezeManager.MaxMineEveryTicks + ". 冻结星的整星采矿每隔这么多帧做一次，一次补齐中间所有轮次。");
            FreezeManager.MineEveryTicks = FreezeMineEveryTicksEntry.Value;
            FreezeMineEveryTicksEntry.SettingChanged += (s, e) => FreezeManager.MineEveryTicks = FreezeMineEveryTicksEntry.Value;
            SplitShipsEntry = Config.Bind("Performance", "SplitShipTicks", true, "Planets with many interstellar ships in flight (above max(256, all ships / 2 / workers)) have their ships moved by all transport workers in chunks instead of by one worker (same game code; a planet's stations see this tick's arrivals one tick later in their needs). 船多的星，船的移动分给所有线程一起算。");
            ShipSplit.Enabled = SplitShipsEntry.Value;
            SplitShipsEntry.SettingChanged += (s, e) => ShipSplit.Enabled = SplitShipsEntry.Value;
            SphereRecalcEntry = Config.Bind("Performance", "SphereRecalcTicks", 30, "A Dyson sphere's power (sum over all its nodes, shells and sails) is recalculated at most once every this many ticks while it keeps changing (a sphere absorbing sails, a swarm losing expiring sails: every tick in the game). The first change after a quiet spell applies at once. 1 = the game's way. 戴森球发电量最多每这么多帧重算一次。");
            SphereRecalc.EveryTicks = SphereRecalcEntry.Value;
            SphereRecalcEntry.SettingChanged += (s, e) => SphereRecalc.EveryTicks = SphereRecalcEntry.Value;
            BeltStackEntry = Config.Bind("Performance", "BeltStackCheckFirst", true, "Sorters stacking onto a belt look whether the item next to them can take more (same item, stack not full) BEFORE taking the planet's one belt-item lock, instead of after (the game). Same result; on backed-up belts thousands of sorters no longer queue on that lock every tick. 传送带堆叠：先看放不放得下，再去抢全星的锁。");
            BeltStackCheck.Enabled = BeltStackEntry.Value;
            BeltStackEntry.SettingChanged += (s, e) => BeltStackCheck.Enabled = BeltStackEntry.Value;
            BulletTrimEntry = Config.Bind("Performance", "TrimEmptyBulletPools", true, "Every 60 ticks, a star's sail-bullet pool with no bullet in flight is set back to empty (high-water mark 1). The game walks every pool up to its highest slot ever used on every tick, also when all its bullets are gone (a launch planet that was awake once leaves 20 000 - 110 000 empty slots behind). Same bullets, same sails. 太阳帆子弹池：子弹飞完了就把扫描上限缩回起点。");
            BulletTrim.Enabled = BulletTrimEntry.Value;
            BulletTrimEntry.SettingChanged += (s, e) => BulletTrim.Enabled = BulletTrimEntry.Value;
            FreezeCombatEntry = Config.Bind("Freeze", "FreezeKeepCombatAwake", true, "Planets in combat are never frozen or slow-measured: Dark Fog bases / units on the ground, or for FreezeCombatHoldTicks after the planet's turrets fired, a Dark Fog assault was launched at it, or anything on it lost / regained hit points. The game's ground combat (Dark Fog bases, turrets, shields, battlefield analysis bases picking up drops) only runs on awake planets, so a frozen Dark Fog farm stood still. 战斗中的星（地面有黑雾、炮塔在打、正被进攻）不冻结，黑雾农场照常运行。");
            FreezeCombat.Enabled = FreezeCombatEntry.Value;
            FreezeCombatEntry.SettingChanged += (s, e) => FreezeCombat.Enabled = FreezeCombatEntry.Value;
            FreezeCombatHoldEntry = Config.Bind("Freeze", "FreezeCombatHoldTicks", 18000, "With FreezeKeepCombatAwake: a planet stays awake this many ticks after the last sign of a fight on it (default 18000 = 5 game minutes).");
            FreezeCombat.HoldTicks = FreezeCombatHoldEntry.Value;
            FreezeCombatHoldEntry.SettingChanged += (s, e) => FreezeCombat.HoldTicks = FreezeCombatHoldEntry.Value;
            FreezeSlowPathEntry = Config.Bind("Freeze", "FreezeSlowPath", false, "Debug: run the fork's unoptimised per-tick code (identical results, slower; frozen planets' mining is then called every tick, one pass at a time, not batched).");
            FreezeManager.SlowPath = FreezeSlowPathEntry.Value;
            FreezeSlowPathEntry.SettingChanged += (s, e) => FreezeManager.SlowPath = FreezeSlowPathEntry.Value;
            FreezeStateFileEntry = Config.Bind("Freeze", "FreezeStateFile", "", "Debug: write / read the state file at exactly this path (empty = BepInEx\\config\\PlanetFreeze\\state-<seed>-<tick>.pfz).");
            FreezeStateIgnoreTick = Config.Bind("Freeze", "FreezeStateIgnoreTick", false, "Debug only: restore a state file written at another tick than the loaded save's.");
            FreezeState.StateFile = FreezeStateFileEntry.Value;
            FreezeState.IgnoreTick = FreezeStateIgnoreTick.Value;
            FreezeUnstableAfter = Config.Bind("Freeze", "FreezeUnstableAfter", 0, "Failed comparisons in a row (across window growth) before a Measuring factory is simulated only 1 tick in N. 0 = every measurement is simulated 1 tick in N from its first window (needs FreezeUnstableN2 > 1).");
            FreezeUnstableN = Config.Bind("Freeze", "FreezeUnstableN2", 5, "N of slow measuring (a planet that keeps failing simulated 1 tick in N, upstream replay in between) when UpdatePeriod = 1. Default 5 since 1.3.0 (lab 2026-12-05, 37 white planets: +4.7 % steps a second against 3, galaxy totals within 0.6 %); 3 from 1.2.0 (galaxy totals checked within 1 % on a 112-planet save). It was 1 = off from 0.9.1 to 1.0.2: slow measuring overstated a planet whose inputs swing (lab 2026-11-28: 毕宿六 - 5号星 antimatter 8.4 against 6.8 live). An even value is made odd. With UpdatePeriod > 1 that is used.");
            FreezeLowFlowPerMin = Config.Bind("Freeze", "FreezeLowFlowPerMin", 30000f, "If every item's |station flow| (average of the K windows) is below this many a minute, the factory freezes after K windows even if they disagree.");
            FreezeBalanceRelTol = Config.Bind("Freeze", "FreezeBalanceRelTol", 0.25f, "Steady-state test of the measured windows (per item: taken from the towers + produced - consumed = what piled up inside the factory or vanished): relative tolerance, fraction of max(|tower flow|, produced, consumed) of the item over the windows. The low-flow rule freezes only steady windows.");
            FreezeBalanceAbsPerMin = Config.Bind("Freeze", "FreezeBalanceAbsPerMin", 120f, "Steady-state test: absolute tolerance, items a minute of window length, per window.");
            FreezeBalanceGate = Config.Bind("Freeze", "FreezeBalanceGate", false, "Steady-state test also for freezes by the normal stability rule (unsteady windows count as unstable). Off: only kept as a diagnostic (FreezeRead balance).");
            ApplyFreezeConfig();
        }

        public ConfigEntry<FreezeMode> FreezeModeEntry;
        public ConfigEntry<string> FreezePlanets;
        public ConfigEntry<int> FreezeWindowTicks, FreezeStableWindows, FreezeAbsTol, FreezeSlackTicks, FreezeMaxTicks, FreezeRegimeTicks, FreezeGrowAfter, FreezeMaxWindowMult;
        public ConfigEntry<float> FreezeLowFlowPerMin, FreezeThrottleWake, FreezeThrottleAvgWake;
        public ConfigEntry<int> FreezeUnstableAfter, FreezeUnstableN;
        public ConfigEntry<bool> SplitShipsEntry;
        public ConfigEntry<bool> FreezeQuickRefreeze, FreezeRayReceivers, FreezeStateIgnoreTick, FreezeLaunchers;
        public ConfigEntry<float> FreezeDysonTol, FreezeCriticalMinShare;
        public ConfigEntry<string> FreezeStateFileEntry;
        public ConfigEntry<bool> FreezeSlowPathEntry, FreezeCatchUp, FreezeShadowEntry, FreezeDysonLogEntry;
        public ConfigEntry<int> FreezeMineEveryTicksEntry;
        public ConfigEntry<bool> FreezeCombatEntry;
        public ConfigEntry<string> FreezeExcludeEntry;
        public ConfigEntry<bool> FreezeRecoverWakeEntry, FreezeBoxesEntry;
        public ConfigEntry<int> FreezeBoxWakeMinEntry;
        public ConfigEntry<int> FreezeMaxTicksBackoff;
        public ConfigEntry<float> FreezeNoisyRelTol;
        public ConfigEntry<int> FreezeCombatHoldEntry;
        public ConfigEntry<int> SphereRecalcEntry;
        public ConfigEntry<bool> BeltStackEntry;
        public ConfigEntry<bool> BulletTrimEntry;
        public ConfigEntry<string> FreezeModelEntry, FreezeShadowVariants;
        public ConfigEntry<float> FreezeDSigma, FreezeAdaptStep, FreezeAdaptMax, FreezeAdaptWakeLow;
        public ConfigEntry<int> FreezeAdaptTicks;
        public ConfigEntry<float> FreezeRelTol, FreezePlanetRelTol, FreezeTrendTol;
        public ConfigEntry<float> FreezeBalanceRelTol, FreezeBalanceAbsPerMin;
        public ConfigEntry<bool> FreezeBalanceGate;

        void ApplyFreezeConfig()
        {
            var o = new FreezeOptions
            {
                WindowTicks = FreezeWindowTicks.Value,
                StableWindows = FreezeStableWindows.Value,
                AbsTol = FreezeAbsTol.Value,
                RelTol = FreezeRelTol.Value,
                PlanetRelTol = FreezePlanetRelTol.Value,
                TrendTol = FreezeTrendTol.Value,
                SlackTicks = FreezeSlackTicks.Value,
                MaxTicks = FreezeMaxTicks.Value,
                RegimeTicks = FreezeRegimeTicks.Value,
                GrowAfter = FreezeGrowAfter.Value,
                MaxWindowMult = FreezeMaxWindowMult.Value,
                LowFlowPerMin = FreezeLowFlowPerMin.Value,
                ThrottleWake = FreezeThrottleWake.Value,
                ThrottleAvgWake = FreezeThrottleAvgWake.Value,
                UnstableAfter = FreezeUnstableAfter.Value,
                UnstableN = FreezeUnstableN.Value,
                QuickRefreeze = FreezeQuickRefreeze.Value,
                RayReceivers = FreezeRayReceivers.Value,
                Launchers = FreezeLaunchers?.Value ?? false,
                DysonTol = FreezeDysonTol.Value,
                CriticalMinShare = FreezeCriticalMinShare.Value,
                Model = Enum.TryParse((FreezeModelEntry?.Value ?? "H").Trim().ToUpperInvariant(), out FreezeModel fm) ? fm : FreezeModel.H,
                CatchUp = FreezeCatchUp?.Value ?? false,
                DSigma = FreezeDSigma?.Value ?? 0.02f,
                AdaptStep = FreezeAdaptStep?.Value ?? 0.02f,
                AdaptTicks = FreezeAdaptTicks?.Value ?? 600,
                AdaptMax = FreezeAdaptMax?.Value ?? 1.5f,
                AdaptWakeLow = FreezeAdaptWakeLow?.Value ?? 0.5f,
                BalanceRelTol = FreezeBalanceRelTol?.Value ?? 0.25f,
                BalanceAbsPerMin = FreezeBalanceAbsPerMin?.Value ?? 120f,
                BalanceGate = FreezeBalanceGate?.Value ?? false,
                MaxTicksBackoff = FreezeMaxTicksBackoff?.Value ?? 1,
                NoisyRelTol = FreezeNoisyRelTol?.Value ?? 0f,
                RecoverWake = FreezeRecoverWakeEntry?.Value ?? false,
                Boxes = FreezeBoxesEntry?.Value ?? true,
                BoxWakeMinTicks = FreezeBoxWakeMinEntry?.Value ?? 18000,
            };
            FreezeManager.Configure(FreezeModeEntry.Value, FreezePlanets.Value, o);
            Log.Info("PlanetFreeze: " + FreezeManager.OptionsText());
        }

        /// <summary>Runtime setters write the live values back to the config file.</summary>
        public void SaveFreezeConfig()
        {
            var o = FreezeManager.Options;
            FreezeModeEntry.Value = FreezeManager.Mode;
            FreezePlanets.Value = FreezeManager.PlanetsText;
            FreezeWindowTicks.Value = o.WindowTicks;
            FreezeStableWindows.Value = o.StableWindows;
            FreezeAbsTol.Value = (int)o.AbsTol;
            FreezeRelTol.Value = (float)o.RelTol;
            FreezePlanetRelTol.Value = (float)o.PlanetRelTol;
            FreezeTrendTol.Value = (float)o.TrendTol;
            FreezeSlackTicks.Value = o.SlackTicks;
            FreezeMaxTicks.Value = o.MaxTicks;
            FreezeRegimeTicks.Value = o.RegimeTicks;
            FreezeGrowAfter.Value = o.GrowAfter;
            FreezeMaxWindowMult.Value = o.MaxWindowMult;
            FreezeLowFlowPerMin.Value = (float)o.LowFlowPerMin;
            FreezeThrottleWake.Value = (float)o.ThrottleWake;
            FreezeThrottleAvgWake.Value = (float)o.ThrottleAvgWake;
            FreezeUnstableAfter.Value = o.UnstableAfter;
            FreezeUnstableN.Value = o.UnstableN;
            FreezeQuickRefreeze.Value = o.QuickRefreeze;
            FreezeRayReceivers.Value = o.RayReceivers;
            if (FreezeLaunchers != null) FreezeLaunchers.Value = o.Launchers;
            FreezeDysonTol.Value = (float)o.DysonTol;
            FreezeCriticalMinShare.Value = (float)o.CriticalMinShare;
            if (FreezeModelEntry != null) FreezeModelEntry.Value = o.Model.ToString();
            if (FreezeCatchUp != null) FreezeCatchUp.Value = o.CatchUp;
            if (FreezeDSigma != null) FreezeDSigma.Value = (float)o.DSigma;
            if (FreezeAdaptStep != null) FreezeAdaptStep.Value = (float)o.AdaptStep;
            if (FreezeAdaptTicks != null) FreezeAdaptTicks.Value = o.AdaptTicks;
            if (FreezeAdaptMax != null) FreezeAdaptMax.Value = (float)o.AdaptMax;
            if (FreezeAdaptWakeLow != null) FreezeAdaptWakeLow.Value = (float)o.AdaptWakeLow;
            if (FreezeBalanceRelTol != null) FreezeBalanceRelTol.Value = (float)o.BalanceRelTol;
            if (FreezeBalanceAbsPerMin != null) FreezeBalanceAbsPerMin.Value = (float)o.BalanceAbsPerMin;
            if (FreezeBalanceGate != null) FreezeBalanceGate.Value = o.BalanceGate;
            if (FreezeMaxTicksBackoff != null) FreezeMaxTicksBackoff.Value = o.MaxTicksBackoff;
            if (FreezeNoisyRelTol != null) FreezeNoisyRelTol.Value = (float)o.NoisyRelTol;
            if (FreezeRecoverWakeEntry != null) FreezeRecoverWakeEntry.Value = o.RecoverWake;
            if (FreezeBoxesEntry != null) FreezeBoxesEntry.Value = o.Boxes;
            if (FreezeBoxWakeMinEntry != null) FreezeBoxWakeMinEntry.Value = o.BoxWakeMinTicks;
            if (FreezeShadowEntry != null) FreezeShadowEntry.Value = FreezeManager.Shadow;
            if (FreezeShadowVariants != null) FreezeShadowVariants.Value = string.Join(",", FreezeManager.ShadowVariantList.Select(ch => ch.ToString()).ToArray());
            FreezeStateFileEntry.Value = FreezeState.StateFile;
            FreezeStateIgnoreTick.Value = FreezeState.IgnoreTick;
        }

        public void SaveConfig(int updatePeriod, bool focusLocalFactory)
        {
            UpdatePeriod.Value = updatePeriod;
            FocusLocalFactory.Value = focusLocalFactory;
        }

        public void Awake()
        {
            instance = this;
            harmony = new Harmony(GUID);
            Log.Init(Logger);
            LoadConfig();

            GameLogic_Patch.GameMain_Begin();
            harmony.PatchAll(typeof(GameLogic_Patch));
            harmony.PatchAll(typeof(ThreadManager_Patch));
            harmony.PatchAll(typeof(GameTick_Patch));
            harmony.PatchAll(typeof(ManagerLogic));
            harmony.PatchAll(typeof(UIcontrol));
            harmony.PatchAll(typeof(Station_Patch));
            harmony.PatchAll(typeof(SphereRecalc)); // 1.3.0: sphere power recalculated at most every SphereRecalcTicks
            harmony.PatchAll(typeof(BeltStackCheck)); // 1.3.0: belt stacking tested before the planet's cargo lock
            harmony.PatchAll(typeof(BulletTrim)); // 1.3.0: empty sail-bullet pools set back to empty
            harmony.PatchAll(typeof(ShipSplit)); // PlanetFreeze fork: ships of heavy planets on all transport workers
            harmony.PatchAll(typeof(Dyson_Patch));
            if (Compatibility.ShouldPatchEjector())
            {
                harmony.PatchAll(typeof(Ejector_Patch));
            }
            else
            {
                Log.Debug("Skip Ejector_Patch due to Genesis Book mod exist!");
            }
            harmony.PatchAll(typeof(Combat_Patch));
            harmony.PatchAll(typeof(Fix_Patch));

            if (UIstation.Period > 0)
                harmony.PatchAll(typeof(UIstation));

            harmony.PatchAll(typeof(KillStatLogic2));
            harmony.PatchAll(typeof(FreezeManager)); // PlanetFreeze fork: tech-unlock counter
            harmony.PatchAll(typeof(FreezeState));   // PlanetFreeze fork: state file after every save
            harmony.PatchAll(typeof(FreezeLayoutPatch));   // PlanetFreeze fork: layout changes wake at once
            harmony.PatchAll(typeof(FreezeCombat));   // 1.3.2: a Dark Fog assault launched at a planet keeps it awake
        }

        public void Start()
        {
            // At the timing of Start, all plugins should be loaded in Chainloader.PluginInfos
            Compatibility.Init(harmony);
            Render.RenderModule.Start(Config, Logger); // 1.3.0: Render Trim merged in (drawing only)
        }

#if DEBUG
        public void OnDestroy()
        {
            Compatibility.OnDestory();
            harmony.UnpatchSelf();
            UIcontrol.OnDestory();
            UIstation.OnDestory();
        }
#endif

    }
}
