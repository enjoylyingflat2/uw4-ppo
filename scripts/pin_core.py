"""Generate or verify CORE_PIN.json against the read-only Core worktree."""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1 << 20), b""):
            h.update(chunk)
    return h.hexdigest()


def hash_tree(base: Path, rel_paths: list[Path]) -> tuple[str, dict[str, str]]:
    file_hashes: dict[str, str] = {}
    agg = hashlib.sha256()
    for p in sorted(rel_paths, key=lambda x: x.as_posix()):
        rel = p.relative_to(base).as_posix()
        digest = sha256_file(p)
        file_hashes[rel] = digest
        agg.update(f"{rel}:{digest}\n".encode("utf-8"))
    return agg.hexdigest(), file_hashes


def git_out(repo: Path, *args: str) -> str:
    return subprocess.check_output(
        ["git", "-C", str(repo), *args], text=True, encoding="utf-8"
    ).strip()


def build_pin(core_dir: Path) -> dict:
    sha = git_out(core_dir, "rev-parse", "HEAD")
    short_sha = git_out(core_dir, "rev-parse", "--short", "HEAD")
    subject = git_out(core_dir, "log", "-1", "--pretty=%s")
    commit_date = git_out(core_dir, "log", "-1", "--pretty=%cI")

    data_files = [p for p in (core_dir / "data").rglob("*") if p.is_file()]
    newgame_files = sorted((core_dir / "saves").glob("newgame_*.json"))

    data_agg, data_map = hash_tree(core_dir, data_files)
    saves_agg, saves_map = hash_tree(core_dir, newgame_files)

    return {
        "schema_version": 1,
        "updated_at": datetime.now(timezone.utc).isoformat(),
        "core_repo": "enjoylyingflat2/uw4-game",
        "core_branch": "origin/core-audit",
        "core_commit": sha,
        "core_short": short_sha,
        "core_subject": subject,
        "core_commit_date": commit_date,
        "kickoff_mode": "StartHero(newgame_N)",
        "data_file_count": len(data_map),
        "data_sha256": data_agg,
        "newgame_saves_count": len(saves_map),
        "newgame_saves_sha256": saves_agg,
        "newgame_saves": saves_map,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--core", default=r"D:\UW4_PPO_core")
    parser.add_argument("--out", default=r"D:\UW4_PPO\CORE_PIN.json")
    parser.add_argument("--verify", action="store_true")
    args = parser.parse_args()

    core_dir = Path(args.core)
    out_path = Path(args.out)
    pin = build_pin(core_dir)

    if args.verify:
        existing = json.loads(out_path.read_text(encoding="utf-8"))
        mismatches = []
        for k in ("core_commit", "data_sha256", "newgame_saves_sha256"):
            if existing.get(k) != pin[k]:
                mismatches.append(f"{k}: expected {existing.get(k)} != actual {pin[k]}")
        if mismatches:
            print("CORE_PIN VERIFY FAILED:\n" + "\n".join(mismatches), file=sys.stderr)
            return 1
        print(
            f"CORE_PIN OK: {pin['core_short']} | data({pin['data_file_count']})={pin['data_sha256'][:12]} | saves({pin['newgame_saves_count']})={pin['newgame_saves_sha256'][:12]}"
        )
        return 0

    out_path.write_text(json.dumps(pin, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(
        f"Wrote {out_path}: {pin['core_short']} | data({pin['data_file_count']})={pin['data_sha256'][:12]} | saves({pin['newgame_saves_count']})={pin['newgame_saves_sha256'][:12]}"
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
