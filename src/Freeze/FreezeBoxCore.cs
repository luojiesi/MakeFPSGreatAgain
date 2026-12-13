using System;
using System.Collections.Generic;
using System.IO;

// 1.4.0: storage boxes and fluid tanks (储物箱 / 储液罐) flow like towers. This file: the averaged flow per box and item,
// its exact carry and its state file form. No game types (the game side is FreezeBoxes.cs).
//
// A box flow is kept per (box stack or tank, item), never pooled with the towers: a tower pool hands one tower's shortfall
// to its twins, which the game does through belts and drones; boxes do not share.
namespace PlanetFreeze
{
    public sealed partial class FreezeCore
    {
        /// <summary>Key of a box flow: unit (storage id of the bottom box of a stack, or tank id | <see cref="TankFlag"/>) and item.</summary>
        public const int TankFlag = 1 << 30;
        public static long BoxKey(int unit, int item) => ((long)unit << 32) | (uint)item;
        public static int BoxUnit(long key) => (int)(key >> 32);
        public static int BoxItem(long key) => (int)(key & 0xFFFFFFFFL);
        public static string BoxText(long key) =>
            ((BoxUnit(key) & TankFlag) != 0 ? "tank " + (BoxUnit(key) & ~TankFlag) : "box " + BoxUnit(key)) + " item " + BoxItem(key);

        public long[] BoxKeys;                      // the boxes the measured windows moved (net change not 0); null = none
        public long[] NumBox, NumBoxInc;            // summed change of count / points over the K windows (per Den ticks)
        public long[] AccBox, AccBoxInc;            // exact carries
        /// <summary>No window moved the box the other way: a real fill / drain, not the jitter of a box goods only pass through.</summary>
        public bool[] BoxSteady;
        /// <summary>Version of the state file this core was read from (0 = measured in this session).</summary>
        public int FileVersion;

        /// <summary>Freeze(): the box numerators of the windows in <see cref="Recent"/>.</summary>
        void FreezeBoxes()
        {
            BoxKeys = null; NumBox = NumBoxInc = AccBox = AccBoxInc = null; BoxSteady = null;
            Dictionary<long, long> sum = null, inc = null;
            HashSet<long> up = null, down = null;
            foreach (var r in Recent)
            {
                if (r.BoxCount == null) continue;
                if (sum == null) { sum = new Dictionary<long, long>(); inc = new Dictionary<long, long>(); up = new HashSet<long>(); down = new HashSet<long>(); }
                foreach (var kv in r.BoxCount)
                {
                    sum.TryGetValue(kv.Key, out long v); sum[kv.Key] = v + kv.Value;
                    if (kv.Value > 0) up.Add(kv.Key); else if (kv.Value < 0) down.Add(kv.Key);
                }
                if (r.BoxInc != null) foreach (var kv in r.BoxInc) { inc.TryGetValue(kv.Key, out long v); inc[kv.Key] = v + kv.Value; }
            }
            if (sum == null) return;
            var keys = new List<long>();
            foreach (var kv in sum) if (kv.Value != 0) keys.Add(kv.Key);
            if (keys.Count == 0) return;
            keys.Sort();
            int n = keys.Count;
            BoxKeys = keys.ToArray(); BoxSteady = new bool[n];
            NumBox = new long[n]; NumBoxInc = new long[n]; AccBox = new long[n]; AccBoxInc = new long[n];
            for (int i = 0; i < n; i++)
            {
                long k = BoxKeys[i];
                NumBox[i] = sum[k];
                inc.TryGetValue(k, out long p);
                NumBoxInc[i] = NumBox[i] > 0 ? Math.Max(0, p) : 0;   // items that leave take the box's own points
                BoxSteady[i] = !(up.Contains(k) && down.Contains(k));
            }
        }

        /// <summary>Box flow <paramref name="i"/> over <paramref name="ticks"/> ticks: exactly what the same number of single ticks would give.</summary>
        public long BoxStep(int i, long ticks, out long points)
        {
            points = NumBoxInc[i] != 0 ? Carry(ref AccBoxInc[i], NumBoxInc[i] * ticks, Den) : 0;
            return Carry(ref AccBox[i], NumBox[i] * ticks, Den);
        }

        static void W(BinaryWriter w, Dictionary<long, long> d)
        {
            w.Write(d?.Count ?? -1);
            if (d != null) foreach (var kv in d) { w.Write(kv.Key); w.Write(kv.Value); }
        }

        static Dictionary<long, long> RDict(BinaryReader r)
        {
            int n = Len(r);
            if (n < 0) return null;
            var d = new Dictionary<long, long>();
            for (int i = 0; i < n; i++) { long k = r.ReadInt64(); d[k] = r.ReadInt64(); }
            return d;
        }

        void WriteBoxes(BinaryWriter w)
        {
            W(w, BoxKeys); W(w, NumBox); W(w, NumBoxInc); W(w, AccBox); W(w, AccBoxInc); W(w, BoxSteady);
            foreach (var r in Recent) { W(w, r.BoxCount); W(w, r.BoxInc); }
        }

        void ReadBoxes(BinaryReader r)
        {
            BoxKeys = RL(r); NumBox = RL(r); NumBoxInc = RL(r); AccBox = RL(r); AccBoxInc = RL(r); BoxSteady = RB(r);
            int n = BoxKeys?.Length ?? -1;
            foreach (var a in new Array[] { NumBox, NumBoxInc, AccBox, AccBoxInc, BoxSteady })
                if ((a?.Length ?? -1) != n) throw new InvalidDataException("box arrays");
            foreach (var w in Recent) { w.BoxCount = RDict(r); w.BoxInc = RDict(r); }
        }
    }
}
