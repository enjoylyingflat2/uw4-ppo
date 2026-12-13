"""Beam version of seg_search.py: keep the best B fork points per milestone instead of one.

One run per (parent, k): resume the parent snapshot, rest k days at the first port of milestone M_i (HM_WAIT_AT),
and dump + stop when milestone M_{i+1} starts. Score = the day M_{i+1} starts. The last milestone stops at its end.
TAS rules: forks from saved worlds only, no dice edits.

usage: python seg_beam.py <outdir> <milestone1> <milestone2> ...   (env: SEG_KS, SEG_JOBS, SEG_BEAM, HM_* pass through)
"""
import json, os, re, subprocess, sys, concurrent.futures as cf

BOT = r"D:/UW4_PPO/huamei/duet_src/duet/HuameiBot/bin/Release/net10.0/HuameiBot.dll"
GAME = "D:/UW4_PPO_dottas"
KS = [int(x) for x in os.environ.get("SEG_KS", "0,1,2,3,4,5,6,8").split(",")]
JOBS = int(os.environ.get("SEG_JOBS", "5"))
BEAM = int(os.environ.get("SEG_BEAM", "3"))
MAXD = os.environ.get("SEG_MAXD", "4500")
INF = 10 ** 6


def run(env_extra, log):
    env = dict(os.environ)
    env.update(env_extra)
    cmd = ["dotnet", BOT, "run", "--game", GAME, "--seed", env.get("SEG_SEED", "6"), "--stage", "route",
           "--max-days", MAXD, "--max-steps", "30000000", "--minutes", "8", "--log", log]
    out = subprocess.run(cmd, env=env, capture_output=True, text=True, encoding="utf-8", errors="replace").stdout
    line = next((l for l in out.splitlines() if "HUAMEI_JSON:" in l), None)
    return json.loads(line.split("HUAMEI_JSON:", 1)[1]) if line else {"Stop": "no result", "Days": INF}


def step(outdir, tag, parent, m, k, nxt):
    """Resume parent (None = title), wait k at milestone m, run until nxt starts (dump) or m ends (last)."""
    env = {"HM_WAIT_AT": f"{m}:{k}"}
    if parent:
        env["HM_RESUME"] = parent
    d = os.path.join(outdir, "snaps", tag)
    if nxt:
        os.makedirs(d, exist_ok=True)
        for f in os.listdir(d):
            os.remove(os.path.join(d, f))
        env.update({"HM_DUMP_AT": nxt, "HM_DUMP_DIR": d, "HM_STOP_AFTER_DUMP": "1"})
    else:
        env["HM_STOP_AT"] = m
    r = run(env, os.path.join(outdir, f"{tag}.log"))
    if nxt:
        files = [f for f in os.listdir(d) if f.endswith(".json")]
        if not files:
            return INF, None, r.get("Stop", "")
        day = int(re.search(r"_d(\d+)", files[0]).group(1))
        return day, os.path.join(d, files[0]), r.get("Stop", "")
    stop = r.get("Stop", "")
    return (int(stop.split("day ")[-1]) if stop.startswith("stop-at") or stop.startswith("ending") else INF), None, stop


def main():
    outdir, ms = sys.argv[1], sys.argv[2:]
    os.makedirs(outdir, exist_ok=True)
    # fork point at the first milestone, from the title
    if os.environ.get("SEG_START_SNAP"):  # continue from a saved fork point taken when ms[0] started
        snap0 = os.environ["SEG_START_SNAP"]
        day0 = int(re.search(r"_d(\d+)", os.path.basename(snap0)).group(1))
        st = "given"
    else:
        day0, snap0, st = step(outdir, "start", None, "__none__", 0, ms[0])
    print(f"start {ms[0]}: day {day0} {st}", flush=True)
    beam = [(day0, snap0, [])]  # (day, snapshot, [(milestone, k)])
    for i, m in enumerate(ms):
        nxt = ms[i + 1] if i + 1 < len(ms) else None
        jobs = [(pi, p, k) for pi, p in enumerate(beam) for k in KS]
        def trial(job):
            pi, (pday, psnap, hist), k = job
            day, snap, st = step(outdir, f"m{i}_p{pi}_k{k}", psnap, m, k, nxt)
            return day, snap, hist + [(m, k)], st, pi, k
        with cf.ThreadPoolExecutor(JOBS) as ex:
            res = list(ex.map(trial, jobs))
        res.sort(key=lambda x: x[0])
        print(f"[{i}] {m} -> {nxt or 'end'}: " + "  ".join(f"p{pi}k{k}={d if d < INF else 'X'}" for d, _, _, _, pi, k in res), flush=True)
        seen, new = set(), []
        for d, snap, hist, st, pi, k in res:
            if d >= INF or d in seen:
                continue
            seen.add(d)
            new.append((d, snap, hist))
            if len(new) >= BEAM:
                break
        if not new:
            print(f"   no branch passes {m}: {res[0][3]}", flush=True)
            break
        beam = new
        json.dump([{"day": d, "snap": s, "waits": h} for d, s, h in beam], open(os.path.join(outdir, f"beam_{i}.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print("best", beam[0][0], beam[0][2], flush=True)


if __name__ == "__main__":
    main()
