"""Collect multi-variant WoodinGuideTeacher trajectories into a Masked BC dataset (.npz).

Red-line compliance:
- Only records observable 72-dim float features, 16-dim bool action masks, and teacher actions.
- Zero seed/RngState features; never clones or rolls back world state.
"""
from __future__ import annotations

import argparse
import concurrent.futures
import json
import os
import subprocess
import tempfile
import time
from pathlib import Path
from typing import Any

import numpy as np


def run_one(
    bot_exe: str,
    core_root: str,
    seed: int,
    variant: int,
    hero: int,
    max_days: int,
    max_steps: int,
    tmp_dir: Path,
) -> tuple[dict[str, Any], Path]:
    out_jsonl = tmp_dir / f"bc_h{hero}_s{seed}_v{variant}.jsonl"
    cmd = [
        bot_exe,
        "macro-bc",
        "--root",
        core_root,
        "--fast",
        "--hero",
        str(hero),
        "--seed",
        str(seed),
        "--variant",
        str(variant),
        "--max-days",
        str(max_days),
        "--max-steps",
        str(max_steps),
        "--out",
        str(out_jsonl),
    ]
    proc = subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    summary: dict[str, Any] = {"seed": seed, "variant": variant, "rc": proc.returncode, "clear": False, "certs": "0/7"}
    for line in proc.stdout.splitlines():
        if line.startswith("MACRO_BC_JSON:"):
            summary = json.loads(line[len("MACRO_BC_JSON:") :])
            summary["rc"] = proc.returncode
            break
    return summary, out_jsonl


def episode_weight(summary: dict[str, Any], min_certs: int) -> float:
    certs = int(str(summary.get("certs", "0/7")).split("/")[0])
    clear = bool(summary.get("clear", False))
    stop = str(summary.get("stop", ""))
    # Strictly drop back_to_title / game_over / stalled trajectories so BC never imitates starvation or defeat!
    bad_stop = any(tok in stop for tok in ("標題", "GameOver", "停止"))
    if clear:
        days = max(1, int(summary.get("days", 10000)))
        # Faster clears get substantially higher BC weight (strong speed preference)
        return 3.0 + max(0.0, (10000.0 - days) / 1000.0)
    if bad_stop:
        return 0.0
    if certs >= min_certs:
        return 0.5 + 0.2 * max(0, certs - min_certs)
    return 0.0


def main() -> None:
    ap = argparse.ArgumentParser(description="Collect Masked BC dataset from WoodinGuideTeacher")
    ap.add_argument("--bot", required=True, help="Path to Uw4.Rl.Bot executable")
    ap.add_argument("--root", required=True, help="Path to Core root (data/ + saves/)")
    ap.add_argument("--out", required=True, help="Output .npz dataset path")
    ap.add_argument("--hero", type=int, default=5)
    ap.add_argument("--seeds", default="1,2,3,4,5,6,7,8", help="Comma-separated seeds or start-end range")
    ap.add_argument("--variants", default="0", help="Comma-separated teacher variants (0..5)")
    ap.add_argument("--max-days", type=int, default=10000)
    ap.add_argument("--max-steps", type=int, default=600000)
    ap.add_argument("--min-certs", type=int, default=4, help="Minimum certs to keep non-clear episodes")
    ap.add_argument("--workers", type=int, default=max(1, min(4, os.cpu_count() or 2)))
    args = ap.parse_args()

    seeds: list[int] = []
    for part in args.seeds.split(","):
        part = part.strip()
        if not part:
            continue
        if "-" in part:
            a, b = part.split("-", 1)
            seeds.extend(range(int(a), int(b) + 1))
        else:
            seeds.append(int(part))
    variants = [int(v.strip()) for v in args.variants.split(",") if v.strip()]

    t0 = time.time()
    jobs = [(s, v) for s in seeds for v in variants]
    obs_list: list[np.ndarray] = []
    mask_list: list[np.ndarray] = []
    act_list: list[int] = []
    weight_list: list[float] = []
    ret_list: list[float] = []
    meta_rows: list[dict[str, Any]] = []
    gamma = 0.995

    with tempfile.TemporaryDirectory(prefix="uw4_bc_") as td:
        tmp_dir = Path(td)
        with concurrent.futures.ThreadPoolExecutor(max_workers=args.workers) as ex:
            futs = [
                ex.submit(run_one, args.bot, args.root, s, v, args.hero, args.max_days, args.max_steps, tmp_dir)
                for s, v in jobs
            ]
            for fut in concurrent.futures.as_completed(futs):
                summary, path = fut.result()
                w = episode_weight(summary, args.min_certs)
                summary["bc_weight"] = round(w, 3)
                meta_rows.append(summary)
                print(
                    f"s={summary['seed']:>2} v={summary['variant']} clear={str(summary.get('clear')):<5} "
                    f"certs={summary.get('certs')} days={summary.get('days', 0):>5} w={w:.2f} sec={summary.get('sec', 0)}",
                    flush=True,
                )
                if w <= 0 or not path.exists():
                    continue
                recs: list[dict[str, Any]] = []
                with path.open("r", encoding="utf-8") as fh:
                    for line in fh:
                        recs.append(json.loads(line))
                # Compute discounted Monte-Carlo returns on the full episode before trimming tail
                full_rets = [0.0] * len(recs)
                g = 0.0
                for idx in range(len(recs) - 1, -1, -1):
                    g = float(recs[idx].get("reward", 0.0)) + gamma * g
                    full_rets[idx] = g
                # For non-clear high-cert episodes, trim trailing idle tail after the last cert gain (+15 steps)
                if not summary.get("clear", False) and recs:
                    max_c = max(int(r.get("certs", 0)) for r in recs)
                    if max_c > 0:
                        first_max_idx = next(i for i, r in enumerate(recs) if int(r.get("certs", 0)) >= max_c)
                        keep_n = min(len(recs), first_max_idx + 15)
                        recs = recs[:keep_n]
                        full_rets = full_rets[:keep_n]
                for rec, ret_v in zip(recs, full_rets):
                    obs_list.append(np.asarray(rec["obs"], dtype=np.float32))
                    mask_list.append(np.asarray(rec["mask"], dtype=bool))
                    act_list.append(int(rec["action"]))
                    weight_list.append(w)
                    ret_list.append(ret_v)

    out_path = Path(args.out)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    if not obs_list:
        raise RuntimeError("No transitions collected; lower --min-certs or check bot execution.")

    obs_arr = np.stack(obs_list, axis=0)
    mask_arr = np.stack(mask_list, axis=0)
    act_arr = np.asarray(act_list, dtype=np.int64)
    w_arr = np.asarray(weight_list, dtype=np.float32)
    ret_arr = np.asarray(ret_list, dtype=np.float32)

    np.savez_compressed(out_path, obs=obs_arr, mask=mask_arr, actions=act_arr, weights=w_arr, returns=ret_arr)
    meta_path = out_path.with_suffix(".meta.json")
    meta_rows.sort(key=lambda r: (r["seed"], r["variant"]))
    meta_path.write_text(
        json.dumps(
            {
                "hero": args.hero,
                "transitions": int(len(act_arr)),
                "episodes": len(meta_rows),
                "clears": sum(1 for r in meta_rows if r.get("clear")),
                "elapsed_sec": round(time.time() - t0, 1),
                "rows": meta_rows,
            },
            ensure_ascii=False,
            indent=2,
        ),
        encoding="utf-8",
    )
    print(f"Saved {len(act_arr)} transitions to {out_path} ({meta_path})")


if __name__ == "__main__":
    main()
