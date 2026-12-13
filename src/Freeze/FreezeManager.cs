using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;

// PlanetFreeze fork: configuration, public query / diagnostics API, runtime setters, PlanetMiner hook.
namespace PlanetFreeze
{
    /// <summary>One row of <see cref="FreezeManager.GetDiagnostics"/>.</summary>
    public sealed class FactoryFreezeInfo
    {
        public int FactoryIndex;
        public int PlanetId;
        public string PlanetName;
        public string Mode;
        public long TicksNormal, TicksMeasuring, TicksFrozen;
        public long ModeSince;
        public int Freezes, MeasureRestarts, QuickFreezes;
        public Dictionary<string, int> Wakes = new Dictionary<string, int>();
        public string LastWake;
        public int WindowIndex, TickInWindow;
        public string LastUnstable;
        public int Slots;
        /// <summary>Frozen only: item id -> averaged non-transport station flow per minute (all stations), largest first.</summary>
        public List<KeyValuePair<int, double>> TopItemsPerMinute = new List<KeyValuePair<int, double>>();
        public long FrozenHashPerMinute;
        public bool MatrixLimited, HasReceivers;
        /// <summary>1.2.0: EM-rail ejectors / vertical launching silos on the planet.</summary>
        public bool HasEjectors, HasSilos;
        /// <summary>1.2.0: frozen = the replayed launch rates (sails per orbit, rockets a minute); measuring = the finished windows' launches a minute.</summary>
        public string Launches = "";
        /// <summary>1.2.0: sails / rockets the frozen replay launched for this planet since the game started.</summary>
        public long SailsReplayed, RocketsReplayed;
        /// <summary>Why the factory is simulated now (empty when frozen).</summary>
        public string ActiveReason = "";
        public string BlockedPools = "";   // pools blocked, not waking (model G)
        public int RestoredFromFile;
        public int QuickTried, QuickFailed;
        public int MaxTicksMult = 1, NoisyFreezes;   // 1.3.2
        public string LastQuickFail;
        public int EntityCount, InserterCount;
        public int WindowTicks, FailStreak;        // current window length (adaptive) and failed comparisons in a row
        public bool LowFlowFreeze;
        /// <summary>
        /// Mass balance of the windows (0.9.3): frozen = at freeze time (or restore), measuring = the last test; the worst item
        /// (taken from the towers, consumed, produced, piled up, tolerance), "" = nothing to test. BalanceOk = within tolerance.
        /// </summary>
        public string BalanceWorst = "";
        public bool BalanceOk = true;
        /// <summary>Frozen: blocked share b, starved share s this tick, and the average activity loss 1 - (1-b)(1-s) since the freeze.</summary>
        public double ThrottleB, ThrottleS, ThrottleAvgLoss;
        /// <summary>Frozen: P / P_b / N / N_s and the largest blocked / starved slots this tick.</summary>
        public string ThrottleFlows = "", ThrottleTop = "";
        /// <summary>Measuring: slow-measuring period (0 = every tick) and failed comparisons in a row.</summary>
        public int SlowPeriod, UnstableFails;
        /// <summary>The last few wakes, newest last (reason, tick, station, slot, item, count / max, rate, class).</summary>
        public List<string> LastWakes = new List<string>();
        /// <summary>1.4.0: box stacks and tanks measured / replayed (0 = none); frozen: how many box flows move.</summary>
        public int BoxUnits, BoxFlows;
        /// <summary>Measuring: the two worst comparisons of the last stability check (item, the two window sums, tolerance).</summary>
        public List<string> WorstItems = new List<string>();
    }

    public static class FreezeManager
    {
        public static FreezeMode Mode { get; private set; } = FreezeMode.Off;
        /// <summary>Config FreezeSlowPath: run the unoptimised code (comparison / debugging); results are identical.</summary>
        public static bool SlowPath;

        // ---- shadow validation (ShadowLogic.cs)
        /// <summary>Config FreezeShadow: factories that would freeze stay simulated; the model variants run on virtual stocks.</summary>
        public static bool Shadow { get; private set; }
        public static char[] ShadowVariantList { get; private set; } = { 'E', 'G' };
        /// <summary>Config FreezeDysonLog: one log line per sphere with receivers every 600 ticks (request, generation, response).</summary>
        public static bool DysonLog;

        public static string SetShadow(bool on, string variants)
        {
            InitShadow(on, variants);
            SyncConfig();
            return $"FreezeShadow={Shadow} FreezeShadowVariants={new string(ShadowVariantList)}";
        }

        /// <summary>Sets shadow mode and variants without writing the config (start-up).</summary>
        public static void InitShadow(bool on, string variants)
        {
            Shadow = on;
            if (variants != null)
            {
                var list = new List<char>();
                foreach (var part in variants.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    char ch = char.ToUpperInvariant(part.Trim()[0]);
                    if (ch >= 'A' && ch <= 'H' && !list.Contains(ch)) list.Add(ch);
                }
                if (list.Count > 0) ShadowVariantList = list.ToArray();
            }
            Interlocked.Increment(ref configSerial);
        }

        /// <summary>FreezeModel A..E of the non-shadow path.</summary>
        public static string SetModel(string model)
        {
            if (string.IsNullOrEmpty(model) || !Enum.TryParse(model.Trim().ToUpperInvariant(), out FreezeModel m)) throw new ArgumentException("FreezeModel must be A .. H");
            var o = Options.Clone(); o.Model = m;
            Configure(Mode, PlanetsText, o);
            SyncConfig();
            return OptionsText();
        }

        public static void ShadowReset()
        {
            foreach (var m in MainManager.Factories.ToArray()) { m.FlushShadows(); foreach (var a in m.ShadowAccs.Values) a.Clear(); }
        }

        static double Ratio(double model, double real) => real != 0 ? model / real : (model == 0 ? 1 : double.PositiveInfinity);

        /// <summary>Per variant: galaxy model / real per item, hash, receiver request, levels, wakes; the worst five planets.</summary>
        public static string ShadowReport(int topItems = 10)
        {
            var mgrs = MainManager.Factories.ToArray();
            foreach (var m in mgrs) m.FlushShadows();
            var sb = new StringBuilder();
            sb.AppendLine($"shadow {(Shadow ? "on" : "off")}, variants {new string(ShadowVariantList)}, tick {GameMain.gameTick}; ratios are model / real (1 = the model reproduces the simulation)");
            int[] named = { 6006, 1122, 1208, 1121 };
            int[] perMin = { 6006, 1122, 1208, 1121, 1120 };   // 宇宙矩阵, 反物质, 临界光子, 重氢, 氢: absolute numbers a minute
            foreach (char v in ShadowVariantList)
            {
                var prod = new Dictionary<int, double[]>(); var flow = new Dictionary<int, double[]>();
                double mh = 0, rh = 0, mq = 0, rq = 0, lv = 0, act = 0; long lmax = 0, ls = 0, ticks = 0; var wakes = new int[WakeReasons.Count];
                var worst = new List<KeyValuePair<double, string>>();
                var pmP = new double[perMin.Length, 2]; var pmC = new double[perMin.Length, 2]; double hashM = 0, hashR = 0, adaptSum = 0;
                long bigT = 0, bigDown = 0; var bigLines = new List<string>(); var dysonLines = new List<string>();
                foreach (var m in mgrs)
                {
                    if (!m.ShadowAccs.TryGetValue(v, out var a) || a.Ticks == 0) continue;
                    foreach (var kv in a.RealProd) { if (!prod.TryGetValue(kv.Key, out var x)) prod[kv.Key] = x = new double[2]; x[1] += kv.Value; }
                    foreach (var kv in a.ModelProd) { if (!prod.TryGetValue(kv.Key, out var x)) prod[kv.Key] = x = new double[2]; x[0] += kv.Value; }
                    foreach (var kv in a.RealFlow) { if (!flow.TryGetValue(kv.Key, out var x)) flow[kv.Key] = x = new double[2]; x[1] += kv.Value; }
                    foreach (var kv in a.ModelFlow) { if (!flow.TryGetValue(kv.Key, out var x)) flow[kv.Key] = x = new double[2]; x[0] += kv.Value; }
                    mh += a.ModelHash; rh += a.RealHash; mq += a.ModelReq; rq += a.RealReq; lv += a.LevelAbsSum; ls += a.LevelSamples; lmax = Math.Max(lmax, a.LevelMax);
                    act += a.ActivitySum; ticks += a.Ticks; adaptSum += a.AdaptSum;
                    // absolute rates a minute: each planet's own rate over its shadow ticks, summed over the planets
                    double perMinute = 3600.0 / a.Ticks;
                    for (int k = 0; k < perMin.Length; k++)
                    {
                        a.ModelProd.TryGetValue(perMin[k], out double mp); a.RealProd.TryGetValue(perMin[k], out double rp);
                        a.ModelCons.TryGetValue(perMin[k], out double mc); a.RealCons.TryGetValue(perMin[k], out double rc);
                        pmP[k, 0] += mp * perMinute; pmP[k, 1] += rp * perMinute; pmC[k, 0] += mc * perMinute; pmC[k, 1] += rc * perMinute;
                    }
                    hashM += a.ModelHash * perMinute; hashR += a.RealHash * perMinute;
                    int ins = SafeInserters(m.factory);
                    if (ins >= ReportBigSorters)
                    {
                        bigT += a.Ticks; bigDown += a.DownTicks;
                        int wsum = 0; for (int i = 0; i < WakeReasons.Count; i++) wsum += a.Wakes[i];
                        bigLines.Add($"{m.factory?.planetId} {SafeName(m.factory)} ({ins} sorters): would-be wakes {wsum}"
                            + (wsum > 0 ? " (" + string.Join(" ", Enum.GetValues(typeof(WakeReason)).Cast<WakeReason>().Where(r => a.Wakes[(int)r] > 0).Select(r => r + "=" + a.Wakes[(int)r])) + ")" : "")
                            + $", would-be frozen {(a.Ticks > 0 ? 1 - (double)a.DownTicks / a.Ticks : 0):0.###}" + (v == 'F' ? $", mean a {a.AdaptSum / a.Ticks:0.###}" : "")
                            + (a.LastWake.Length > 0 ? $", last {a.LastWake}" : "")
                            + "; worst station flow " + WorstFlowText(a, 3));
                    }
                    if (a.DysonChecks > 0 && a.Wakes[(int)WakeReason.Dyson] > 0)
                        dysonLines.Add($"{m.factory?.planetId} {SafeName(m.factory)}: Dyson {a.Wakes[(int)WakeReason.Dyson]} in {a.DysonChecks} checks, response seen {a.CoefMin:0.####}..{a.CoefMax:0.####}, reference now {a.CoefRef:0.####}" + (a.LastWake.StartsWith("Dyson") ? $", last {a.LastWake}" : ""));
                    for (int i = 0; i < WakeReasons.Count; i++) wakes[i] += a.Wakes[i];
                    // the planet's worst item: statistics production and station flow with at least 1 % of its largest
                    double big = 0; foreach (var x in a.RealProd.Values) big = Math.Max(big, Math.Abs(x)); foreach (var x in a.RealFlow.Values) big = Math.Max(big, Math.Abs(x));
                    double wErr = 0; string wTxt = "";
                    void Look(Dictionary<int, double> real, Dictionary<int, double> model, string kind)
                    {
                        foreach (var kv in real)
                        {
                            if (Math.Abs(kv.Value) < 0.01 * big) continue;
                            model.TryGetValue(kv.Key, out double mv);
                            double err = Math.Abs(Ratio(mv, kv.Value) - 1);
                            if (err > wErr) { wErr = err; wTxt = $"{kind} item {kv.Key}: {Ratio(mv, kv.Value):0.###}"; }
                        }
                    }
                    Look(a.RealProd, a.ModelProd, "produced");
                    Look(a.RealCons, a.ModelCons, "consumed");
                    Look(a.RealFlow, a.ModelFlow, "station flow");
                    if (a.RealHash > 0 && Math.Abs(a.ModelHash / a.RealHash - 1) > wErr) { wErr = Math.Abs(a.ModelHash / a.RealHash - 1); wTxt = $"hash: {a.ModelHash / a.RealHash:0.###}"; }
                    worst.Add(new KeyValuePair<double, string>(wErr, $"{m.factory?.planetId} {SafeName(m.factory)}: {wTxt} (activity {a.ActivitySum / a.Ticks:0.###}, wakes {string.Join(",", a.Wakes)}" + (a.LastWake.Length > 0 ? $", last {a.LastWake}" : "") + ")"));
                }
                sb.AppendLine($"== variant {v}: {ticks} factory ticks; hash {Ratio(mh, rh):0.####}; receiver request {Ratio(mq, rq):0.####}; mean activity {(ticks > 0 ? act / ticks : 0):0.###}; level |model - real| mean {(ls > 0 ? lv / ls : 0):0.#} max {lmax}; would-be wakes "
                    + string.Join(" ", Enum.GetValues(typeof(WakeReason)).Cast<WakeReason>().Where(r => wakes[(int)r] > 0).Select(r => r + "=" + wakes[(int)r])));
                sb.AppendLine($"   big planets (>= {ReportBigSorters} sorters): would-be frozen share (time-weighted) {(bigT > 0 ? 1 - (double)bigDown / bigT : 0):0.####} over {bigLines.Count} planets" + (v == 'F' && ticks > 0 ? $"; mean a {adaptSum / ticks:0.###}" : ""));
                foreach (var line in bigLines) sb.AppendLine("     " + line);
                foreach (var line in dysonLines) sb.AppendLine("   receivers: " + line);
                sb.Append("   a minute, real / model: hash " + $"{hashR:0} / {hashM:0}");
                string[] nm = { "宇宙矩阵", "反物质", "临界光子", "重氢", "氢" };
                for (int k = 0; k < perMin.Length; k++)
                    sb.Append($"; {nm[k]} {perMin[k]} made {pmP[k, 1]:0.#} / {pmP[k, 0]:0.#}, used {pmC[k, 1]:0.#} / {pmC[k, 0]:0.#}");
                sb.AppendLine();
                var top = prod.Where(kv => kv.Value[1] > 0).OrderByDescending(kv => kv.Value[1]).Take(topItems).Select(kv => kv.Key).ToList();
                foreach (int id in named) if (prod.ContainsKey(id) && !top.Contains(id)) top.Add(id);
                sb.AppendLine("   produced (statistics): " + string.Join(", ", top.Select(id => $"{id} {Ratio(prod[id][0], prod[id][1]):0.###}")));
                var topF = flow.OrderByDescending(kv => Math.Abs(kv.Value[1])).Take(topItems).Select(kv => kv.Key).ToList();
                sb.AppendLine("   station flow: " + string.Join(", ", topF.Select(id => $"{id} {Ratio(flow[id][0], flow[id][1]):0.###}")));
                foreach (var w in worst.OrderByDescending(x => x.Key).Take(5)) sb.AppendLine("   worst: " + w.Value);
            }
            return sb.ToString();
        }

        /// <summary>
        /// Start of task 1301: the receivers' requests of this tick are complete and not yet scaled by the response.
        /// Records them for Measuring / Shadow receiver factories; FreezeDysonLog logs the spheres every 600 ticks.
        /// </summary>
        public static void CaptureReceiverRequests()
        {
            var list = MainManager.Factories;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (!m.HasReceivers) continue;
                if (m.IsActive && (m.Mode == FactoryMode.Measuring || m.Mode == FactoryMode.Shadow)) m.MeasuredReceiverReq = m.ReceiverRequest();
                DysonSphere rs = null;
                try { rs = m.factory?.dysonSphere; } catch { }
                if (rs != null) { m.RespAt1301 = rs.energyRespCoef; m.GenAt1301 = rs.energyGenCurrentTick; m.RespTick = GameMain.gameTick; }
            }
            if (!DysonLog || GameMain.gameTick % 600 != 0) return;
            var spheres = new Dictionary<DysonSphere, StringBuilder>();
            var idleAdd = new Dictionary<DysonSphere, long>();
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (!m.HasReceivers || m.factory == null) continue;
                DysonSphere sph = null;
                try { sph = m.factory.dysonSphere; } catch { }
                if (sph == null) continue;
                if (!spheres.TryGetValue(sph, out var sb)) spheres[sph] = sb = new StringBuilder();
                // the game's own request of this planet: upstream's per-factory record of RequestDysonSpherePower /
                // _power_gen_gamma_parallel (this tick if simulated; if idle, what DysonIdleTick adds at the statistics step)
                if (m.Mode == FactoryMode.Frozen && m.Core != null && m.Core.Den > 0)
                    sb.Append($" [{m.factory.planetId} {SafeName(m.factory)} Frozen req {m.Core.NumDysonReq / m.Core.Den} (average, added at frame begin)]");
                else if (m.IsActive)
                    sb.Append($" [{m.factory.planetId} {SafeName(m.factory)} {m.Mode} req {m.EnergyReqCurrentTick} (game; from the receivers {m.ReceiverRequest()})]");
                else
                {
                    sb.Append($" [{m.factory.planetId} {SafeName(m.factory)} {m.Mode} idle req {m.EnergyReqCurrentTick} (game, replayed after this log)]");
                    idleAdd.TryGetValue(sph, out long ia); idleAdd[sph] = ia + m.EnergyReqCurrentTick;
                }
            }
            foreach (var kv in spheres)
            {
                idleAdd.TryGetValue(kv.Key, out long ia);
                Log.Info($"PlanetFreeze dyson @{GameMain.gameTick}: star {kv.Key.starData?.index} request {kv.Key.energyReqCurrentTick}" + (ia != 0 ? $" + idle replay {ia} = {kv.Key.energyReqCurrentTick + ia}" : "")
                    + $" generation {kv.Key.energyGenCurrentTick} response {kv.Key.energyRespCoef:0.####}:{kv.Value}");
            }
        }
        public static readonly HashSet<int> Planets = new HashSet<int>();

        // ---- 1.3.3: FreezeExcludePlanets (blacklist): planet ids or names as the game shows them, never frozen
        static volatile HashSet<int> excludeIds = new HashSet<int>();
        static volatile HashSet<string> excludeNames = new HashSet<string>();
        public static string ExcludeText { get; private set; } = "";

        static string NormName(string n) => string.IsNullOrEmpty(n) ? "" : new string(n.Where(ch => !char.IsWhiteSpace(ch)).ToArray()).ToLowerInvariant();

        /// <summary>Comma / semicolon / newline separated planet ids or names (e.g. "103, 毕宿六 - 5号星"); spaces and case ignored.</summary>
        public static void SetExclude(string text)
        {
            var ids = new HashSet<int>(); var names = new HashSet<string>();
            foreach (string raw in (text ?? "").Split(new[] { ',', ';', '\n', '\r', '，', '；' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = raw.Trim();
                if (t.Length == 0) continue;
                if (int.TryParse(t, out int id)) ids.Add(id); else names.Add(NormName(t));
            }
            excludeIds = ids; excludeNames = names;
            ExcludeText = text ?? "";
            if (ids.Count + names.Count > 0) Log.Info($"PlanetFreeze: FreezeExcludePlanets = {ids.Count} ids, {names.Count} names ({ExcludeText})");
        }

        /// <summary>The planet is on FreezeExcludePlanets (by id, shown name or original name).</summary>
        public static bool IsExcluded(PlanetData p)
        {
            if (p == null) return false;
            var ids = excludeIds; var names = excludeNames;
            if (ids.Count == 0 && names.Count == 0) return false;
            if (ids.Contains(p.id)) return true;
            if (names.Count == 0) return false;
            string d = null, n = null;
            try { d = p.displayName; } catch { }
            try { n = p.name; } catch { }
            // cached per planet while the list and the planet's names stay the same (no string work every tick)
            if (excludeCache.TryGetValue(p.id, out var c) && ReferenceEquals(c.Names, names) && ReferenceEquals(c.D, d) && ReferenceEquals(c.N, n)) return c.Hit;
            bool hit = names.Contains(NormName(d)) || names.Contains(NormName(n));
            excludeCache[p.id] = new ExcludeHit { Names = names, D = d, N = n, Hit = hit };
            return hit;
        }

        sealed class ExcludeHit { public HashSet<string> Names; public string D, N; public bool Hit; }
        static readonly Dictionary<int, ExcludeHit> excludeCache = new Dictionary<int, ExcludeHit>();
        public static string PlanetsText { get; private set; } = "";
        public static FreezeOptions Options { get; private set; } = new FreezeOptions();

        /// <summary>Bumped by every configuration change; each factory compares it on the next tick and re-measures.</summary>
        public static int ConfigSerial => configSerial;
        static int configSerial;

        // ------------------------------------------------------------------ wake requests (1.0.2)

        static readonly Dictionary<int, string> wakeRequests = new Dictionary<int, string>();

        /// <summary>
        /// Asks the factory of <paramref name="planetId"/> to measure from scratch at its next tick: a frozen factory wakes
        /// (as a Layout wake, so no quick refreeze on the old rates), a measuring one restarts its windows. For tools that
        /// change a planet without building anything - e.g. clearing a jammed belt - whose effect a frozen replay would
        /// otherwise hide until the next periodic wake. Any thread; cheap; repeated requests before the tick merge.
        /// </summary>
        public static string RequestWake(int planetId, string note = null)
        {
            lock (wakeRequests) wakeRequests[planetId] = string.IsNullOrEmpty(note) ? "wake requested" : note;
            return $"planet {planetId}: re-measure requested";
        }

        internal static string TakeWakeRequest(int planetId)
        {
            lock (wakeRequests)
            {
                if (wakeRequests.Count == 0 || !wakeRequests.TryGetValue(planetId, out string n)) return null;
                wakeRequests.Remove(planetId);
                return n;
            }
        }

        /// <summary>Bumped by every tech unlock (GameHistoryData.NotifyTechUnlock); diagnostics only since 0.7.7.2.</summary>
        public static int TechSerial => techSerial;
        static int techSerial;

        // ------------------------------------------------------------------ configuration

        public static void Configure(FreezeMode mode, string planets, FreezeOptions options)
        {
            Mode = mode;
            ParsePlanets(planets);
            var o = options.Clone();
            o.Sanitize();
            Options = o;
            Interlocked.Increment(ref configSerial);
        }

        static void ParsePlanets(string text)
        {
            Planets.Clear();
            var parts = (text ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var kept = new List<string>();
            foreach (var p in parts)
                if (int.TryParse(p.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int id) && Planets.Add(id)) kept.Add(id.ToString(CultureInfo.InvariantCulture));
            PlanetsText = string.Join(",", kept.ToArray());
        }

        public static bool TryParseMode(string s, out FreezeMode mode)
        {
            mode = FreezeMode.Off;
            if (string.IsNullOrEmpty(s)) return false;
            foreach (FreezeMode m in Enum.GetValues(typeof(FreezeMode)))
                if (string.Equals(m.ToString(), s.Trim(), StringComparison.OrdinalIgnoreCase)) { mode = m; return true; }
            return false;
        }

        // ------------------------------------------------------------------ runtime setters (call between ticks, e.g. from LiveControl)

        /// <summary>FreezeMode = Off | Listed | Auto. Affected factories go back to Measuring (or Normal) on the next tick.</summary>
        public static string SetMode(string mode)
        {
            if (!TryParseMode(mode, out var m)) throw new ArgumentException("FreezeMode must be Off, Listed or Auto");
            Configure(m, PlanetsText, Options);
            SyncConfig();
            return "FreezeMode = " + Mode;
        }

        /// <summary>FreezePlanets = comma list of planet ids (used by FreezeMode Listed).</summary>
        public static string SetPlanets(string planets)
        {
            Configure(Mode, planets, Options);
            SyncConfig();
            return "FreezePlanets = " + PlanetsText;
        }

        /// <summary>
        /// One numeric option: WindowTicks, StableWindows, AbsTol, RelTol, SlackTicks, MaxTicks (with or without the
        /// "Freeze" prefix). Every candidate factory re-measures.
        /// </summary>
        public static string SetOption(string name, double value)
        {
            var o = Options.Clone();
            string n = (name ?? "").Trim();
            if (n.StartsWith("Freeze", StringComparison.OrdinalIgnoreCase)) n = n.Substring(6);
            switch (n.ToLowerInvariant())
            {
                case "windowticks": o.WindowTicks = (int)value; break;
                case "stablewindows": o.StableWindows = (int)value; break;
                case "abstol": o.AbsTol = (long)value; break;
                case "reltol": o.RelTol = value; break;
                case "planetreltol": o.PlanetRelTol = value; break;
                case "trendtol": o.TrendTol = value; break;
                case "slackticks": o.SlackTicks = (int)value; break;
                case "regimeticks": o.RegimeTicks = (int)value; break;
                case "growafter": o.GrowAfter = (int)value; break;
                case "maxwindowmult": o.MaxWindowMult = (int)value; break;
                case "lowflowpermin": o.LowFlowPerMin = value; break;
                case "throttlewake": o.ThrottleWake = value; break;
                case "throttleavgwake": o.ThrottleAvgWake = value; break;
                case "unstableafter": o.UnstableAfter = (int)value; break;
                case "unstablen": o.UnstableN = (int)value; break;
                case "quickrefreeze": o.QuickRefreeze = value != 0; break;
                case "rayreceivers": o.RayReceivers = value != 0; break;
                case "dysontol": o.DysonTol = value; break;
                case "criticalminshare": o.CriticalMinShare = value; break;
                case "catchup": o.CatchUp = value != 0; break;
                case "dsigma": o.DSigma = value; break;
                case "maxticks": o.MaxTicks = (int)value; break;
                case "adaptstep": o.AdaptStep = value; break;
                case "adaptticks": o.AdaptTicks = (int)value; break;
                case "adaptmax": o.AdaptMax = value; break;
                case "adaptwakelow": o.AdaptWakeLow = value; break;
                case "balancereltol": o.BalanceRelTol = value; break;
                case "balanceabspermin": o.BalanceAbsPerMin = value; break;
                case "balancegate": o.BalanceGate = value != 0; break;
                case "launchers": o.Launchers = value != 0; break;
                case "maxticksbackoff": o.MaxTicksBackoff = (int)value; break;
                case "recoverwake": o.RecoverWake = value != 0; break;
                case "noisyreltol": o.NoisyRelTol = value; break;
                case "boxes": o.Boxes = value != 0; break;
                case "boxwakeminticks": o.BoxWakeMinTicks = (int)value; break;
                default: throw new ArgumentException("unknown option " + name + " (WindowTicks, StableWindows, AbsTol, RelTol, PlanetRelTol, TrendTol, SlackTicks, MaxTicks, RegimeTicks, GrowAfter, MaxWindowMult, LowFlowPerMin, ThrottleWake, ThrottleAvgWake, UnstableAfter, UnstableN, QuickRefreeze, RayReceivers, Launchers, DysonTol, CriticalMinShare, CatchUp, DSigma, BalanceRelTol, BalanceAbsPerMin, BalanceGate, MaxTicksBackoff, NoisyRelTol, RecoverWake, Boxes, BoxWakeMinTicks)");
            }
            Configure(Mode, PlanetsText, o);
            SyncConfig();
            return OptionsText();
        }

        /// <summary>Every candidate factory starts measuring again (frozen ones count a Config wake).</summary>
        public static void RemeasureAll() => Interlocked.Increment(ref configSerial);

        public static string OptionsText() =>
            $"FreezeMode={Mode} FreezePlanets=[{PlanetsText}] WindowTicks={Options.WindowTicks} StableWindows={Options.StableWindows} " +
            $"AbsTol={Options.AbsTol} RelTol={Options.RelTol.ToString(CultureInfo.InvariantCulture)} PlanetRelTol={Options.PlanetRelTol.ToString(CultureInfo.InvariantCulture)} TrendTol={Options.TrendTol.ToString(CultureInfo.InvariantCulture)} SlackTicks={Options.SlackTicks} MaxTicks={Options.MaxTicks} " +
            $"RegimeTicks={Options.RegimeTicks} GrowAfter={Options.GrowAfter} MaxWindowMult={Options.MaxWindowMult} LowFlowPerMin={Options.LowFlowPerMin.ToString(CultureInfo.InvariantCulture)} " +
            $"ThrottleWake={Options.ThrottleWake.ToString(CultureInfo.InvariantCulture)} ThrottleAvgWake={Options.ThrottleAvgWake.ToString(CultureInfo.InvariantCulture)} UnstableAfter={Options.UnstableAfter} UnstableN={Options.UnstableN} QuickRefreeze={Options.QuickRefreeze} RayReceivers={Options.RayReceivers} Launchers={Options.Launchers} DysonTol={Options.DysonTol.ToString(CultureInfo.InvariantCulture)} CriticalMinShare={Options.CriticalMinShare.ToString(CultureInfo.InvariantCulture)} " +
            $"FreezeModel={Options.Model} CatchUp={Options.CatchUp} DSigma={Options.DSigma.ToString(CultureInfo.InvariantCulture)} " +
            $"AdaptStep={Options.AdaptStep.ToString(CultureInfo.InvariantCulture)} AdaptTicks={Options.AdaptTicks} AdaptMax={Options.AdaptMax.ToString(CultureInfo.InvariantCulture)} AdaptWakeLow={Options.AdaptWakeLow.ToString(CultureInfo.InvariantCulture)} " +
            $"BalanceRelTol={Options.BalanceRelTol.ToString(CultureInfo.InvariantCulture)} BalanceAbsPerMin={Options.BalanceAbsPerMin.ToString(CultureInfo.InvariantCulture)} BalanceGate={Options.BalanceGate} MaxTicksBackoff={Options.MaxTicksBackoff} NoisyRelTol={Options.NoisyRelTol.ToString(CultureInfo.InvariantCulture)} RecoverWake={Options.RecoverWake} Boxes={Options.Boxes} BoxWakeMinTicks={Options.BoxWakeMinTicks} ExcludePlanets=[{ExcludeText}] MineEveryTicks={MineEveryTicks} Shadow={Shadow} KeepCombatAwake={FreezeCombat.Enabled} CombatHoldTicks={FreezeCombat.HoldTicks}";

        static void SyncConfig()
        {
            try { Plugin.instance?.SaveFreezeConfig(); }
            catch (Exception e) { Log.Warn("PlanetFreeze: could not write the config: " + e.Message); }
        }

        // ------------------------------------------------------------------ queries

        /// <summary>
        /// For mods that register production statistics themselves (our PlanetMiner fork): how many times an amount
        /// registered for this factory NOW will be counted. N for a Normal remote factory with N &gt; 1 (upstream keeps its
        /// registers on the N - 1 idle ticks), 1 for a factory simulated every tick (N = 1, the focused local factory, a
        /// Measuring factory) and for gas giants (upstream clears their registers every tick), and 1 for a Frozen factory:
        /// its registers are set from the measured average before the mining call adds to them, and that average leaves
        /// out what the miner registered (TakeMined), so real mining counts once and stops counting when the slots are full.
        /// </summary>
        public static int StatDivisor(int factoryIndex)
        {
            if (MainManager.TryGet(factoryIndex, out var m))
            {
                if (m.Mode == FactoryMode.Frozen) return MinerLogged ? 1 : 0;   // mining registered live (left out of the average); an older PlanetMiner: 0
                if (m.Mode == FactoryMode.Measuring) return m.SlowPeriod > 1 ? m.SlowPeriod : 1;
                if (m.Mode == FactoryMode.Shadow) return 1;
            }
            int n = MainManager.UpdatePeriod;
            if (n <= 1) return 1;
            if (factoryIndex == MainManager.FocusFactoryIndex) return 1;
            var factories = GameMain.data?.factories;
            if (factories != null && factoryIndex >= 0 && factoryIndex < factories.Length && factories[factoryIndex]?.planet?.type == EPlanetType.Gas) return 1;
            return n;
        }

        /// <summary>Mode of a factory: 0 Normal, 1 Measuring, 2 Frozen, -1 unknown index.</summary>
        public static int GetFactoryMode(int factoryIndex) => MainManager.TryGet(factoryIndex, out var m) ? (int)m.Mode : -1;

        public static List<FactoryFreezeInfo> GetDiagnostics(int topItems = 8)
        {
            var list = new List<FactoryFreezeInfo>();
            foreach (var m in MainManager.Factories.ToArray())
            {
                var f = m.factory;
                var info = new FactoryFreezeInfo
                {
                    FactoryIndex = m.Index,
                    PlanetId = f?.planetId ?? 0,
                    PlanetName = SafeName(f),
                    Mode = m.Mode.ToString(),
                    TicksNormal = m.TicksNormal, TicksMeasuring = m.TicksMeasuring, TicksFrozen = m.TicksFrozen,
                    ModeSince = m.ModeSince,
                    Freezes = m.Freezes, MeasureRestarts = m.MeasureRestarts, QuickFreezes = m.QuickFreezes,
                    QuickTried = m.QuickTried, QuickFailed = m.QuickFailed, LastQuickFail = m.LastQuickFail,
                    MaxTicksMult = m.MaxTicksMult, NoisyFreezes = m.NoisyFreezes,
                    HasReceivers = m.HasReceivers, RestoredFromFile = m.RestoredFromFile,
                    HasEjectors = m.HasEjectors, HasSilos = m.HasSilos, SailsReplayed = m.SailsReplayed, RocketsReplayed = m.RocketsReplayed,
                    LastWake = m.LastWake,
                    BoxUnits = m.Boxes?.Units ?? 0, BoxFlows = m.Mode == FactoryMode.Frozen ? m.Core?.BoxKeys?.Length ?? 0 : 0,
                    EntityCount = SafeEntities(f),
                    InserterCount = SafeInserters(f),
                };
                foreach (var w in m.LastWakes.ToArray()) info.LastWakes.Add(w.ToString());
                info.BlockedPools = m.BlockedPoolsText();
                if (m.Mode == FactoryMode.Shadow) info.ActiveReason = "shadow: simulated, model variants " + new string(ShadowVariantList) + " running alongside";
                else if (m.Mode == FactoryMode.Normal)
                    info.ActiveReason = Mode == FreezeMode.Off ? "FreezeMode Off" : string.IsNullOrEmpty(m.NotCandidateReason) ? "Normal" : "Normal: " + m.NotCandidateReason;
                else if (m.Mode == FactoryMode.Measuring && m.Core != null)
                    info.ActiveReason = $"measuring window {Math.Min(m.Core.Recent.Count + 1, m.Core.Opt.StableWindows)}/{m.Core.Opt.StableWindows} ({m.Core.TickInWindow}/{m.Core.Window} ticks)"
                        + (m.Core.QuickRef != null ? ", quick refreeze armed" : "") + (m.SlowPeriod > 1 ? $", slow 1 in {m.SlowPeriod}" : "");
                foreach (WakeReason r in Enum.GetValues(typeof(WakeReason))) info.Wakes[r.ToString()] = m.Wakes[(int)r];
                var core = m.Core;
                if (core != null)
                {
                    info.WindowIndex = core.WindowIndex;
                    info.TickInWindow = core.TickInWindow;
                    info.LastUnstable = core.LastUnstable;
                    info.Slots = core.Layout.SlotCount;
                    info.WindowTicks = core.Window; info.FailStreak = core.FailStreak; info.LowFlowFreeze = core.LowFlowFreeze;
                    info.BalanceWorst = core.BalanceWorst ?? ""; info.BalanceOk = core.BalanceOk;
                    if (m.Mode == FactoryMode.Frozen) { info.ThrottleB = core.CurB; info.ThrottleS = core.CurS; info.ThrottleAvgLoss = core.AverageLoss; info.ThrottleFlows = core.FlowText(); info.ThrottleTop = core.ThrottleCause(); }
                    info.SlowPeriod = m.SlowPeriod; info.UnstableFails = m.UnstableFails;
                    if (m.Mode == FactoryMode.Measuring) foreach (var p in core.LastWorst.ToArray()) info.WorstItems.Add(p.ToString());
                    if (m.Mode == FactoryMode.Frozen) info.Launches = core.LaunchText();
                    else if (m.Mode == FactoryMode.Measuring) info.Launches = FreezeCore.WindowLaunchText(core.Recent.ToArray(), (long)core.Recent.Count * core.Window);
                    if (m.Mode == FactoryMode.Frozen)
                    {
                        info.TopItemsPerMinute = core.TopItemsPerMinute(topItems);
                        info.FrozenHashPerMinute = core.Den > 0 && CurrentRefPts > 0 ? core.NumPower[4] * 3600 / core.Den / CurrentRefPts : 0;
                        info.MatrixLimited = m.MatrixLimited;
                    }
                }
                list.Add(info);
            }
            return list;
        }

        static int SafeInserters(PlanetFactory f)
        {
            try
            {
                var fs = f?.factorySystem;
                if (fs?.inserterPool == null) return 0;
                int n = 0;
                for (int i = 1; i < fs.inserterCursor; i++) if (fs.inserterPool[i].id == i) n++;
                return n;
            }
            catch { return 0; }
        }

        static int SafeEntities(PlanetFactory f)
        {
            try { return f?.entityCount ?? 0; }
            catch { return 0; }
        }

        /// <summary>Frozen factories' entities / all factories' entities (and the same for factory ticks).</summary>
        public static void Shares(List<FactoryFreezeInfo> d, out double tickShare, out double entityShare)
        {
            long ft = 0, tt = 0, fe = 0, te = 0;
            foreach (var i in d)
            {
                ft += i.TicksFrozen; tt += i.TicksNormal + i.TicksMeasuring + i.TicksFrozen;
                te += i.EntityCount; if (i.Mode == "Frozen") fe += i.EntityCount;
            }
            tickShare = tt > 0 ? (double)ft / tt : 0;
            entityShare = te > 0 ? (double)fe / te : 0;
        }

        /// <summary>Time-weighted frozen share of the big factories (>= 10 000 sorters) since game start (since MainManager.Init).</summary>
        /// <summary>The <paramref name="k"/> items with the worst model / real station flow (at least 1 % of the planet's largest), with split error.</summary>
        static string WorstFlowText(ShadowAcc a, int k)
        {
            double big = 0; foreach (var x in a.RealFlow.Values) big = Math.Max(big, Math.Abs(x));
            var list = new List<KeyValuePair<double, string>>();
            foreach (var kv in a.RealFlow)
            {
                if (Math.Abs(kv.Value) < 0.01 * big || big == 0) continue;
                a.ModelFlow.TryGetValue(kv.Key, out double mv);
                double r = Ratio(mv, kv.Value);
                a.SplitAbs.TryGetValue(kv.Key, out double sa); a.SplitFlow.TryGetValue(kv.Key, out double sf);
                string pools = "";
                double pm = a.Ticks > 0 ? 3600.0 / a.Ticks : 0;
                foreach (int dir in new[] { 1, 0 })
                {
                    long key = (long)kv.Key * 2 + dir;
                    if (!a.PoolMeas.TryGetValue(key, out double me)) continue;
                    a.PoolReal.TryGetValue(key, out double re); a.PoolModel.TryGetValue(key, out double mo);
                    pools += $"; pool {(dir == 1 ? "out" : "in")} a minute measured {me * pm:0.#} real {re * pm:0.#} model {mo * pm:0.#}";
                    if (a.PoolDiag.TryGetValue(key, out var g) && g[0] > 0)
                    {
                        double n = g[0], perMin = 3600.0 / n;
                        pools += $" [zero-room {g[1] / n:0.###} of ticks, dropped at cap {g[2] * perMin:0.#}/min, level virtual {g[3] / n:0} real {g[4] / n:0}, transport {g[5] * perMin:0.#}/min, model {g[11] * perMin:0.#}/min, over max {g[6] / n:0}, below 0 {g[7] / n:0}, bank mean {g[8] / n:0} max {g[9]:0}, of the transport outside the 1700-1800 window {g[10] * perMin:0.#}/min]";
                    }
                }
                if (a.OutsideDiag.TryGetValue(kv.Key, out var od) && a.Ticks > 0)
                    pools += $"; outside the pools {od[3]:0} slots: real belt {od[0] * pm:0.#}/min transport {od[1] * pm:0.#}/min model {od[2] * pm:0.#}/min";
                list.Add(new KeyValuePair<double, string>(Math.Abs(r - 1), $"{kv.Key} {r:0.###} (split {(sf > 0 ? sa / sf : 0):0.###}{pools})"));
            }
            return string.Join(", ", list.OrderByDescending(x => x.Key).Take(k).Select(x => x.Value).ToArray());
        }

        /// <summary>A "big" planet for the frozen-share figures: at least this many sorters.</summary>
        public const int BigSorters = 10000;
        internal static int ReportBigSorters = BigSorters;   // offline tests: 0

        public static double BigFrozenShare(List<FactoryFreezeInfo> d, int minSorters = BigSorters)
        {
            long f = 0, t = 0;
            foreach (var i in d) if (i.InserterCount >= minSorters) { f += i.TicksFrozen; t += i.TicksNormal + i.TicksMeasuring + i.TicksFrozen; }
            return t > 0 ? (double)f / t : 0;
        }

        static string SafeName(PlanetFactory f)
        {
            try { return f?.planet?.displayName ?? ""; }
            catch { return ""; }
        }

        /// <summary>Plain-text table of <see cref="GetDiagnostics"/>.</summary>
        public static string Report(int topItems = 8)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"model {Options.Model}; " + OptionsText() + $" UpdatePeriod={MainManager.UpdatePeriod} tick={GameMain.gameTick} techSerial={TechSerial}");
            sb.AppendLine($"state file: last write: {FreezeState.LastWrite}; last read: {FreezeState.LastRead}" + (FreezeState.LastRejected > 0 ? $"; rejected: {FreezeState.LastRejectReasons}" : ""));
            int frozen = 0, measuring = 0, normal = 0;
            var diag = GetDiagnostics(topItems);
            Shares(diag, out double tickShare, out double entityShare);
            double bigShare = BigFrozenShare(diag);
            foreach (var i in diag)
            {
                if (i.Mode == "Frozen") frozen++; else if (i.Mode == "Measuring") measuring++; else normal++;
                sb.Append($"[{i.FactoryIndex}] {i.PlanetId} {i.PlanetName}: {i.Mode} since {i.ModeSince}; ticks N/M/F {i.TicksNormal}/{i.TicksMeasuring}/{i.TicksFrozen}; freezes {i.Freezes} (quick {i.QuickFreezes} of {i.QuickTried} tried, {i.QuickFailed} refused" + (i.QuickFailed > 0 ? $": {i.LastQuickFail}" : "") + $")" + (i.NoisyFreezes > 0 ? $", noisy {i.NoisyFreezes}" : "") + (i.MaxTicksMult > 1 ? $", next re-measure x{i.MaxTicksMult}" : "") + $", restarts {i.MeasureRestarts}; wakes");
                foreach (var w in i.Wakes) if (w.Value > 0) sb.Append($" {w.Key}={w.Value}");
                if (!string.IsNullOrEmpty(i.LastWake)) sb.Append($" (last {i.LastWake})");
                sb.Append($"; entities {i.EntityCount}, sorters {i.InserterCount}");
                if (i.BoxUnits > 0) sb.Append($"; boxes {i.BoxUnits}" + (i.Mode == "Frozen" ? $" ({i.BoxFlows} moving)" : ""));
                if (!string.IsNullOrEmpty(i.BlockedPools)) sb.Append($"; pool blocked, not waking: {i.BlockedPools}");
                if (i.Mode == "Measuring") sb.Append($"; window {i.WindowIndex} tick {i.TickInWindow} of {i.WindowTicks}, fails in a row {i.FailStreak} / {i.UnstableFails}" + (i.SlowPeriod > 1 ? $", slow 1 in {i.SlowPeriod}" : "") + (string.IsNullOrEmpty(i.LastUnstable) ? "" : $", not stable: {i.LastUnstable}") + (i.WorstItems.Count > 0 ? "; worst " + string.Join(", ", i.WorstItems.ToArray()) : ""));
                if (i.Mode == "Frozen")
                {
                    sb.Append($"; hash/min {i.FrozenHashPerMinute}" + (i.LowFlowFreeze ? " (low-flow freeze)" : "") + $"; throttle b {i.ThrottleB:0.###} s {i.ThrottleS:0.###} avg loss {i.ThrottleAvgLoss:0.###}" + (i.ThrottleTop.Length > 0 ? $" ({i.ThrottleTop})" : "") + "; per min");
                    foreach (var kv in i.TopItemsPerMinute) sb.Append($" {kv.Key}:{kv.Value.ToString("0.#", CultureInfo.InvariantCulture)}");
                    if (!string.IsNullOrEmpty(i.BalanceWorst)) sb.Append($"; balance {(i.BalanceOk ? "ok" : "NOT steady")}, worst {i.BalanceWorst}");
                }
                sb.AppendLine();
                foreach (var w in i.LastWakes) sb.AppendLine("    wake " + w);
            }
            if (BoxSet.Scans > 0) sb.AppendLine($"boxes: {BoxSet.Scans} reads, {BoxSet.CostTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms in all");
            long activeSorters = 0; foreach (var i in diag) if (i.Mode != "Frozen") activeSorters += i.InserterCount;
            sb.AppendLine($"factories: {frozen} frozen, {measuring} measuring, {normal} normal; frozen share: ticks {tickShare:P1}, entities {entityShare:P1}, big planets since start {bigShare:P1}; active sorters {activeSorters}");
            return sb.ToString();
        }

        // ------------------------------------------------------------------ hooks

        // ------------------------------------------------------------------ history signature
        // GameHistoryData fields the factory tick code reads (FactorySystem / GameLogic / PlanetFactory / component code):
        //   BaseSig     inserterStackInput, inserterStackOutput, inserterStackCountObsolete, inserterBidirectional
        //               (sorters, GameLogic._inserter_parallel / PlanetFactory), stationPilerLevel (station -> belt
        //               stacking, GameLogic._station_output_parallel)           -> every frozen factory
        //   ResearchSig techSpeed (labs in research mode, FactorySystem)    -> factories with research hash
        //   MiningSig   miningSpeedScale, miningCostRate (miners, vein collectors, PlanetMiner) -> mining factories
        // Left out: logistic drone / ship / courier speeds and carries, warp drive, dispenser angle (transport: runs for
        // real on frozen planets, not part of the measured flow); station extra storage (changes slot max -> layout
        // signature); solarEnergyLossRate, useIonLayer, solarSailLife (ray receivers / swarm, never frozen); construction
        // drone values, combat settings, techLock / techStates (no effect on a running factory's rates).
        // ---- research in tech-independent units
        // A lab hash uses ItemPoints[k] / 3600 of every matrix kind k the tech needs (LabComponent.InternalUpdateResearch:
        // matrixServed[k] is in 1/3600 matrix, matrixPoints[k] = TechProto.ItemPoints). Research is measured and stored as
        // hash x RefPts (RefPts = the largest ItemPoints of the current tech's matrix kinds) = matrix points consumed.
        public static Func<int, int[]> TechItemPoints = DefaultTechItemPoints;
        public static int CurrentTechId { get; private set; } = -1;
        public static int[] CurrentPts { get; private set; }
        public static long CurrentRefPts { get; private set; }

        static int[] DefaultTechItemPoints(int techId)
        {
            if (techId <= 0) return null;
            var p = LDB.techs.Select(techId);
            if (p == null || !p.IsLabTech) return null;
            var r = new int[6];
            for (int j = 0; j < p.Items.Length; j++)
            {
                int k = p.Items[j] - LabComponent.matrixIds[0];
                if (k >= 0 && k < 6) r[k] = p.ItemPoints[j];
            }
            return r;
        }

        /// <summary>For tests (or after replacing TechItemPoints): look the current tech up again.</summary>
        public static void ResetTechPoints() { CurrentTechId = -1; }

        /// <summary>For tests without a game: set the current tech's points directly.</summary>
        public static void OverrideTechPoints(int[] pts)
        {
            CurrentTechId = -2; CurrentPts = pts;
            long rp = 0; if (pts != null) foreach (int v in pts) rp = Math.Max(rp, v);
            CurrentRefPts = rp;
        }

        static void UpdateTechPoints()
        {
            int t = GameMain.history?.currentTech ?? 0;
            if (t == CurrentTechId) return;
            CurrentTechId = t;
            int[] pts = null;
            try { pts = TechItemPoints(t); } catch { pts = null; }
            CurrentPts = pts;
            long rp = 0;
            if (pts != null) foreach (int v in pts) rp = Math.Max(rp, v);
            CurrentRefPts = rp;
        }

        /// <summary>Same matrix kinds and proportional points (so the matrix flows of matrix-limited labs do not change).</summary>
        public static bool SamePattern(int[] a, int[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            long ra = 0, rb = 0;
            foreach (int v in a) ra = Math.Max(ra, v);
            foreach (int v in b) rb = Math.Max(rb, v);
            if (ra <= 0 || rb <= 0) return false;
            for (int i = 0; i < a.Length; i++) if ((long)a[i] * rb != (long)b[i] * ra) return false;
            return true;
        }

        public static long BaseSig { get; private set; }
        public static long ResearchSig { get; private set; }
        public static long MiningSig { get; private set; }
        /// <summary>solarEnergyLossRate, useIonLayer (ray receivers).</summary>
        public static long ReceiverSig { get; private set; }

        public static void UpdateHistorySignature()
        {
            var h = GameMain.history;
            if (h == null) return;
            UpdateTechPoints();
            unchecked
            {
                long b = h.inserterStackInput;
                b = b * 31 + h.inserterStackOutput;
                b = b * 31 + h.inserterStackCountObsolete;
                b = b * 31 + (h.inserterBidirectional ? 1 : 0);
                b = b * 31 + h.stationPilerLevel;
                BaseSig = b;
                ResearchSig = h.techSpeed;
                MiningSig = (long)Math.Round(h.miningSpeedScale * 1e6) * 1000003L + (long)Math.Round(h.miningCostRate * 1e7);
                ReceiverSig = (long)Math.Round(h.solarEnergyLossRate * 1e9) * 2 + (h.useIonLayer ? 1 : 0);
            }
        }

        /// <summary>Our PlanetMiner fork is loaded (then factories with veins are mining-sensitive).</summary>
        public static bool PlanetMinerPresent
        {
            get
            {
                if (!minerResolved) ResolveMiner();
                return minerEntry != null;
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameHistoryData), nameof(GameHistoryData.NotifyTechUnlock))]
        static void OnTechUnlock() => Interlocked.Increment(ref techSerial);

        internal static bool minerResolved;
        static Action<FactorySystem> minerEntry;
        internal static Func<int, Dictionary<int, long>, bool> minerTake;   // internal: offline tests set a fake

        /// <summary>Our PlanetMiner fork logs what it mines (TakeMined): measured statistics leave mining out, frozen ones get it live.</summary>
        internal static bool MinerLogged { get { if (!minerResolved) ResolveMiner(); return minerTake != null; } }

        /// <summary>
        /// What our PlanetMiner fork mined in this factory since the last call (item id -> items) is ADDED to
        /// <paramref name="into"/>; false if nothing / no such PlanetMiner. Measured and shadow statistics leave it out.
        /// </summary>
        internal static bool TakeMined(int factoryIndex, Dictionary<int, long> into)
        {
            if (!minerResolved) ResolveMiner();
            var f = minerTake;
            if (f == null) return false;
            try { return f(factoryIndex, into); }
            catch (Exception e) { Log.Error("PlanetFreeze: PlanetMiner TakeMined failed, disabled: " + e); minerTake = null; return false; }
        }

        /// <summary>
        /// Config FreezeMineEveryTicks: frozen factories call PlanetMiner once every this many ticks (rounded down to a
        /// multiple of PlanetMiner's pass interval, at least one interval), staggered by factory index; PlanetMiner mines the
        /// passes due since the last call in one walk over the stations (its option BatchFrozenPasses). 1 = every pass
        /// (1.0.2 behaviour). At most <see cref="MaxMineEveryTicks"/> (PlanetMiner catches up at most 64 passes).
        /// </summary>
        public static int MineEveryTicks
        {
            get => mineEveryTicks;
            set => mineEveryTicks = value < 1 ? 1 : value > MaxMineEveryTicks ? MaxMineEveryTicks : value;
        }
        static volatile int mineEveryTicks = DefaultMineEveryTicks;
        public const int DefaultMineEveryTicks = 10, MaxMineEveryTicks = 60;

        /// <summary>
        /// Ticks between two mining calls of a frozen factory: <see cref="MineEveryTicks"/> rounded down to a multiple of
        /// <paramref name="interval"/> (PlanetMiner's pass interval), at least one interval. Every call then falls on a pass
        /// tick and carries the same number of passes.
        /// </summary>
        public static int MinePeriod(int interval, int everyTicks)
        {
            if (interval < 1) interval = 1;
            if (everyTicks <= interval) return interval;
            return interval * (everyTicks / interval);
        }

        /// <summary>
        /// PlanetMiner's mining is a postfix on FactorySystem.GameTickLabResearchMode, which a frozen factory never runs.
        /// Our PlanetMiner fork exposes PlanetMiner.MinerPatch.MineFrozenFactory(FactorySystem): called here for frozen
        /// factories (main thread, start of task 1700 = where the game would run that postfix), each once every
        /// <see cref="MinePeriod"/> ticks; the fork counts its own due passes by gameTick (all passes since its last call)
        /// and registers what it mines live (StatDivisor 1, left out of the measured average).
        /// Absent or an unmodified PlanetMiner build: nothing happens (mining stops on frozen planets; see README).
        /// </summary>
        internal static void MineFrozenFactories()
        {
            if (!minerResolved) ResolveMiner();
            if (minerEntry == null) return;
            var list = MainManager.Factories;
            // PlanetMiner's pass p falls on the tick where tick + factory index = p x interval, interval = (int)(120 / miningSpeedScale)
            // (MinerPatch.Miner, SampleAndHoldCompat.DuePasses); a call mines every pass due since the previous one. A
            // period that is a multiple of the interval keeps the calls on pass ticks; (tick + index) staggers the factories.
            // The first call after a freeze / load is made anyway (it catches up passes that fell before). FreezeSlowPath:
            // a call every tick (one pass per call, no batching: the exact per-pass reference).
            float scale = GameMain.history?.miningSpeedScale ?? 0f;
            int interval = scale > 0f ? (int)(120f / scale) : 1;
            if (interval <= 0) interval = 1;
            int period = MinePeriod(interval, MineEveryTicks);
            long tick = GameMain.gameTick;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m.Mode != FactoryMode.Frozen || m.IsActive || m.factory?.factorySystem == null) continue;   // IsActive: power warm-up tick, the live postfix mines
                if (!SlowPath && !m.MinerCatchUp && (tick + m.factory.index) % period != 0) continue;
                m.MinerCatchUp = false;
                try { minerEntry(m.factory.factorySystem); }
                catch (Exception e)
                {
                    Log.Error("PlanetFreeze: PlanetMiner frozen-factory call failed, disabled: " + e);
                    minerEntry = null;
                    return;
                }
            }
        }

        static readonly object minerLock = new object();

        static void ResolveMiner()
        {
            lock (minerLock)   // also reached from the parallel statistics step (TakeMined)
            {
                if (minerResolved) return;
                ResolveMinerLocked();
                minerResolved = true;
            }
        }

        static void ResolveMinerLocked()
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (a.GetName().Name != "PlanetMiner") continue;
                var t = a.GetType("PlanetMiner.MinerPatch", false);
                var mi = t?.GetMethod("MineFrozenFactory", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(FactorySystem) }, null);
                var take = t?.GetMethod("TakeMined", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(int), typeof(Dictionary<int, long>) }, null);
                if (take != null) minerTake = (Func<int, Dictionary<int, long>, bool>)Delegate.CreateDelegate(typeof(Func<int, Dictionary<int, long>, bool>), take);
                else if (mi != null) Log.Warn("PlanetFreeze: PlanetMiner without TakeMined: frozen statistics of mined ore follow the measured average");
                if (mi != null)
                {
                    minerEntry = (Action<FactorySystem>)Delegate.CreateDelegate(typeof(Action<FactorySystem>), mi);
                    Log.Info("PlanetFreeze: PlanetMiner fork found, frozen planets keep mining");
                    return;
                }
                Log.Warn("PlanetFreeze: PlanetMiner without MineFrozenFactory: frozen planets will not mine");
                return;
            }
        }

        /// <summary>Frozen receiver factories add their averaged energy request (called at OnFactoryFrameBegin, main thread).</summary>
        public static void AddFrozenDysonRequests()
        {
            var list = MainManager.Factories;
            for (int i = 0; i < list.Count; i++) if (list[i].Mode == FactoryMode.Frozen && !list[i].IsActive) list[i].AddFrozenDysonRequest();
        }

        /// <summary>
        /// 1.2.0: frozen launcher factories hand out their averaged sails / rockets (OnFactoryFrameBegin, main thread, after
        /// SetFactories). A replay that throws disables launcher freezing for the session (they wake, Config) and logs once.
        /// </summary>
        public static void AddFrozenLaunches()
        {
            var list = MainManager.Factories;
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m.Mode != FactoryMode.Frozen || m.IsActive || m.Core == null || !m.Core.HasLaunches) continue;
                try { m.FrozenLaunch(); }
                catch (Exception e)
                {
                    if (LaunchHooks.ReplayBroken == null) Log.Error("PlanetFreeze: launch replay failed, launcher factories are no longer frozen this session: " + e);
                    LaunchHooks.ReplayBroken = e.GetType().Name + ": " + e.Message;
                    Interlocked.Increment(ref configSerial);   // every factory re-checks its candidacy (launchers drop out)
                    return;
                }
            }
        }

        /// <summary>Galaxy totals the frozen launch replay put into swarms / spheres since the game started.</summary>
        public static long ReplayedSails => LaunchHooks.ReplayedSails;
        public static long ReplayedRockets => LaunchHooks.ReplayedRockets;

        /// <summary>Debug: write the state file now (current tick or FreezeStateFile). Returns what happened.</summary>
        public static string WriteStateNow()
        {
            bool ok = FreezeState.TryWrite(GameMain.gameTick, out string path);
            return (ok ? "written: " : "failed: ") + FreezeState.LastWrite;
        }

        /// <summary>FreezeStateFile / FreezeStateIgnoreTick at run time (also written to the cfg).</summary>
        public static string SetStateOptions(string file, bool ignoreTick)
        {
            FreezeState.StateFile = file ?? "";
            FreezeState.IgnoreTick = ignoreTick;
            SyncConfig();
            return $"FreezeStateFile=[{FreezeState.StateFile}] FreezeStateIgnoreTick={FreezeState.IgnoreTick}";
        }

        /// <summary>For tests: forget the PlanetMiner lookup.</summary>
        public static void ResetMinerLookup() { minerResolved = false; minerEntry = null; minerTake = null; }
    }
}
