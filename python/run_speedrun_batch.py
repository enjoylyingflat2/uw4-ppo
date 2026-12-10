"""Run parallel woodin-speedrun batches (designed for Colab Linux-x64 & local use)."""
from __future__ import annotations

import argparse
import concurrent.futures
import json
import os
import re
import statistics
import subprocess
import sys
import time
from pathlib import Path


def parse_seeds(spec: str) -> list[int]:
    out: list[int] = []
    for part in spec.split(","):
        part = part.strip()
        if not part:
            continue
        if "-" in part:
            a, b = part.split("-", 1)
            out.extend(range(int(a), int(b) + 1))
        elif ".." in part:
            a, b = part.split("..", 1)
            out.extend(range(int(a), int(b) + 1))
        else:
            out.append(int(part))
    return out


def run_one(bot_bin: str, root: str, seed: int, gate: str, max_days: int, max_steps: int, minutes: float, log_dir: Path | None) -> dict:
    cmd = [
        bot_bin, "woodin-speedrun",
        "--root", root,
        "--gate", gate,
        "--seed", str(seed),
        "--max-days", str(max_days),
        "--max-steps", str(max_steps),
        "--minutes", str(minutes),
    ]
    if log_dir is not None:
        cmd.extend(["--log-out", str(log_dir / f"s{seed:02d}.log")])
    t0 = time.time()
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    dt = time.time() - t0
    m = re.search(r"SPEEDRUN_JSON:(\{.*\})", proc.stdout)
    if not m:
        return {
            "Seed": seed, "Gate": gate, "Gate4Ok": False, "Days": -1,
            "FailCode": f"ExecErr({proc.returncode})", "Stop": proc.stderr[-300:], "Sec": round(dt, 2),
        }
    rec = json.loads(m.group(1))
    rec["WallSec"] = round(dt, 2)
    return rec


def summarize(rows: list[dict]) -> str:
    rows = sorted(rows, key=lambda r: r.get("Seed", 0))
    n = len(rows)
    ok = [r for r in rows if r.get("Gate4Ok")]
    go = sum(1 for r in rows if r.get("GameOver"))
    rt = sum(1 for r in rows if r.get("ReturnedTitle"))
    p192 = sum(1 for r in rows if r.get("Proof192Day", -1) > 0)
    p198 = sum(1 for r in rows if r.get("Proof198Day", -1) > 0)
    p195 = sum(1 for r in rows if r.get("Proof195Day", -1) > 0)
    evan = sum(1 for r in rows if r.get("EvanActive"))
    lines = [
        f"=== SUMMARY ({n} seeds) ===",
        f"Gate4Ok={len(ok)}/{n} ({100*len(ok)/max(1,n):.1f}%) | #192={p192} #198={p198} #195={p195} | Evan={evan}/{n} | GO={go} RetTitle={rt}",
    ]
    if ok:
        days = sorted(r["Days"] for r in ok)
        p8 = [r["Proof198Day"] - r["Proof192Day"] for r in ok if r.get("Proof192Day", -1) > 0]
        p9 = [r["Days"] - r["Proof198Day"] for r in ok if r.get("Proof198Day", -1) > 0]
        lines.append(
            f"Clear Days: min={days[0]} med={statistics.median(days):.1f} mean={statistics.mean(days):.1f} max={days[-1]}"
            f" | <=3650: {sum(d<=3650 for d in days)} | <5122: {sum(d<5122 for d in days)} | <5543: {sum(d<5543 for d in days)}"
        )
        if p8 and p9:
            lines.append(
                f"P8 pure: min={min(p8)} med={statistics.median(p8):.0f} max={max(p8)} | P9 pure: min={min(p9)} med={statistics.median(p9):.0f} max={max(p9)}"
            )
    return "\n".join(lines)


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--bin", default="/content/uw4/bot/Uw4.Rl.Bot")
    ap.add_argument("--root", default="/content/uw4")
    ap.add_argument("--seeds", default="1-32")
    ap.add_argument("--gate", default="4")
    ap.add_argument("--max-days", type=int, default=8000)
    ap.add_argument("--max-steps", type=int, default=400000)
    ap.add_argument("--minutes", type=float, default=12.0)
    ap.add_argument("--workers", type=int, default=0)
    ap.add_argument("--out", default="/content/speedrun_out.json")
    ap.add_argument("--logdir", default="")
    args = ap.parse_args()

    seeds = parse_seeds(args.seeds)
    workers = args.workers if args.workers > 0 else max(1, os.cpu_count() or 2)
    log_dir = Path(args.logdir) if args.logdir else None
    if log_dir is not None:
        log_dir.mkdir(parents=True, exist_ok=True)

    print(f"Running gate={args.gate} seeds={len(seeds)} ({args.seeds}) workers={workers} bin={args.bin}", flush=True)
    t_all = time.time()
    results: list[dict] = []
    with concurrent.futures.ThreadPoolExecutor(max_workers=workers) as ex:
        futs = {
            ex.submit(run_one, args.bin, args.root, s, args.gate, args.max_days, args.max_steps, args.minutes, log_dir): s
            for s in seeds
        }
        for fut in concurrent.futures.as_completed(futs):
            r = fut.result()
            results.append(r)
            ok_tag = "CLEAR" if r.get("Gate4Ok") else r.get("FailCode", "FAIL")
            print(
                f"  s{r['Seed']:02d} {ok_tag:13s} d={r.get('Days',-1):4d} | "
                f"197={r.get('Proof197Day',-1):4d} 196={r.get('Proof196Day',-1):4d} "
                f"194={r.get('Proof194Day',-1):4d} 193={r.get('Proof193Day',-1):4d} "
                f"192={r.get('Proof192Day',-1):4d} 198={r.get('Proof198Day',-1):4d} "
                f"195={r.get('Proof195Day',-1):4d} | g={r.get('Gold',0):>9,d} ({r.get('WallSec',0):.1f}s)",
                flush=True,
            )

    results.sort(key=lambda r: r.get("Seed", 0))
    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    out_path.write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"\nWall time: {time.time() - t_all:.1f}s -> saved {out_path}", flush=True)
    print(summarize(results), flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
