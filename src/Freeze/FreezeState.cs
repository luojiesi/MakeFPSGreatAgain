using HarmonyLib;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

// PlanetFreeze fork: the frozen state survives save / load.
//
// File: <BepInEx config>\PlanetFreeze\state-<galaxy seed>-<gameTick>.pfz (or FreezeStateFile). Named by seed and tick, not
// by save name: autosaves are written as _autosave_tmp_ and renamed (GameSave.AutoSave), saves get copied and renamed by
// players and tools, and the only thing that proves a state belongs to a loaded game is that it was written at exactly the
// tick the save holds. The newest 20 files per seed are kept.
// Written in a postfix of GameSave.SaveCurrentGame (manual saves, AutoSave, AutoSaveAfterErrored and SaveAsLastExit all
// call it) when it returned true. Saves happen between logic frames, so GameMain.gameTick is the last simulated tick T
// and the in-memory state is the state after T: exactly what the save holds.
// Read on the first logic tick after GameMain.Begin (GameMain.FixedUpdate increments timei before the frame, so that tick
// is T + 1). Only frozen factories are stored; each is restored only if its planet, entity / prebuild counts, station
// signature, slot layout and history signatures still match and it is still a candidate; anything else measures as usual.
namespace PlanetFreeze
{
    public static class FreezeState
    {
        public const int Magic = 0x535A4650;   // "PFZS"
        public const int Version = 11, OldestVersion = 10;   // 10 (1.2.0): launcher state (FactoryManager.WriteState, core IOVersion 10); 11 (1.4.0): boxes (a planet without boxes still restores from a version 10 file)
        public const int KeepFiles = 20;

        /// <summary>Config FreezeStateFile: write / read exactly this file (debug).</summary>
        public static string StateFile = "";
        /// <summary>Config FreezeStateIgnoreTick: accept a state file written at another tick (debug only: the stocks differ).</summary>
        public static bool IgnoreTick;
        /// <summary>For tests: directory instead of BepInEx\config\PlanetFreeze.</summary>
        public static string DirectoryOverride;

        internal static bool LoadPending;
        public static string LastWrite = "", LastRead = "";
        public static int LastRestored, LastRejected;
        public static string LastRejectReasons = "";

        static string Dir => DirectoryOverride ?? Path.Combine(BepInEx.Paths.ConfigPath, "PlanetFreeze");
        static long Seed => GameMain.data?.gameDesc?.galaxySeed ?? 0;

        public static string PathFor(long tick) => !string.IsNullOrEmpty(StateFile) ? StateFile : Path.Combine(Dir, $"state-{Seed}-{tick}.pfz");

        [HarmonyPostfix, HarmonyPatch(typeof(GameSave), nameof(GameSave.SaveCurrentGame))]
        static void AfterSave(bool __result)
        {
            if (__result && FreezeManager.Mode != FreezeMode.Off) TryWrite(GameMain.gameTick, out _);
        }

        // GameMain.Begin also runs for the title-screen demo galaxy: no state for that one (it logged "other galaxy" before the real load)
        internal static void OnGameBegin() => LoadPending = !DSPGame.IsMenuDemo;

        /// <summary>Writes the frozen factories' state for tick <paramref name="tick"/>. Never throws.</summary>
        public static bool TryWrite(long tick, out string path)
        {
            path = "";
            try
            {
                path = PathFor(tick);
                string dir = Path.GetDirectoryName(Path.GetFullPath(path));
                Directory.CreateDirectory(dir);
                var list = MainManager.Factories.Where(m => m.Mode == FactoryMode.Frozen && m.Core?.NumCount != null).ToList();
                using (var ms = new MemoryStream())
                {
                    using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
                    {
                        w.Write(Magic); w.Write(Version); w.Write(Seed); w.Write(tick); w.Write(MainManager.Factories.Count); w.Write(list.Count);
                        foreach (var m in list)
                        {
                            byte[] rec;
                            using (var rs = new MemoryStream())
                            {
                                using (var rw = new BinaryWriter(rs)) m.WriteState(rw, tick);
                                rec = rs.ToArray();
                            }
                            w.Write(m.Index); w.Write(rec.Length); w.Write(rec);
                        }
                        w.Write(Magic);
                    }
                    // checksum over everything before it: a damaged file is ignored as a whole (a garbled record could
                    // otherwise pass the per-factory checks with wrong rates)
                    byte[] body = ms.ToArray();
                    using (var w2 = new BinaryWriter(ms, System.Text.Encoding.UTF8, true)) { ms.Seek(0, SeekOrigin.End); w2.Write(Fnv(body, body.Length)); }
                    string tmp = path + ".tmp";
                    File.WriteAllBytes(tmp, ms.ToArray());
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(tmp, path);
                }
                LastWrite = $"{list.Count} frozen factories at tick {tick} -> {path}";
                if (string.IsNullOrEmpty(StateFile)) Prune(dir);
                return true;
            }
            catch (Exception e)
            {
                LastWrite = "write failed: " + e.Message;
                Log.Warn("PlanetFreeze: state file not written: " + e.Message);
                return false;
            }
        }

        static ulong Fnv(byte[] b, int n)
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < n; i++) { h ^= b[i]; h *= 1099511628211UL; }
            return h;
        }

        static void Prune(string dir)
        {
            try
            {
                var files = new DirectoryInfo(dir).GetFiles($"state-{Seed}-*.pfz").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
                for (int i = KeepFiles; i < files.Count; i++) files[i].Delete();
            }
            catch { }
        }

        /// <summary>First logic tick after a load (managers exist, history signature updated): restore what matches. Never throws.</summary>
        internal static void RestorePending(long time)
        {
            LoadPending = false;
            LastRestored = 0; LastRejected = 0; LastRejectReasons = "";
            long tick = time - 1;
            string path = PathFor(tick);
            try
            {
                if (!File.Exists(path))
                {
                    if (!IgnoreTick || !string.IsNullOrEmpty(StateFile) || !Directory.Exists(Dir)) { LastRead = "no state file for tick " + tick; return; }
                    var newest = new DirectoryInfo(Dir).GetFiles($"state-{Seed}-*.pfz").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                    if (newest == null) { LastRead = "no state file"; return; }
                    path = newest.FullName;
                }
                byte[] data = File.ReadAllBytes(path);
                if (data.Length < 16 || BitConverter.ToUInt64(data, data.Length - 8) != Fnv(data, data.Length - 8)) throw new InvalidDataException("checksum (damaged file)");
                var records = new List<KeyValuePair<int, byte[]>>();
                long fileTick;
                using (var r = new BinaryReader(new MemoryStream(data)))
                {
                    if (r.ReadInt32() != Magic) throw new InvalidDataException("not a PlanetFreeze state file");
                    int ver = r.ReadInt32();
                    if (ver < OldestVersion || ver > Version) throw new InvalidDataException("version " + ver + " (expected " + Version + ")");
                    long seed = r.ReadInt64();
                    fileTick = r.ReadInt64();
                    r.ReadInt32();
                    int n = r.ReadInt32();
                    if (seed != Seed) throw new InvalidDataException($"other galaxy (seed {seed})");
                    if (n < 0 || n > 100000) throw new InvalidDataException("count " + n);
                    for (int i = 0; i < n; i++)
                    {
                        int index = r.ReadInt32(); int len = r.ReadInt32();
                        if (len < 0 || len > data.Length) throw new InvalidDataException("record length");
                        records.Add(new KeyValuePair<int, byte[]>(index, r.ReadBytes(len)));
                    }
                    if (r.ReadInt32() != Magic) throw new InvalidDataException("truncated");
                }
                if (fileTick != tick && !IgnoreTick)
                {
                    LastRead = $"state file is for tick {fileTick}, the game is at {tick}: ignored";
                    Log.Info("PlanetFreeze: " + LastRead);
                    return;
                }
                var reasons = new List<string>();
                foreach (var kv in records)
                {
                    string why = "no such factory";
                    bool ok = kv.Key >= 0 && kv.Key < MainManager.Factories.Count && MainManager.Factories[kv.Key].TryRestore(kv.Value, time, tick - fileTick, out why);
                    if (ok) LastRestored++;
                    else { LastRejected++; if (reasons.Count < 8) reasons.Add($"[{kv.Key}] {why}"); }
                }
                LastRejectReasons = string.Join("; ", reasons.ToArray());
                LastRead = $"{LastRestored} of {records.Count} frozen factories restored from {path}" + (fileTick != tick ? $" (written at tick {fileTick}, IgnoreTick)" : "");
                Log.Info("PlanetFreeze: " + LastRead);
            }
            catch (Exception e)
            {
                LastRead = $"state file ignored ({path}): {e.Message}";
                Log.Info("PlanetFreeze: " + LastRead);
            }
        }
    }
}
