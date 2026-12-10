"""Resume-safe sweep: run woodin-speedrun over seeds, append one JSON line per seed to <out>.jsonl.
Usage: python3 sweep.py --tag NAME --seeds 33-500 --max-days 4600 [--env K=V ...] [--workers 4]"""
import argparse, concurrent.futures, json, os, re, subprocess, time
from pathlib import Path

BIN = "/home/claude/enjoylyingflat2/uw4-ppo/csharp/Uw4.Rl.Bot/bin/Release/net10.0/Uw4.Rl.Bot"
ROOT = "/home/claude/uw4-game"
OUTDIR = Path("/mnt/project-files/ppo-experiments/results")

def seeds_of(spec):
    out = []
    for p in spec.split(","):
        if "-" in p:
            a, b = p.split("-"); out += range(int(a), int(b) + 1)
        elif p: out.append(int(p))
    return out

def run(bin_, seed, max_days, max_steps, env):
    cmd = [bin_, "woodin-speedrun", "--root", ROOT, "--gate", "4", "--seed", str(seed),
           "--max-days", str(max_days), "--max-steps", str(max_steps), "--minutes", "12"]
    t0 = time.time()
    p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", env=dict(os.environ, **env))
    m = re.search(r"SPEEDRUN_JSON:(\{.*\})", p.stdout)
    rec = json.loads(m.group(1)) if m else {"Seed": seed, "Gate4Ok": False, "Days": -1, "FailCode": f"ExecErr({p.returncode})", "Stop": p.stderr[-300:]}
    rec["WallSec"] = round(time.time() - t0, 1)
    return rec

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--tag", required=True); ap.add_argument("--seeds", required=True)
    ap.add_argument("--max-days", type=int, default=8000); ap.add_argument("--max-steps", type=int, default=400000)
    ap.add_argument("--env", nargs="*", default=[]); ap.add_argument("--workers", type=int, default=4)
    ap.add_argument("--bin", default=BIN)
    a = ap.parse_args()
    env = dict(kv.split("=", 1) for kv in a.env)
    OUTDIR.mkdir(parents=True, exist_ok=True)
    out = OUTDIR / f"{a.tag}.jsonl"
    done = set()
    if out.exists():
        done = {json.loads(l)["Seed"] for l in out.read_text(encoding="utf-8").splitlines() if l.strip()}
    todo = [s for s in seeds_of(a.seeds) if s not in done]
    print(f"[{a.tag}] env={env} max_days={a.max_days} todo={len(todo)} done={len(done)}", flush=True)
    with concurrent.futures.ThreadPoolExecutor(a.workers) as ex:
        for f in concurrent.futures.as_completed([ex.submit(run, a.bin, s, a.max_days, a.max_steps, env) for s in todo]):
            r = f.result(); r["Tag"] = a.tag; r["Env"] = env; r["MaxDays"] = a.max_days
            with open(out, "a", encoding="utf-8") as fh: fh.write(json.dumps(r, ensure_ascii=False) + "\n")
            tagx = "CLEAR" if r.get("Gate4Ok") else r.get("FailCode", "")
            print(f"s{r['Seed']} {tagx} d={r.get('Days')} 192={r.get('Proof192Day')} 198={r.get('Proof198Day')} ({r['WallSec']}s)", flush=True)
    print("SWEEP_DONE", flush=True)

if __name__ == "__main__":
    main()
