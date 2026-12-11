using System.Text;
using Uw4.Bot.Audit;
using Uw4.Bot.Graph;

// 用法：
//   dotnet run --project src/Uw4.Bot -- audit [--out 路徑]      產出 Phase 0 靜態審計報告（預設 artifacts/neon/phase0_event_dag_report.md）
//   dotnet run --project src/Uw4.Bot -- deps <主角 0..6> <事件編號>   印出某事件的反向依賴（必經事件與需求）
//   dotnet run --project src/Uw4.Bot -- survive [--heroes 0,1,2,3,4,5,6] [--days 730] [--seed 1] [--max-steps 100000] [--out 路徑] [--record 路徑]
//                                                Phase 2：七位主角用同一套基礎玩家從新遊戲實跑，產出生存報告
//   dotnet run --project src/Uw4.Bot -- quest [--heroes 0,1,…] [--max-days 3650] [--seed 1] [--max-steps 250000] [--minutes 3] [--out 路徑] [--logdir 目錄] [--record 路徑]
//                                                Phase 3：L2 雷達＋L3 HTN 主線玩家推七位主角主線，產出 artifacts/neon/phase3_quest_report.md
//       除錯用環境變數（選用）：UW4BOT_DEBUG=1 記造船廠選單細節；UW4BOT_TRACE_TOWN=港名 靠該港時把最近 40 步軌跡寫進日誌；
//       UW4BOT_TRACE_DEPART=港名 從該港出港時寫入最近 40 步軌跡。配合 --logdir 看完整日誌。
//       UW4BOT_TRACE_EVENTS=317,322 每 25 天記雷達對這些事件的判斷與女侍說服標記。
//       Phase 3.7 對照實驗開關：UW4BOT_NOFOCUS=1 關閉區域集中攻略；UW4BOT_NOTACK=1 關閉逆風長腿搶風；UW4BOT_NOLEAN=1 關閉精簡水手；
//       UW4BOT_FULLCREW=1 開啟「想宣戰只差戰力時滿編水手」（實測有害，預設關）。
//       Phase 3.8 對照實驗開關：UW4BOT_NOCAMPAIGN=1 關閉主動攻港／獵艦；UW4BOT_OLDNAV=1 改回 3.7 脫困並關閉水糧求生線；
//       UW4BOT_OLDCOMMIT=1 改回 3.7 打轉判定（分段長程航行也計次）；UW4BOT_NORESERVE=1 關閉經濟硬護欄。
//   quest／survive 共用選用參數 --record <json 路徑>：Phase 3.8 動作與狀態雜湊錄製器（ActionTape；供 Godot 重播／試錄影片）。
//       多位主角時每人一檔（<檔名>_hero<N>.json）；不加就完全不錄（BotSession.Tape＝null）。
Console.OutputEncoding = Encoding.UTF8;
string root = ResolveRoot(Arg("--root", ""));
bool fastMode = HasFlag("--fast") || Environment.GetEnvironmentVariable("UW4RL_FAST") == "1";
string dataDir = Path.Combine(root, "data");
string savesDir = Path.Combine(root, "saves");
string command = args.Length > 0 ? args[0] : "audit";

var knowledge = new GameKnowledge(dataDir, savesDir);
switch (command)
{
    case "core-check":
        Uw4.Bot.Audit.CoreBridgeSelfCheck.Run(root);
        return 0;
    case "fairness-smoke":
        Uw4.Bot.Audit.FairnessSmoke.Run(root);
        return 0;
    case "woodin-speedrun":
        {
            int seed = int.Parse(Arg("--seed", "1"));
            string gate = Arg("--gate", "1a");
            string opening = Arg("--opening", "B");
            bool fromTitle = HasFlag("--from-title");
            bool keepArmor = HasFlag("--keep-armor");
            bool noFlip = HasFlag("--no-flip");
            long departGold = long.Parse(Arg("--depart-gold", "240000"));
            long maxIndiaDay = long.Parse(Arg("--max-india-day", "175"));
            long maxDays = long.Parse(Arg("--max-days", "600"));
            int maxSteps = int.Parse(Arg("--max-steps", "120000"));
            double minutes = double.Parse(Arg("--minutes", "5"));
            string recordVideo = Arg("--record-video", "");
            string logOut = Arg("--log-out", "");
            string resume = Arg("--resume", "");
            int untilPhase = int.Parse(Arg("--until-phase", "-1"));

            var data = Uw4.Bot.Harness.BotSession.GameData.Load(root);
            var cfg = new Uw4.Bot.Speedrun.SpeedrunConfig(
                Hero: 5, Seed: seed, Gate: gate, OpeningMode: opening,
                StripArmorOnCopy: !keepArmor, FlipSquareSailsOnAuto: !noFlip,
                DepartIndiaGold: departGold, MaxIndiaDay: maxIndiaDay,
                FromTitle: fromTitle, RecordVideoPath: recordVideo,
                MaxDays: maxDays, MaxSteps: maxSteps, Minutes: minutes, ResumePath: resume, UntilPhase: untilPhase);
            var runner = new Uw4.Bot.Speedrun.WoodinSpeedrunRunner(data, cfg);
            var res = runner.Run();
            if (!string.IsNullOrWhiteSpace(logOut))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logOut))!);
                File.WriteAllLines(logOut, runner.Log, new UTF8Encoding(false));
                File.WriteAllLines(logOut + ".ms.tsv", runner.Milestones, new UTF8Encoding(false));
            }
            var jopts = new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
            Console.WriteLine("SPEEDRUN_JSON:" + System.Text.Json.JsonSerializer.Serialize(res, jopts));
            return 0;
        }
    case "macro-teacher":
        {
            int hero = int.Parse(Arg("--hero", "5"));
            int seed = int.Parse(Arg("--seed", "1"));
            int variant = int.Parse(Arg("--variant", "0"));
            long maxDays = long.Parse(Arg("--max-days", "10000"));
            int maxSteps = int.Parse(Arg("--max-steps", "600000"));
            double minutes = double.Parse(Arg("--minutes", "15"));
            string recordPath = Arg("--record", "");
            string logOutPath = Arg("--log-out", "");
            bool diag = HasFlag("--diag");
            bool profile = HasFlag("--profile");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var env = new Uw4.Bot.Rl.RlMacroEnv(root, fastMode, maxDays, maxSteps, TimeSpan.FromMinutes(minutes));
            var teacher = new Uw4.Bot.Rl.WoodinGuideTeacher(variant);
            var st = env.Reset(hero, seed, recordPath, preferSchemeB: teacher.UseSchemeB, contractThrottle: teacher.UseContractThrottle, fastOpeningV58: teacher.UseFastOpeningV58, fastPortOps: teacher.FastPortOps, fastEconomyReady: teacher.FastEconomyReady, tavernTreatAll: teacher.TavernTreatAll);
            int macroSteps = 0;
            int[] actCounts = new int[Uw4.Bot.Rl.MacroSpace.ActionCount];
            long[] actDays = new long[Uw4.Bot.Rl.MacroSpace.ActionCount];
            long[] regDays = new long[8];
            var phaseLog = new List<string>();
            int prevCerts = st.Certs;
            long phaseStartDay = st.Days;
            long[] phaseActDays = new long[Uw4.Bot.Rl.MacroSpace.ActionCount];
            var phaseGoals = new Dictionary<string, long>();
            while (!env.IsDone)
            {
                int act = teacher.ChooseAction(st);
                long d0 = st.Days;
                int reg0 = st.FocusRegion;
                if (act >= 0 && act < actCounts.Length) actCounts[act]++;
                st = env.StepMacro(act);
                long dd = Math.Max(0, st.Days - d0);
                if (act >= 0 && act < actDays.Length) { actDays[act] += dd; phaseActDays[act] += dd; }
                int rIdx = reg0 is >= 0 and < 7 ? reg0 : 7;
                regDays[rIdx] += dd;
                if (profile && env.Quest != null)
                {
                    string g = env.Quest.CurrentGoal;
                    int colon = g.IndexOf('：');
                    string gKey = colon > 0 ? g[..Math.Min(g.Length, colon + 18)] : g[..Math.Min(g.Length, 24)];
                    phaseGoals[gKey] = phaseGoals.GetValueOrDefault(gKey) + dd;
                    if (st.Certs > prevCerts || env.IsDone)
                    {
                        var topActs = string.Join(", ", phaseActDays.Select((v, i) => (v, i)).Where(x => x.v > 0).OrderByDescending(x => x.v).Take(4).Select(x => $"A{x.i}:{x.v}d"));
                        var topGoals = string.Join(" | ", phaseGoals.OrderByDescending(kv => kv.Value).Take(3).Select(kv => $"{kv.Key}={kv.Value}d"));
                        phaseLog.Add($"  Cert {prevCerts}->{st.Certs} (d{phaseStartDay}..d{st.Days} = +{st.Days - phaseStartDay}d) [{topActs}] TopGoals: {topGoals}");
                        prevCerts = st.Certs;
                        phaseStartDay = st.Days;
                        Array.Clear(phaseActDays);
                        phaseGoals.Clear();
                    }
                }
                macroSteps++;
            }
            if (profile && env.Session != null && env.Quest != null)
            {
                var nav = env.Quest.Base.Navigator;
                var port = env.Quest.Base.Port;
                Console.Error.WriteLine($"=== DAY PROFILE seed={seed} v={variant} days={st.Days} certs={st.Certs}/7 clear={st.EndingReached} ===");
                Console.Error.WriteLine("ActionDays: " + string.Join(", ", actDays.Select((d, i) => $"A{i}:{d}d({actCounts[i]}x)").Where(s => !s.Contains(":0d("))));
                Console.Error.WriteLine("NavStats: " + $"voyages={nav.Voyages} px/d={nav.PixelsPerDay:F0}/{nav.LongPixelsPerDay:F0} autoSail={nav.AutoSailSteps} autoAbort={nav.AutoSailAborts} emerg={nav.EmergencyDiversions} fatDiv={nav.FatigueDiversions} otDiv={nav.OvertimeDiversions} bailout={nav.SupplyBailouts} stuck={nav.StuckReplans} unfreeze={nav.Unfreezes} tackLegs={nav.TackLegs}");
                Console.Error.WriteLine("PortStats: " + $"depart={port.Departures} refits={port.Refits} cargoRefits={port.CargoRefits} sailRefits={port.SailRefits} warForm={port.WarFormVisits} threatWait={port.ThreatWaits} leanRetry={port.LeanRetries} angryInv={port.AngryInvests}");
                Console.Error.WriteLine("PhaseBreakdown:\n" + string.Join("\n", phaseLog));
                Console.Error.WriteLine("ProofDays: " + string.Join(", ", env.Quest.ProofDays.Select(kv => $"#{kv.Key}@d{kv.Value}")));
                Console.Error.WriteLine("TopCooldownDiags: " + env.Quest.Diagnostics.Count + " total; top reasons:");
                foreach (var grp in env.Quest.Diagnostics.Select(l => l.Contains("→") ? l[(l.IndexOf('→') + 1)..].Trim() : l)
                    .Select(s => s.Length > 36 ? s[..36] : s).GroupBy(x => x).OrderByDescending(g => g.Count()).Take(8))
                    Console.Error.WriteLine($"  {grp.Count()}x {grp.Key}");
            }
            if (!string.IsNullOrWhiteSpace(logOutPath) && env.Quest != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logOutPath))!);
                File.WriteAllLines(logOutPath, env.Quest.Log, new UTF8Encoding(false));
            }
            if (diag && env.Session != null && env.Quest != null)
            {
                var bs = env.Session;
                var qp = env.Quest;
                var w = bs.World;
                Console.Error.WriteLine($"=== DIAG seed={seed} variant={variant} ({teacher.VariantName}) days={st.Days} certs={st.Certs}/7 clear={st.EndingReached} stop={st.StopReason} ===");
                Console.Error.WriteLine("ProofDays: " + string.Join(", ", qp.ProofDays.Select(kv => $"#{kv.Key}@d{kv.Value}")));
                Console.Error.WriteLine("ActionCounts: " + string.Join(", ", actCounts.Select((c, i) => $"{i}:{c}").Where(s => !s.EndsWith(":0"))));
                Console.Error.WriteLine($"Fleet: ships={bs.ShipCount} power={qp.Base.Navigator.MyPower():F0} rapid={qp.Base.Navigator.War.RapidGunShips()} warships3g={bs.PlayerShips.Count(s => s.RoomTypes.Count(r => r == 8) >= 3)} proxies={qp.Base.Port.ActiveProxyFleets()} gold={bs.Gold:N0}");
                Console.Error.WriteLine("Ships: " + string.Join(" | ", bs.PlayerShips.Select(s => $"t{s.ShipTypeId} can={s.CannonId} g={s.RoomTypes.Count(r => r == 8)} c={s.RoomTypes.Count(r => r == 10)} dur={s.Durability}/{s.MaxDurability} crew={s.SailorCount}")));
                Console.Error.WriteLine($"Combat: siege={qp.CombatStats.SiegeStarts}/{qp.CombatStats.SiegeWins}W/{qp.CombatStats.SiegeFails}F hunt={qp.CombatStats.HuntStarts}/{qp.CombatStats.HuntWins}W/{qp.CombatStats.HuntFails}F");
                foreach (int fid in new[] { 9, 14, 18, 19 })
                {
                    if (fid >= w.Forces.Length) continue;
                    var fc = w.Forces[fid];
                    int cap = fc.CapitalTownId;
                    bool alive = cap != Uw4.Data.Uw4Constants.NO_TOWN;
                    int lo = Math.Min(w.PlayerForceId, fid), hi = Math.Max(w.PlayerForceId, fid);
                    int diplo = lo >= 0 && hi < w.Forces[lo].DiplomaticStates.Length ? w.Forces[lo].DiplomaticStates[hi] : -1;
                    var fTowns = Enumerable.Range(0, Math.Min(Uw4.Data.Uw4Constants.TOWN_COUNT, w.Towns.Length))
                        .Where(t => w.Towns[t].ForceShares.Any(fs => fs.ForceId == fid && fs.SharePercent > 0))
                        .Select(t => $"{bs.TownName(t)}#{t}({w.Towns[t].ForceShares.Where(fs => fs.ForceId == fid).Sum(fs => fs.SharePercent)}%/me={qp.Base.Planner.Share(t)}%/mil={w.Towns[t].MilitaryDev}/ang={((w.Towns[t].TownFlags & 4) != 0 ? 1 : 0)})")
                        .ToList();
                    int activeFleets = 0;
                    double maxP = 0;
                    for (int i = 0; i < w.Fleets.Length; i++)
                    {
                        var fl = w.Fleets[i];
                        if ((fl.NavigationFlags & 1) != 0 || fl.ShipInstanceIds[0] == Uw4.Data.Uw4Constants.NO_SHIP) continue;
                        int cmd = fl.CommanderPersonId;
                        int ff = cmd < w.Persons.Length ? w.Persons[cmd].ForceId : Uw4.Data.Uw4Constants.NO_FORCE;
                        if (ff != fid) continue;
                        activeFleets++;
                        maxP = Math.Max(maxP, qp.Base.Navigator.FleetPower(fl));
                    }
                    Console.Error.WriteLine($"Force #{fid} {bs.Data.Texts.ForceName(fid)}: alive={alive} cap={cap} diplo={diplo} fleets={activeFleets} maxP={maxP:F0} towns=[{string.Join(", ", fTowns)}]");
                }
                Console.Error.WriteLine("LastFrontier:\n" + qp.LastFrontier);
                Console.Error.WriteLine("LastDiagnostics:\n" + string.Join("\n", qp.Diagnostics.TakeLast(15)));
                Console.Error.WriteLine("LastCombatNotes:\n" + string.Join("\n", qp.Log.Where(l => l.Contains("[作戰]")).TakeLast(15)));
            }
            var proofDaysMap = env.Quest?.ProofDays.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value)
                ?? new Dictionary<string, long>();
            long? p1Day = env.Quest?.ProofDays.Count > 0 ? env.Quest.ProofDays.Values.Min() : (long?)null;
            var summary = new
            {
                seed,
                hero,
                variant,
                variant_name = teacher.VariantName,
                clear = st.EndingReached,
                days = st.Days,
                steps = st.Steps,
                macro_steps = macroSteps,
                certs = $"{st.Certs}/7",
                p1_day = p1Day,
                proof_days = proofDaysMap,
                gold = st.Gold,
                stop = st.StopReason,
                sec = Math.Round(sw.Elapsed.TotalSeconds, 1),
            };
            Console.WriteLine("MACRO_JSON:" + System.Text.Json.JsonSerializer.Serialize(summary, new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
            return 0;
        }
    case "macro-bc":
        {
            // 收集攻略劇本老師的 (obs, action_mask, action, reward) 軌跡供 Masked BC 暖啟動（嚴守紅線：只存玩家可觀測特徵）
            int hero = int.Parse(Arg("--hero", "5"));
            int seed = int.Parse(Arg("--seed", "1"));
            int variant = int.Parse(Arg("--variant", "0"));
            long maxDays = long.Parse(Arg("--max-days", "10000"));
            int maxSteps = int.Parse(Arg("--max-steps", "600000"));
            double minutes = double.Parse(Arg("--minutes", "15"));
            string outPath = Arg("--out", "");
            if (string.IsNullOrWhiteSpace(outPath)) { Console.Error.WriteLine("macro-bc requires --out <jsonl>"); return 2; }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var env = new Uw4.Bot.Rl.RlMacroEnv(root, fastMode, maxDays, maxSteps, TimeSpan.FromMinutes(minutes));
            var teacher = new Uw4.Bot.Rl.WoodinGuideTeacher(variant);
            var jsonOpts = new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            var st = env.Reset(hero, seed, preferSchemeB: teacher.UseSchemeB, contractThrottle: teacher.UseContractThrottle, fastOpeningV58: teacher.UseFastOpeningV58, fastPortOps: teacher.FastPortOps, fastEconomyReady: teacher.FastEconomyReady, tavernTreatAll: teacher.TavernTreatAll);
            int macroSteps = 0;
            using (var writer = new StreamWriter(outPath, false, new UTF8Encoding(false)))
            {
                while (!env.IsDone)
                {
                    int act = teacher.ChooseAction(st);
                    var next = env.StepMacro(act);
                    var rec = new
                    {
                        obs = st.Obs,
                        mask = st.ActionMask,
                        action = act,
                        reward = next.Reward,
                        certs = next.Certs,
                        done = env.IsDone,
                    };
                    writer.WriteLine(System.Text.Json.JsonSerializer.Serialize(rec, jsonOpts));
                    st = next;
                    macroSteps++;
                }
            }
            var summary = new
            {
                seed,
                hero,
                variant,
                variant_name = teacher.VariantName,
                clear = st.EndingReached,
                days = st.Days,
                steps = st.Steps,
                macro_steps = macroSteps,
                certs = $"{st.Certs}/7",
                gold = st.Gold,
                stop = st.StopReason,
                out_path = outPath,
                sec = Math.Round(sw.Elapsed.TotalSeconds, 1),
            };
            Console.WriteLine("MACRO_BC_JSON:" + System.Text.Json.JsonSerializer.Serialize(summary, jsonOpts));
            return 0;
        }
    case "macro-bridge":
        {
            long maxDays = long.Parse(Arg("--max-days", "10000"));
            int maxSteps = int.Parse(Arg("--max-steps", "600000"));
            double minutes = double.Parse(Arg("--minutes", "30"));
            var env = new Uw4.Bot.Rl.RlMacroEnv(root, fastMode, maxDays, maxSteps, TimeSpan.FromMinutes(minutes));
            var jsonOpts = new System.Text.Json.JsonSerializerOptions
            {
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
            string? line;
            while ((line = Console.ReadLine()) != null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                string cmd = doc.RootElement.GetProperty("cmd").GetString() ?? "";
                if (cmd == "close") break;
                if (cmd == "reset")
                {
                    int hero = doc.RootElement.TryGetProperty("hero", out var hEl) ? hEl.GetInt32() : 5;
                    int seed = doc.RootElement.TryGetProperty("seed", out var sEl) ? sEl.GetInt32() : 1;
                    string rec = doc.RootElement.TryGetProperty("record", out var rEl) ? (rEl.GetString() ?? "") : "";
                    var res = env.Reset(hero, seed, rec);
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(res, jsonOpts));
                    Console.Out.Flush();
                }
                else if (cmd == "step")
                {
                    int act = doc.RootElement.GetProperty("action").GetInt32();
                    var res = env.StepMacro(act);
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(res, jsonOpts));
                    Console.Out.Flush();
                }
            }
            return 0;
        }
    case "audit":
        {
            string outPath = Arg("--out", Path.Combine(root, "artifacts", "neon", "phase0_event_dag_report.md"));
            var auditor = new StaticAuditor(knowledge);
            string report = auditor.Run();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            File.WriteAllText(outPath, report, new UTF8Encoding(false));
            Console.WriteLine($"已寫出 {outPath}（{report.Length} 字元）");
            foreach (string line in auditor.Summary) Console.WriteLine(line);
            return 0;
        }
    case "deps" when args.Length >= 3 && int.TryParse(args[1], out int hero) && int.TryParse(args[2], out int ev):
        {
            EventGraph g = EventGraphBuilder.Build(knowledge, hero);
            if (!g.ByEvent.TryGetValue(ev, out EventNode? node))
            {
                Console.Error.WriteLine($"劇本 {hero} 沒有事件 {ev}");
                return 1;
            }
            Console.WriteLine(DependencyPrinter.Print(g, DependencyClosure.Compute(g, node)));
            return 0;
        }
    case "survive":
        {
            // 用法：survive [--heroes 0,1,2,3,4,5,6] [--days 730] [--seed 1] [--max-steps 100000] [--minutes 40]
            //              [--out artifacts/neon/phase2_survive_report.md] [--logdir 目錄（選用：每位主角完整行動日誌）]
            List<int> heroes = Arg("--heroes", "0,1,2,3,4,5,6").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
            long days = long.Parse(Arg("--days", "730"));
            int seed = int.Parse(Arg("--seed", "1"));
            int maxSteps = int.Parse(Arg("--max-steps", "100000"));
            double minutes = double.Parse(Arg("--minutes", "40"));
            string outPath = Arg("--out", Path.Combine(root, "artifacts", "neon", "phase2_survive_report.md"));
            string? logDir = Arg("--logdir", "") is { Length: > 0 } ld ? ld : null;
            Console.WriteLine($"載入遊戲資料…（主角 {string.Join(",", heroes)}，{days} 天，種子 {seed}，每局最多 {maxSteps} 步／{minutes} 分鐘）");
            var data = Uw4.Bot.Harness.BotSession.GameData.Load(root);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? record = Arg("--record", "") is { Length: > 0 } rp ? rp : null;
            var stats = Uw4.Bot.Player.SurviveRunner.Run(data, heroes, days, seed, maxSteps, TimeSpan.FromMinutes(minutes), Console.WriteLine, record);
            if (record != null) Console.WriteLine($"動作錄製：{record}{(heroes.Count > 1 ? "（多位主角各一檔：<檔名>_hero<N>.json）" : "")}");
            string report = Uw4.Bot.Player.SurviveRunner.Report(stats, days, seed, maxSteps, sw.Elapsed.TotalSeconds);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            File.WriteAllText(outPath, report, new UTF8Encoding(false));
            if (logDir != null)
            {
                Directory.CreateDirectory(logDir);
                foreach (var st in stats) File.WriteAllLines(Path.Combine(logDir, $"hero_{st.Hero}.log"), st.Log, new UTF8Encoding(false));
            }
            Console.WriteLine($"已寫出 {outPath}");
            return stats.Count == heroes.Count ? 0 : 1;
        }
    case "quest":
        {
            // 用法：quest [--heroes 0,1,2,3,4,5,6] [--max-days 3650] [--seed 1] [--max-steps 250000] [--minutes 3]
            //            [--out artifacts/neon/phase3_quest_report.md] [--logdir 目錄（選用：每位主角完整行動日誌）]
            List<int> heroes = Arg("--heroes", "0,1,2,3,4,5,6").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToList();
            long days = long.Parse(Arg("--max-days", "3650"));
            int seed = int.Parse(Arg("--seed", "1"));
            int maxSteps = int.Parse(Arg("--max-steps", "250000"));
            double minutes = double.Parse(Arg("--minutes", "3"));
            string outPath = Arg("--out", Path.Combine(root, "artifacts", "neon", "phase3_quest_report.md"));
            string? logDir = Arg("--logdir", "") is { Length: > 0 } ld ? ld : null;
            Console.WriteLine($"載入遊戲資料…（主角 {string.Join(",", heroes)}，最多 {days} 天，種子 {seed}，每局最多 {maxSteps} 步／{minutes} 分鐘）");
            var data = Uw4.Bot.Harness.BotSession.GameData.Load(root);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string? record = Arg("--record", "") is { Length: > 0 } rp ? rp : null;
            var stats = Uw4.Bot.Quest.QuestRunner.Run(data, knowledge, heroes, days, seed, maxSteps, TimeSpan.FromMinutes(minutes), Console.WriteLine, record, fastMode);
            if (record != null) Console.WriteLine($"動作錄製：{record}{(heroes.Count > 1 ? "（多位主角各一檔：<檔名>_hero<N>.json）" : "")}");
            string report = Uw4.Bot.Quest.QuestRunner.Report(stats, days, seed, maxSteps, minutes, sw.Elapsed.TotalSeconds);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            File.WriteAllText(outPath, report, new UTF8Encoding(false));
            if (logDir != null)
            {
                Directory.CreateDirectory(logDir);
                foreach (var st in stats)
                {
                    File.WriteAllLines(Path.Combine(logDir, $"quest_{st.Hero}.log"), st.Log, new UTF8Encoding(false));
                    File.WriteAllLines(Path.Combine(logDir, $"quest_{st.Hero}_diag.log"), st.Diagnostics.Append("=== 前緣 ===").Append(st.FinalFrontier), new UTF8Encoding(false));
                }
            }
            Console.WriteLine($"已寫出 {outPath}");
            return stats.Count == heroes.Count ? 0 : 1;
        }
    case "powerdiag":
        {
            // Phase 3.9 診斷：powerdiag [--hero 0] —— 新遊戲時所有電腦艦隊的戰力估計（舊口徑 220×船數 vs 新口徑 WarPower）與砲彈威力分布。
            int hero = int.Parse(Arg("--hero", "0"));
            var data = Uw4.Bot.Harness.BotSession.GameData.Load(root);
            var bs = Uw4.Bot.Harness.BotSession.StartHero(data, hero, 1);
            var wp = new Uw4.Bot.Player.WarPower(bs);
            var w = bs.World;
            var rows = new List<(int Force, int Ships, double Old, double New)>();
            for (int i = 0; i < w.Fleets.Length; i++)
            {
                if (i == w.PlayerFleetId) continue;
                var f = w.Fleets[i];
                int n = f.ShipInstanceIds.Count(id => id != Uw4.Data.Uw4Constants.NO_SHIP);
                if (n == 0) continue;
                rows.Add((wp.FleetForceOf(f), n, n * 220.0, wp.FleetPower(f)));
            }
            Console.WriteLine($"我方 {wp.MyPower():F0}；電腦艦隊 {rows.Count} 支");
            foreach (var g in rows.GroupBy(r => r.Force).OrderByDescending(g => g.Max(r => r.New)).Take(30))
                Console.WriteLine($"勢力 {g.Key}：{g.Count()} 支，船 {g.Sum(r => r.Ships)}，舊估最強 {g.Max(r => r.Old):F0}，新估最強 {g.Max(r => r.New):F0}，新估平均 {g.Average(r => r.New):F0}");
            var shells = new List<double>();
            for (int k = 0; k < data.Texts.Battle.NpcShips.Count; k++) { var t = data.Texts.Battle.NpcShips[k]; if (t.ShipTypeId < 34) shells.Add(wp.Shell(t.CannonId, t.RoomTypes)); }
            shells.Sort();
            Console.WriteLine($"範本船 {shells.Count} 艘砲彈威力：最小 {shells[0]}、中位 {shells[shells.Count / 2]}、最大 {shells[^1]}、平均 {shells.Average():F1}");
            return 0;
        }
    case "mapdiag":
        {
            // Phase 3.9 診斷：mapdiag --x 像素 --y 像素 [--r 半徑格數 24] —— 印出附近的通行等級（0 陸、1..3 海）與城鎮入口。
            int cx = int.Parse(Arg("--x", "0")), cy = int.Parse(Arg("--y", "0")), rad = int.Parse(Arg("--r", "24"));
            var data = Uw4.Bot.Harness.BotSession.GameData.Load(root);
            var bs = Uw4.Bot.Harness.BotSession.StartHero(data, int.Parse(Arg("--hero", "0")), 1);
            var rb = bs.Queries.For(bs.World);
            var pm = Uw4.Bot.Nav.PassMap.Shared(rb.Sailing);
            int T = Uw4.Bot.Nav.PassMap.Tile, tx0 = cx / T, ty0 = cy / T;
            var marks = new Dictionary<(int, int), char>();
            for (int t = 0; t < Math.Min(Uw4.Data.Uw4Constants.TOWN_COUNT, bs.World.TownStatics.Length); t++)
            {
                var st = bs.World.TownStatics[t];
                if (Math.Abs(st.MapX / T - tx0) <= rad && Math.Abs(st.MapY / T - ty0) <= rad)
                {
                    marks[(st.MapX / T, st.MapY / T)] = 'T';
                    marks[(st.SeaEntryX / T, st.SeaEntryY / T)] = 'E';
                    Console.WriteLine($"{bs.TownName(t)}#{t} 中心 ({st.MapX},{st.MapY}) 入口 ({st.SeaEntryX},{st.SeaEntryY})");
                }
            }
            Console.WriteLine($"每格 {T} 像素；左上 ({(tx0 - rad) * T},{(ty0 - rad) * T})；* = 指定點");
            for (int ty = ty0 - rad; ty <= ty0 + rad; ty++)
            {
                var sb = new StringBuilder();
                for (int tx = tx0 - rad; tx <= tx0 + rad; tx++)
                    sb.Append(tx == tx0 && ty == ty0 ? '*' : marks.TryGetValue((tx, ty), out char m) ? m : pm.Level(tx, ty) switch { 0 => '#', 1 => '.', 2 => ':', _ => ' ' });
                Console.WriteLine(sb.ToString());
            }
            return 0;
        }
    case "trigger" when args.Length >= 3 && int.TryParse(args[1], out int th) && int.TryParse(args[2], out int tev):
        {
            // 印出某劇本某事件的原始觸發記錄（地點、日期、前置、條件池）；除錯用。
            foreach (var r in CoreBridge.Records(knowledge.Hero(th)).Where(r => r.EventNumber == tev))
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(r, new System.Text.Json.JsonSerializerOptions { IncludeFields = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        }
    case "tape-replay" when args.Length >= 2:
        {
            // Phase 4.1：tape-replay <ActionTape 路徑> —— 重播 quest --record 錄下的帶子，逐筆比對狀態雜湊與 EndingRequested，印出 SHA-256。
            var data = Uw4.Bot.Harness.BotSession.GameData.Load(root);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var rr = Uw4.Bot.Harness.TapeReplay.Run(data, args[1], Console.WriteLine);
            Console.WriteLine($"帶子 SHA-256：{rr.Sha256}");
            Console.WriteLine($"動作 {rr.Actions} 筆（結果不一致 {rr.ActionMismatches}）、狀態雜湊 {rr.HashMatches}/{rr.Hashes} 一致；重播到第 {rr.Days} 天（{sw.Elapsed.TotalSeconds:F0} 秒）");
            Console.WriteLine($"EndingRequested：帶子 {rr.TapeEnding}、重播 {rr.ReplayEnding}；帶子停止原因：{rr.StopReason}");
            if (rr.FirstDiff != null) Console.WriteLine($"第一個偏差：{rr.FirstDiff}");
            bool ok = rr.FirstDiff == null && rr.ActionMismatches == 0 && rr.HashMatches == rr.Hashes && rr.TapeEnding == rr.ReplayEnding;
            Console.WriteLine(ok ? "重播驗證：100% 一致" : "重播驗證：不一致");
            return ok ? 0 : 3;
        }
    case "video-tape":
        {
            // 任務 W：video-tape [--hero 0] [--seed 20261124] [--bot-seed 20261124] [--out artifacts/neon/video_trial/headless.tape.jsonl]
            //                    [--max-ops 60000] [--replay 既有帶子（只重播比對，不產新帶）]
            int hero = int.Parse(Arg("--hero", "0"));
            uint seed = uint.Parse(Arg("--seed", "20261124"));
            uint botSeed = uint.Parse(Arg("--bot-seed", "20261124"));
            int maxOps = int.Parse(Arg("--max-ops", "60000"));
            string outPath = Path.GetFullPath(Arg("--out", Path.Combine(root, "artifacts", "neon", "video_trial", "headless.tape.jsonl")));
            string replayOnly = Arg("--replay", "");
            var data = Uw4.Bot.Harness.BotSession.GameData.Load(root);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string tapePath = outPath;
            if (replayOnly.Length == 0)
            {
                Console.WriteLine($"產生無頭操作帶：主角 {hero}、遊戲種子 {seed}、Bot 種子 {botSeed} → {outPath}");
                var rec = Uw4.Bot.Video.HeadlessVideo.Record(data, hero, seed, botSeed, outPath, maxOps, Console.WriteLine, GitHead(root));
                Console.WriteLine($"產帶結束：{rec.Stop}，{rec.Ops} 筆操作、遊戲經過 {rec.Days} 天、{sw.Elapsed.TotalSeconds:F1} 秒；休達成交 {(rec.Policy.Sale is { } sl ? $"{sl.Before}→{sl.After}" : "無")}");
                if (rec.Stop != "劇本完成") return 2;
            }
            else tapePath = Path.GetFullPath(replayOnly);
            sw.Restart();
            var tape = Uw4.Bot.Video.TapeFile.Load(tapePath);
            var rp = Uw4.Bot.Video.HeadlessVideo.Replay(data, tape);
            bool endOk = tape.End == null || (tape.End.RuleSig == rp.EndRule && tape.End.FlowSig == rp.EndFlow);
            Console.WriteLine($"無頭自重播：{rp.Matched}/{rp.Total} 筆一致、終點簽章{(endOk ? "相同" : "不同")}（{sw.Elapsed.TotalSeconds:F1} 秒）");
            if (rp.First is { } f) Console.WriteLine($"  第一個偏差：第 {f.N} 筆 {f.Detail}");
            string summary = Path.ChangeExtension(tapePath, ".selfreplay.txt");
            File.WriteAllText(summary, $"tape={tapePath}\ntotal={rp.Total}\nmatched={rp.Matched}\nend_ok={endOk}\nend_rule={rp.EndRule}\nend_flow={rp.EndFlow}\nfirst_diff={rp.First?.N.ToString() ?? "none"} {rp.First?.Detail}\nseconds={sw.Elapsed.TotalSeconds:F1}\n", new UTF8Encoding(false));
            return rp.First == null && endOk ? 0 : 3;
        }
    default:
        Console.Error.WriteLine("用法：video-tape [--hero 0] [--seed 20261124] [--out 路徑] [--replay 帶子] ｜ audit [--out 路徑] ｜ deps <主角> <事件編號> ｜ survive [--heroes 0,1,…] [--days 730] [--seed 1] [--max-steps 100000] [--out 路徑] ｜ quest [--heroes 0,1,…] [--max-days 3650] [--seed 1] [--max-steps 250000] [--minutes 3] [--out 路徑]");
        return 1;
}

bool HasFlag(string name) => Array.IndexOf(args, name) >= 0;

string Arg(string name, string fallback)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
}

static string ResolveRoot(string explicitRoot)
{
    static bool IsGameRoot(string? dir)
        => !string.IsNullOrWhiteSpace(dir)
           && Directory.Exists(Path.Combine(dir, "data"))
           && Directory.Exists(Path.Combine(dir, "saves"));

    if (IsGameRoot(explicitRoot)) return Path.GetFullPath(explicitRoot);
    string? env = Environment.GetEnvironmentVariable("UW4_ROOT");
    if (IsGameRoot(env)) return Path.GetFullPath(env!);

    foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
    {
        string? dir = Path.GetFullPath(start);
        while (dir != null)
        {
            if (IsGameRoot(dir)) return dir;
            string sibling = Path.Combine(dir, "UW4_PPO_core");
            if (IsGameRoot(sibling)) return sibling;
            dir = Path.GetDirectoryName(dir);
        }
    }
    throw new InvalidOperationException("找不到遊戲資料根目錄（請傳 --root <目錄> 或設環境變數 UW4_ROOT，需含 data/ 與 saves/）");
}

static string GitHead(string root)
{
    try
    {
        string dotGit = Path.Combine(root, ".git");
        string gitDir = dotGit;
        if (File.Exists(dotGit))
        {
            string ptr = File.ReadAllText(dotGit).Trim();
            if (ptr.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                gitDir = Path.GetFullPath(Path.Combine(root, ptr[7..].Trim()));
        }
        string head = File.ReadAllText(Path.Combine(gitDir, "HEAD")).Trim();
        if (!head.StartsWith("ref: ", StringComparison.Ordinal)) return head[..Math.Min(12, head.Length)];
        string refPath = Path.Combine(gitDir, head[5..].Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(refPath)) return File.ReadAllText(refPath).Trim()[..12];
        string packed = Path.Combine(gitDir, "packed-refs");
        string? line = File.Exists(packed) ? File.ReadLines(packed).FirstOrDefault(l => l.EndsWith(head[5..], StringComparison.Ordinal)) : null;
        return line?[..12] ?? "?";
    }
    catch { return "?"; }
}
