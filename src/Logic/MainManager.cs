using System.Collections.Generic;

namespace PlanetFreeze
{
    /// <summary>
    /// 管理並追蹤所有工廠的狀態和週期性更新。
    /// </summary>
    public static class MainManager
    {
        /// <summary>
        /// 遊戲工廠更新的週期。
        /// 數值為 N 表示每 N 個遊戲刻度 (tick) 更新一次工廠。
        /// 預設值為 1 (每個刻度都更新)。
        /// </summary>
        public static int UpdatePeriod { get; set; } = 1;

        /// <summary>
        /// 是否優先專注於 (總是更新) 玩家當前所在星球上的工廠。
        /// 預設值為 <c>true</c>。
        /// </summary>
        public static bool FocusLocalFactory { get; set; } = true;

        /// <summary>
        /// 物流站儲存格的下限值 (負值)。
        /// </summary>
        public static int StationStoreLowerbound { get; private set; } = -64;

        /// <summary>
        /// 所有已知的工廠管理器 (<see cref="FactoryManager"/>) 列表。
        /// </summary>
        public static List<FactoryManager> Factories { get; } = new List<FactoryManager>();

        /// <summary>
        /// 以星球 ID 為鍵的工廠管理器 (<see cref="FactoryManager"/>) 字典。
        /// 用於透過星球 ID 快速查找對應的工廠管理器。
        /// </summary>
        public static Dictionary<int, FactoryManager> Planets { get; } = new Dictionary<int, FactoryManager>();

        /// <summary>
        /// 當前專注的星系索引。主要用於 DSP_Battle 相關邏輯。預設值為 -1。
        /// </summary>
        public static int FocusStarIndex { get; set; } = -1; // Use by DSP_Battle

        /// <summary>
        /// 當前專注的星球 ID。
        /// 只有在 <see cref="FocusLocalFactory"/> 為 <c>true</c> 且 <see cref="UpdatePeriod"/> > 1 時被設置。
        /// </summary>
        public static int FocusPlanetId { get; private set; } = -1;

        /// <summary>
        /// 當前專注的工廠索引。
        /// 只有在 <see cref="FocusLocalFactory"/> 為 <c>true</c> 且 <see cref="UpdatePeriod"/> > 1 時被設置。
        /// </summary>
        public static int FocusFactoryIndex { get; private set; } = -1;

        /// <summary>
        /// 初始化管理器，清除工廠列表並根據 <see cref="UpdatePeriod"/> 更新 <see cref="StationStoreLowerbound"/>。
        /// </summary>
        public static void Init()
        {
            Factories.Clear();
            Planets.Clear();
            StationStoreLowerbound = UpdatePeriod * -64; // 16 slot * 4 stack
            Log.Debug("UpdatePeriod = " + UpdatePeriod + ", FocusLocalFactory = " + FocusLocalFactory + ", StoreLowerbound = " + StationStoreLowerbound);
        }

        /// <summary>
        /// 設置哪些工廠應該在這個遊戲刻度執行工作 (workFactories)，哪些應該處於閒置 (idleFactories)。
        /// 並在需要時初始化新的 <see cref="FactoryManager"/>。
        /// </summary>
        /// <param name="workFactories">將被設置為工作狀態的工廠陣列。</param>
        /// <param name="idleFactories">將被設置為閒置狀態的工廠陣列。</param>
        /// <param name="workFactoryTimes">與 <paramref name="workFactories"/> 對應的時間參數陣列，用於工作計算。</param>
        /// <returns>實際被安排為工作狀態的工廠數量。</returns>
        public static int SetFactories(PlanetFactory[] workFactories, PlanetFactory[] idleFactories, long[] workFactoryTimes)
        {
            for (int index = Factories.Count; index < GameMain.data.factoryCount; index++)
            {
                FactoryManager manager = new FactoryManager(index, GameMain.data.factories[index]);
                Factories.Add(manager);
                Planets.Add(GameMain.data.factories[index].planetId, manager);
            }

            int workFactoryCount = 0;
            int idleFactoryCount = 0;
            int time = (int)GameMain.gameTick;
            PlanetFactory[] factories = GameMain.data.factories;
            int localFactoryId = GameMain.localPlanet?.factory?.index ?? -1; // unexplored planet may not have factory on it
            bool freezeOn = FreezeManager.Mode != FreezeMode.Off; // PlanetFreeze fork
            if (freezeOn) { FreezeManager.UpdateHistorySignature(); FreezeCombat.Tick(time); }
            if (FreezeState.LoadPending)
            {
                if (freezeOn && GameMain.data.factoryCount == Factories.Count) FreezeState.RestorePending(time); // first tick after a load
                else FreezeState.LoadPending = false;
            }
            for (int i = 0; i < GameMain.data.factoryCount; i++)
            {
                if (Factories[i].factory != factories[i]) // sanity check
                {
                    Factories[i].factory = factories[i];
                }

                // PlanetFreeze fork: Measuring = simulated every tick (real time like the focused factory), Frozen = always idle
                if (freezeOn) Factories[i].DecideMode(time, i == localFactoryId);
                else if (Factories[i].Mode != FactoryMode.Normal) Factories[i].LeaveFreezeForOff(time);
                FactoryMode mode = Factories[i].Mode;
                if (mode == FactoryMode.Measuring && Factories[i].SlowPeriod > 1 && (i + time) % Factories[i].SlowPeriod != 0)
                {
                    // slow measuring (a factory that keeps failing): upstream's idle tick, its stations get the replay
                    idleFactories[idleFactoryCount++] = factories[i];
                    Factories[i].IsActive = false;
                    Factories[i].IsNextIdle = false;
                    Factories[i].TicksMeasuring++;
                    continue;
                }
                if (mode == FactoryMode.Measuring || mode == FactoryMode.Shadow)
                {
                    workFactories[workFactoryCount] = factories[i];
                    workFactoryTimes[workFactoryCount] = Factories[i].SlowPeriod > 1 ? time / UpdatePeriod : time;
                    workFactoryCount++;
                    Factories[i].IsActive = true;
                    Factories[i].IsNextIdle = Factories[i].SlowPeriod > 1;
                    Factories[i].TicksMeasuring++;
                    continue;
                }
                if (mode == FactoryMode.Frozen && Factories[i].PowerWarmup > 0)
                {
                    // restored from a state file: one real tick first, so that its power system computes the satisfaction
                    // its stations charge with (PowerSystem.networkServes is not in the save; 0 after a load)
                    Factories[i].PowerWarmup--;
                    workFactories[workFactoryCount] = factories[i];
                    workFactoryTimes[workFactoryCount] = time;
                    workFactoryCount++;
                    Factories[i].IsActive = true;
                    Factories[i].IsNextIdle = false;
                    Factories[i].TicksFrozen++;
                    continue;
                }
                if (mode == FactoryMode.Frozen)
                {
                    idleFactories[idleFactoryCount++] = factories[i];
                    Factories[i].IsActive = false;
                    Factories[i].IsNextIdle = false;
                    Factories[i].TicksFrozen++;
                    continue;
                }
                Factories[i].TicksNormal++;

                if ((FocusLocalFactory && (i == localFactoryId)))
                {
                    workFactories[workFactoryCount] = factories[i];
                    workFactoryTimes[workFactoryCount] = time;
                    workFactoryCount++;
                    Factories[i].IsActive = true;
                    Factories[i].IsNextIdle = false; // focused local factory always active
                }
                else if ((i + time) % UpdatePeriod == 0)
                {
                    workFactories[workFactoryCount] = factories[i];
                    workFactoryTimes[workFactoryCount] = time / UpdatePeriod; // scale down the time argument to fix % operations
                    workFactoryCount++;
                    Factories[i].IsActive = true;
                    Factories[i].IsNextIdle = UpdatePeriod > 1; // vanilla: UpdatePeriod = 1
                }
                else
                {
                    idleFactories[idleFactoryCount++] = factories[i];
                    Factories[i].IsActive = false;
                    Factories[i].IsNextIdle = false;
                }
            }

            FocusFactoryIndex = (FocusLocalFactory && UpdatePeriod > 1) ? localFactoryId : -1;
            FocusPlanetId = (FocusLocalFactory && UpdatePeriod > 1 && GameMain.localPlanet != null) ? GameMain.localPlanet.id : -1;
            FocusStarIndex = (FocusLocalFactory && UpdatePeriod > 1 && GameMain.localStar != null) ? GameMain.localStar.index : -1;
            AnyIdle = idleFactoryCount > 0;
            return workFactoryCount;
        }

        /// <summary>PlanetFreeze fork: at least one factory is idle this tick (then the work array must be used even with N = 1).</summary>
        public static bool AnyIdle { get; private set; }

        /// <summary>
        /// PlanetFreeze fork: the factory is simulated every tick (N = 1, the focused local factory, or Measuring), so the
        /// places where upstream restores real time for the focused factory apply to it too.
        /// </summary>
        public static bool IsEveryTick(int factoryIndex)
        {
            bool known = TryGet(factoryIndex, out var m);
            if (known && m.Mode == FactoryMode.Measuring && m.SlowPeriod > 1) return false;   // slow measuring
            if (UpdatePeriod <= 1 || factoryIndex == FocusFactoryIndex) return true;
            return known && (m.Mode == FactoryMode.Measuring || m.Mode == FactoryMode.Shadow);
        }

        /// <summary>
        /// 嘗試根據工廠索引獲取對應的 <see cref="FactoryManager"/>。
        /// </summary>
        /// <param name="index">工廠的索引。</param>
        /// <param name="factoryData">如果找到，則返回對應的 <see cref="FactoryManager"/>；否則為 <c>null</c>。</param>
        /// <returns>如果找到對應的工廠管理器則返回 <c>true</c>；否則返回 <c>false</c>。</returns>
        public static bool TryGet(int index, out FactoryManager factoryData)
        {
            factoryData = null;
            if (0 <= index && index < Factories.Count) // Black simulate factory using index -1
            {
                factoryData = Factories[index];
                return true;
            }
            return false;
        }
    }

    /// <summary>
    /// 用於管理單個星球工廠的狀態和相關數據。
    /// </summary>
    public partial class FactoryManager
    {
        public bool IsActive; // is working, excuting functions in GameLogic.GameTick()
        public bool IsNextIdle; // will turn into idle next tick
        public int Index;
        public PlanetFactory factory;

        public FactoryManager(int index, PlanetFactory factory)
        {
            Index = index;
            this.factory = factory;
        }
    }
}
