"""Milestone beam search over Duet's Huamei route bot (claude line, B / TAS category).

The bot is deterministic for (seed, HM_BRANCH). HM_BRANCH="d0:s0;d1:s1;..." makes departures after day d_i
idle k ticks at anchor, k drawn from Random(s_i). Appending a new "D:s" only changes play after day D, so a
child replays its parent's prefix exactly and then diverges: snapshot branching without touching Core.

Score at the segment end: (route steps done, proofs, gold). Keep the top K, expand each into B children.
Usage: python beam.py <bot.dll> <game> <outdir> [seg_days=40] [K=4] [B=6] [max_day=520] [jobs=4] [seeds=1-8]
Env vars for the bot (HM_ABACUS etc.) pass through.
"""
import json, os, subprocess, sys, re
from concurrent.futures import ThreadPoolExecutor

dll, game, out = sys.argv[1], sys.argv[2], sys.argv[3]
SEG = int(sys.argv[4]) if len(sys.argv) > 4 else 40
K = int(sys.argv[5]) if len(sys.argv) > 5 else 4
B = int(sys.argv[6]) if len(sys.argv) > 6 else 6
MAXD = int(sys.argv[7]) if len(sys.argv) > 7 else 520
JOBS = int(sys.argv[8]) if len(sys.argv) > 8 else 4
SEEDS = sys.argv[9] if len(sys.argv) > 9 else "1-8"
a, b = SEEDS.split("-")
seeds = list(range(int(a), int(b) + 1))
os.makedirs(out, exist_ok=True)
cache = {}


def run(seed, branch, days):
    key = (seed, branch, days)
    if key in cache:
        return cache[key]
    log = os.path.join(out, f"run_{abs(hash(key)) % 10**10}.log")
    env = dict(os.environ, HM_BRANCH=branch)
    p = subprocess.run(["dotnet", dll, "run", "--game", game, "--seed", str(seed), "--stage", "route",
                        "--max-days", str(days), "--log", log], env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
    m = re.search(r"HUAMEI_JSON:(\{.*\})", p.stdout)
    j = json.loads(m.group(1)) if m else {"Gold": 0, "Proofs": 0, "ProofDays": [], "Days": days}
    done = []
    try:
        for line in open(log, encoding="utf-8", errors="replace"):
            mm = re.match(r"\[ROUTE\] d(\d+) done:", line)
            if mm:
                done.append(int(mm.group(1)))
        os.remove(log)
    except OSError:
        pass
    r = {"seed": seed, "branch": branch, "days": days, "gold": j.get("Gold", 0), "proofs": j.get("Proofs", 0),
         "proofDays": j.get("ProofDays", []), "done": len(done), "lastDone": done[-1] if done else 0, "stop": j.get("Stop", "")}
    cache[key] = r
    return r


def score(r):
    # more steps first; then earlier last step; then gold
    return (r["proofs"], r["done"], -r["lastDone"], r["gold"])


beam = [(s, "") for s in seeds]
day = 0
hist = []
with ThreadPoolExecutor(JOBS) as ex:
    # baseline: every seed with no branching, full length
    base = list(ex.map(lambda s: run(s, "", MAXD), seeds))
    for r in base:
        print("BASE", r["seed"], r["proofDays"], r["gold"], flush=True)
    while day < MAXD:
        end = min(day + SEG, MAXD)
        cands = []
        for (s, br) in beam:
            cands.append((s, br))  # parent continues unbranched
            for c in range(B):
                tag = f"{day}:{s * 1000003 + day * 97 + c * 7919 + 1}"
                cands.append((s, (br + ";" if br else "") + tag))
        res = list(ex.map(lambda sb: run(sb[0], sb[1], end), cands))
        res.sort(key=score, reverse=True)
        seen, nb = set(), []
        for r in res:
            k = (r["seed"], r["done"], r["lastDone"], r["gold"])
            if k in seen:
                continue
            seen.add(k)
            nb.append((r["seed"], r["branch"]))
            if len(nb) >= K:
                break
        top = res[0]
        print(f"SEG d{day}-{end}: runs {len(cands)} best seed {top['seed']} done {top['done']} last d{top['lastDone']} gold {top['gold']} proofs {top['proofDays']}", flush=True)
        hist.append({"from": day, "to": end, "top": res[:K]})
        beam = nb
        day = end
    final = sorted(ex.map(lambda sb: run(sb[0], sb[1], MAXD), beam), key=score, reverse=True)
for r in final:
    print("FINAL", r["seed"], r["proofDays"], r["gold"], r["branch"], flush=True)
json.dump({"base": base, "hist": hist, "final": final}, open(os.path.join(out, "beam.json"), "w"), indent=1)
