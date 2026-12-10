"""Round 25 Colab driver: run variants A/B/C x seeds 1-32, append each result to Google Drive immediately (survives disconnects)."""
import concurrent.futures, json, os, re, subprocess, time
from pathlib import Path

OUT = Path("/content/drive/MyDrive/uw4_r25")
OUT.mkdir(parents=True, exist_ok=True)
BIN, ROOT = "/content/uw4/bot/Uw4.Rl.Bot", "/content/uw4"
VARIANTS = {
    "A": {"UW4SR_KITE": "6", "UW4SR_VILLAGE": "1", "UW4SR_WAF11": "1"},
    "B": {"UW4SR_KITE": "2,3,6", "UW4SR_VILLAGE": "1", "UW4SR_WAF11": "1"},
    "C": {"UW4SR_KITE": "6"},
}


def done_seeds(v):
    f = OUT / f"{v}.jsonl"
    if not f.exists():
        return set()
    return {json.loads(l)["Seed"] for l in f.read_text(encoding="utf-8").splitlines() if l.strip()}


def run(v, seed):
    env = dict(os.environ, **VARIANTS[v])
    cmd = [BIN, "woodin-speedrun", "--root", ROOT, "--gate", "4", "--seed", str(seed),
           "--max-days", "8000", "--max-steps", "400000", "--minutes", "12"]
    t0 = time.time()
    p = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", env=env)
    m = re.search(r"SPEEDRUN_JSON:(\{.*\})", p.stdout)
    rec = json.loads(m.group(1)) if m else {"Seed": seed, "Gate4Ok": False, "Days": -1, "FailCode": f"ExecErr({p.returncode})", "Stop": p.stderr[-300:]}
    rec["Variant"], rec["WallSec"] = v, round(time.time() - t0, 1)
    return v, rec


jobs = [(v, s) for v in VARIANTS for s in range(1, 33) if s not in done_seeds(v)]
with concurrent.futures.ThreadPoolExecutor(max_workers=os.cpu_count() or 2) as ex:
    for fut in concurrent.futures.as_completed([ex.submit(run, v, s) for v, s in jobs]):
        v, r = fut.result()
        with open(OUT / f"{v}.jsonl", "a", encoding="utf-8") as f:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
        with open(OUT / "progress.log", "a", encoding="utf-8") as f:
            f.write(f"{time.strftime('%H:%M:%S')} {v} s{r['Seed']:02d} ok={r.get('Gate4Ok')} d={r.get('Days')} 194={r.get('Proof194Day')} 193={r.get('Proof193Day')} 192={r.get('Proof192Day')} {r.get('FailCode','')}\n")
(OUT / "ALL_DONE").write_text(time.strftime("%Y-%m-%d %H:%M:%S"))
