"""Like param_queue.py, but pre-checks seeds 101-108: if every run equals U_baseline (Days+Steps), the param doesn't bind -> skip."""
import json, subprocess, sys, time
from pathlib import Path
R = Path("/mnt/project-files/ppo-experiments/results")
q = json.loads(Path(sys.argv[1]).read_text()); seeds = sys.argv[2]; maxd = sys.argv[3]
base = {r["Seed"]: (r.get("Days"), r.get("Steps")) for r in map(json.loads, (R / "ps_U_baseline.jsonl").read_text().splitlines())}
def run(tag, env, s):
    envs = [f"{k}={v}" for k, v in env.items()]
    subprocess.run(["python3", "/home/claude/exp/scripts/sweep.py", "--tag", "ps_" + tag, "--seeds", s, "--max-days", maxd,
                    "--bin", "/home/claude/bin_tun2/Uw4.Rl.Bot", "--env"] + envs, stdout=subprocess.DEVNULL)
for c in q:
    print(time.strftime("%H:%M:%S"), "RUN", c["tag"], flush=True)
    run(c["tag"], c["env"], "101-108")
    rs = [json.loads(l) for l in (R / f"ps_{c['tag']}.jsonl").read_text().splitlines()]
    if all(base.get(r["Seed"]) == (r.get("Days"), r.get("Steps")) for r in rs if r["Seed"] <= 108):
        print("   nonbinding on 101-108, skip", flush=True); continue
    run(c["tag"], c["env"], seeds)
print("QUEUE_DONE", flush=True)
