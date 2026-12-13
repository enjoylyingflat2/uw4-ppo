"""Segment-by-segment branch search for the Huamei route bot (Claude line, TAS rules: forks from a saved world, no dice edits).

For each milestone step M_i (a route-step name prefix):
  1. take the fork snapshot dumped when M_i started (the first one comes from a run from the title),
  2. resume it with HM_WAIT_AT="M_i:k" for k in KS (rest k days first: new weather and dice afterwards),
     stop when M_i is done (HM_STOP_AT), keep the k that finishes earliest,
  3. rerun that branch with HM_DUMP_AT=M_{i+1} to get the next fork snapshot.
Every resume is deterministic (checked: same steps and days as the continuous run).

usage: python seg_search.py <outdir> <milestone1> <milestone2> ...   (env: HM_EARLY etc. pass through)
"""
import json, os, subprocess, sys, concurrent.futures as cf

BOT = r"D:/UW4_PPO/huamei/duet_src/duet/HuameiBot/bin/Release/net10.0/HuameiBot.dll"
GAME = "D:/UW4_PPO_dottas"
KS = [int(x) for x in os.environ.get("SEG_KS", "0,1,2,3,4,5,6,8").split(",")]
JOBS = int(os.environ.get("SEG_JOBS", "6"))
MAXD = os.environ.get("SEG_MAXD", "4500")


def run(env_extra, log):
    env = dict(os.environ)
    env.update(env_extra)
    cmd = ["dotnet", BOT, "run", "--game", GAME, "--seed", env.get("SEG_SEED", "6"), "--stage", "route",
           "--max-days", MAXD, "--max-steps", "30000000", "--minutes", "8", "--log", log]
    out = subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace").stdout
    line = next((l for l in out.splitlines() if "HUAMEI_JSON:" in l), None)
    return json.loads(line.split("HUAMEI_JSON:", 1)[1]) if line else {"Stop": "no result", "Days": 10**9}


def dump(outdir, snap, prefix, extra):
    """Run from snap (or the title) until `prefix` starts; return the new snapshot path."""
    d = os.path.join(outdir, "snaps", prefix.replace(" ", "_")[:20])
    os.makedirs(d, exist_ok=True)
    for f in os.listdir(d):
        os.remove(os.path.join(d, f))
    env = {"HM_DUMP_AT": prefix, "HM_DUMP_DIR": d, "HM_STOP_AFTER_DUMP": "1", **extra}
    if snap:
        env["HM_RESUME"] = snap
    r = run(env, os.path.join(outdir, f"dump_{len(os.listdir(outdir))}.log"))
    files = [os.path.join(d, f) for f in os.listdir(d)]
    return (files[0] if files else None), r


def main():
    outdir, ms = sys.argv[1], sys.argv[2:]
    os.makedirs(outdir, exist_ok=True)
    snap, chosen = None, {}
    snap, r = dump(outdir, None, ms[0], {})
    print(f"start {ms[0]}: {r.get('Stop')}", flush=True)
    for i, m in enumerate(ms):
        if not snap:
            print(f"no snapshot for {m}, stop", flush=True)
            break
        def trial(k):
            env = {"HM_RESUME": snap, "HM_WAIT_AT": f"{m}:{k}", "HM_STOP_AT": m, "HM_WAIT_ALL": wait_all()}
            res = run(env, os.path.join(outdir, f"t{i}_k{k}.log"))
            stop = res.get("Stop", "")
            day = int(stop.split("day ")[-1]) if stop.startswith("stop-at") or stop.startswith("ending") else 10**6 + res.get("Days", 0)
            return k, day, stop
        def wait_all():
            return ";".join(f"{p}:{v}" for p, v in chosen.items())
        with cf.ThreadPoolExecutor(JOBS) as ex:
            res = sorted(ex.map(trial, KS), key=lambda x: (x[1], x[0]))
        best_k, best_day, best_stop = res[0]
        print(f"[{i}] {m}: " + "  ".join(f"k{k}={d if d < 10**6 else 'X'}" for k, d, _ in sorted(res)) + f"  -> k={best_k} day {best_day}", flush=True)
        chosen[m] = best_k
        if best_day >= 10**6:
            print(f"   no branch finishes {m}: {best_stop}", flush=True)
            break
        if i + 1 < len(ms):
            snap, r = dump(outdir, snap, ms[i + 1], {"HM_WAIT_AT": f"{m}:{best_k}"})
            print(f"   fork at {ms[i + 1]}: {r.get('Stop')}", flush=True)
    json.dump(chosen, open(os.path.join(outdir, "chosen.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("chosen", chosen, flush=True)


if __name__ == "__main__":
    main()
