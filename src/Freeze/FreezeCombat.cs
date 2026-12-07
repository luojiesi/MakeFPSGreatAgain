using HarmonyLib;
using System.Collections.Generic;

// 1.3.2: planets in combat are never frozen (FreezeKeepCombatAwake, default on).
//
// A frozen (or slow-measured) factory is left out of GameLogic.factories, and every ground-combat step of the game walks
// that array: EnemyGroundPrepare / EnemyGroundCombatGameTick / EnemyGroundGameTick (Dark Fog bases, their turrets and
// units, base growth, the key-tick AI), DefenseGroundSystemGameTick / ...TurretGameTick (the player's turrets, shields,
// battlefield analysis bases picking up drops), CombatGroundSystemGameTick (combat drones). So a frozen Dark Fog farm
// stood still: the base stopped sending waves, the turrets stopped firing, nothing dropped. Slow measuring (1 tick in N)
// ran it at 1/N. None of that is in the measured station flows either (drops are picked up by the analysis bases, not
// by stations), so the planet must simply stay awake.
//
// A factory is no freeze candidate (Measuring / Frozen go back to Normal, wake reason Combat) while:
//   - Dark Fog is on its ground: enemySystem.bases / units / turrets count > 0 (a relay landing on a frozen planet makes
//     a base at once: the next tick start wakes it);
//   - for FreezeCombatHoldTicks after the last sign of a fight on it: its turrets engaged (DefenseSystem
//     .engagingTurretTotalCount of the last simulated tick), a lancer assault was launched at it
//     (EnemyDFHiveSystem.LaunchLancerAssault), or the hit points of something on it changed (the sector's combat stats,
//     every 60 ticks; a building left damaged does not hold the planet, only a change does).
// O(1) per factory per tick; the combat-stat scan walks one pool every 60 ticks (empty in peace mode).
namespace PlanetFreeze
{
    public static class FreezeCombat
    {
        public static volatile bool Enabled = true;
        /// <summary>Ticks a planet stays a non-candidate after the last sign of a fight (default 18000 = 5 game minutes).</summary>
        public static int HoldTicks = 18000;
        public const int ScanPeriod = 60;

        static readonly Dictionary<int, long> holdUntil = new Dictionary<int, long>();
        static readonly Dictionary<int, string> holdWhy = new Dictionary<int, string>();
        static Dictionary<int, long> statSig = new Dictionary<int, long>();
        static Dictionary<int, long> statSigNext = new Dictionary<int, long>();
        static readonly object holdLock = new object();
        /// <summary>Diagnostics: holds started per cause.</summary>
        public static long HeldByTurrets, HeldByAssault, HeldByDamage, GroundBlocks;

        public static void Reset()
        {
            lock (holdLock) { holdUntil.Clear(); holdWhy.Clear(); }
            statSig.Clear(); statSigNext.Clear();
        }

        /// <summary>Keep <paramref name="planetId"/> awake until now + HoldTicks.</summary>
        public static void Hold(int planetId, long now, string why)
        {
            if (planetId <= 0) return;
            lock (holdLock)
            {
                holdUntil[planetId] = now + HoldTicks;
                holdWhy[planetId] = why;
            }
        }

        /// <summary>Main thread, start of every tick (MainManager.SetFactories): the combat-stat scan every 60 ticks.</summary>
        public static void Tick(long time)
        {
            if (!Enabled || time % ScanPeriod != 0) return;
            var ss = GameMain.data?.spaceSector?.skillSystem;
            var pool = ss?.combatStats;
            if (pool == null) return;
            statSigNext.Clear();
            var buf = pool.buffer;
            int cursor = pool.cursor;
            if (buf != null)
            {
                unchecked
                {
                    for (int i = 1; i < cursor && i < buf.Length; i++)
                    {
                        ref CombatStat c = ref buf[i];
                        if (c.id != i) continue;
                        int a = c.originAstroId;
                        if (!SpaceSector.IsPlanetAstro(a)) continue;
                        long h = statSigNext.TryGetValue(a, out long v) ? v : 17;
                        statSigNext[a] = h * 1000003L + (long)c.id * 131 + c.hp;
                    }
                }
            }
            foreach (var kv in statSigNext)
                if (!statSig.TryGetValue(kv.Key, out long old) || old != kv.Value) { Hold(kv.Key, time, "hit points changed"); HeldByDamage++; }
            // a planet whose stats all went away (repaired / destroyed) also changed
            foreach (var kv in statSig)
                if (!statSigNext.ContainsKey(kv.Key)) { Hold(kv.Key, time, "hit points changed"); HeldByDamage++; }
            var t = statSig; statSig = statSigNext; statSigNext = t;
        }

        /// <summary>Why <paramref name="f"/> must not freeze now (null = no combat). Main thread, per factory per tick.</summary>
        public static string Blocker(PlanetFactory f, long time)
        {
            if (!Enabled || f == null) return null;
            var es = f.enemySystem;
            if (es != null)
            {
                int b = es.bases?.count ?? 0, u = es.units?.count ?? 0, tu = es.turrets?.count ?? 0;
                if (b > 0 || u > 0 || tu > 0) { GroundBlocks++; return $"Dark Fog on the ground ({b} bases, {tu} turrets, {u} units)"; }
            }
            var ds = f.defenseSystem;
            if (ds != null && ds.engagingTurretTotalCount > 0)
            {
                Hold(f.planetId, time, "turrets engaged");
                HeldByTurrets++;
            }
            lock (holdLock)
            {
                if (holdUntil.Count == 0) return null;
                if (holdUntil.TryGetValue(f.planetId, out long until))
                {
                    if (time < until) return $"combat ({holdWhy[f.planetId]}, awake {until - time} more ticks)";
                    holdUntil.Remove(f.planetId); holdWhy.Remove(f.planetId);
                }
            }
            return null;
        }

        public static string Report()
        {
            int n; lock (holdLock) n = holdUntil.Count;
            return $"combat: keep awake {(Enabled ? "on" : "off")}, hold {HoldTicks} ticks, planets held now {n}; holds by turrets {HeldByTurrets}, assaults {HeldByAssault}, hit points {HeldByDamage}; ground-Dark-Fog checks failing {GroundBlocks}";
        }

        /// <summary>A lancer assault is launched at a planet (space Dark Fog attack wave).</summary>
        [HarmonyPostfix, HarmonyPatch(typeof(EnemyDFHiveSystem), nameof(EnemyDFHiveSystem.LaunchLancerAssault))]
        static void AfterLancerAssault(int targetAstroId)
        {
            if (!Enabled || !SpaceSector.IsPlanetAstro(targetAstroId)) return;
            Hold(targetAstroId, GameMain.gameTick, "lancer assault launched at it");
            HeldByAssault++;
        }
    }
}
