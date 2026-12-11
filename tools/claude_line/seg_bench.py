"""Segment benchmark: resume every s<seed>_p<phase>.json snapshot of one phase in parallel and log one jsonl row per seed.

Snapshots come from a normal run with UW4SR_DUMP_PHASES=<dir>. Dev benchmarking only (the showcase run never loads).

  python seg_bench.py --bot /content/uw4/bot --root /content/uw4 --snaps /content/snaps --phase 8 \
      --out /content/drive/MyDrive/seg/p8_fast.jsonl --env UW4SR_KNIFE=1 UW4SR_P8_FAST=1 [--until-phase 8] [--workers 8]

Row: seed, phase, start (phase start day), end (first day of a later phase, -1 if never), final (last day), ok, fail, stop.
Seeds already in --out are skipped, so a disconnected Colab can rerun the same command.
"""
import argparse, concurrent.futures, json, os, re, subprocess, time
from pathlib import Path

ap = argparse.ArgumentParser()
ap.add_argument("--bot", required=True, help="dir with the Uw4.Rl.Bot executable")
ap.add_argument("--root", required=True, help="game root (data/, saves/)")
ap.add_argument("--snaps", required=True)
ap.add_argument("--phase", type=int, required=True)
ap.add_argument("--out", required=True)
ap.add_argument("--env", nargs="*", default=[], help="KEY=VALUE flags for the resumed runs")
ap.add_argument("--until-phase", type=int, default=-1, help="stop when a later phase starts (-1: run to the end)")
ap.add_argument("--workers", type=int, default=os.cpu_count() or 2)
ap.add_argument("--max-days", default="8000")
ap.add_argument("--minutes", default="12")
a = ap.parse_args()

exe = next(p for p in (Path(a.bot) / "Uw4.Rl.Bot", Path(a.bot) / "Uw4.Rl.Bot.exe") if p.exists())
env = dict(os.environ, **dict(kv.split("=", 1) for kv in a.env))
out = Path(a.out)
out.parent.mkdir(parents=True, exist_ok=True)
done = {json.loads(l)["seed"] for l in out.read_text(encoding="utf-8").splitlines() if l.strip()} if out.exists() else set()
snaps = sorted(Path(a.snaps).glob(f"s*_p{a.phase}.json"), key=lambda p: int(p.name[1:].split("_")[0]))
snaps = [p for p in snaps if int(p.name[1:].split("_")[0]) not in done]


def run(snap):
    seed = int(snap.name[1:].split("_")[0])
    start = json.loads(snap.read_text(encoding="utf-8"))["day"]
    cmd = [str(exe), "woodin-speedrun", "--root", a.root, "--gate", "4", "--resume", str(snap), "--until-phase", str(a.until_phase),
           "--max-days", a.max_days, "--max-steps", "400000", "--minutes", a.minutes]
    t0 = time.time()
    p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", env=env)
    m = re.search(r"SPEEDRUN_JSON:(\{.*\})", p.stdout)
    r = json.loads(m.group(1)) if m else {"Days": -1, "Gate4Ok": False, "FailCode": f"ExecErr({p.returncode})", "Stop": p.stderr[-300:], "PhaseDays": []}
    later = [d for d in r["PhaseDays"][a.phase + 1:] if d >= 0]
    end = min(later) if later else (r["Days"] if r["Gate4Ok"] else -1)
    return {"seed": seed, "phase": a.phase, "start": start, "end": end, "final": r["Days"], "ok": r["Gate4Ok"],
            "fail": r["FailCode"], "stop": r["Stop"], "env": a.env, "sec": round(time.time() - t0, 1)}


with concurrent.futures.ThreadPoolExecutor(max_workers=a.workers) as ex, open(out, "a", encoding="utf-8") as f:
    for fut in concurrent.futures.as_completed([ex.submit(run, s) for s in snaps]):
        row = fut.result()
        f.write(json.dumps(row, ensure_ascii=False) + "\n")
        f.flush()
        print(f"s{row['seed']} P{a.phase} d{row['start']} -> end {row['end']} final {row['final']} {row['fail']}", flush=True)
