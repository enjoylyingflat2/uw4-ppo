// duet/huamei-a：李華梅路線 Bot。
//   run   --game <遊戲倉庫> --seed <uint> [--max-days N] [--minutes M] [--tape out.tape.jsonl] [--log out.log]
// 不給 --tape 是搜尋模式（直接送、不簽章，行為與錄帶相同）；給了就全程經同一個 TrialDriver 寫 uw4-video-tape/1。
using System.Text;
using System.Text.Json;
using Uw4.Bot.Harness;
using Uw4.Bot.Speedrun;

string Arg(string name, string def) { int i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : def; }
string cmd = args.Length > 0 ? args[0] : "run";
string game = Path.GetFullPath(Arg("--game", Path.Combine(AppContext.BaseDirectory, "../../../../../../uw4-game")));
switch (cmd)
{
    case "run":
        {
            string? tape = Arg("--tape", "") is { Length: > 0 } t ? Path.GetFullPath(t) : null;
            string commit = "";
            if (tape != null)
            {
                var psi = new System.Diagnostics.ProcessStartInfo("git", $"-C \"{game}\" rev-parse HEAD") { RedirectStandardOutput = true };
                commit = System.Diagnostics.Process.Start(psi)!.StandardOutput.ReadToEnd().Trim();
            }
            var cfg = new HuameiConfig(Seed: uint.Parse(Arg("--seed", "1")), MaxDays: long.Parse(Arg("--max-days", "3650")),
                MaxSteps: int.Parse(Arg("--max-steps", "3000000")), Minutes: double.Parse(Arg("--minutes", "30")),
                Stage: Arg("--stage", "econ"), TapePath: tape, Commit: commit);
            var runner = new HuameiRunner(BotSession.GameData.Load(game), cfg);
            var res = runner.Run();
            string log = Arg("--log", "");
            if (log.Length > 0)
            {
                File.WriteAllLines(log, runner.Log, new UTF8Encoding(false));
                File.WriteAllLines(log + ".visits.txt", runner.Visits, new UTF8Encoding(false));
            }
            Console.WriteLine("HUAMEI_JSON:" + JsonSerializer.Serialize(res, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        }
    default:
        Console.Error.WriteLine($"unknown command {cmd}");
        return 2;
}
