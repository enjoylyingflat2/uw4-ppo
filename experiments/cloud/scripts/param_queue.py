"""Run a queue of parameter configs (each = env dict) over the same seeds with bin_tun; resume-safe via sweep.py-style jsonl.
queue file: JSON list of {"tag":..., "env":{...}}. Results -> /mnt/project-files/ppo-experiments/results/ps_<tag>.jsonl"""
import json, subprocess, sys, time
from pathlib import Path
q = json.loads(Path(sys.argv[1]).read_text())
seeds = sys.argv[2] if len(sys.argv) > 2 else "1-32"
maxd = sys.argv[3] if len(sys.argv) > 3 else "6000"
for c in q:
    envs = [f"{k}={v}" for k, v in c["env"].items()]
    cmd = ["python3", "/home/claude/exp/scripts/sweep.py", "--tag", "ps_" + c["tag"], "--seeds", seeds, "--max-days", maxd,
           "--bin", "/home/claude/bin_tun2/Uw4.Rl.Bot"] + (["--env"] + envs if envs else [])
    print(time.strftime("%H:%M:%S"), "RUN", c["tag"], envs, flush=True)
    subprocess.run(cmd, stdout=subprocess.DEVNULL)
print("QUEUE_DONE", flush=True)
