"""Publish Uw4.Rl.Bot (linux-x64 self-contained) + data + newgame saves into 9.5 MB tar.xz chunks for Colab."""
from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import tarfile
from pathlib import Path


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--project", default=r"D:\UW4_PPO\csharp\Uw4.Rl.Bot\Uw4.Rl.Bot.csproj")
    parser.add_argument("--core", default=r"D:\UW4_PPO_core")
    parser.add_argument("--out", default=r"D:\UW4_PPO\artifacts\colab_pkg")
    parser.add_argument("--chunk-bytes", type=int, default=9_500_000)
    args = parser.parse_args()

    out_dir = Path(args.out)
    pub_dir = out_dir / "publish_linux_x64"
    chunks_dir = out_dir / "chunks"
    if pub_dir.exists():
        shutil.rmtree(pub_dir)
    if chunks_dir.exists():
        shutil.rmtree(chunks_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    chunks_dir.mkdir(parents=True, exist_ok=True)

    cmd = [
        "dotnet", "publish", args.project,
        "-c", "Release",
        "-r", "linux-x64",
        "--self-contained", "true",
        "-o", str(pub_dir),
        "--nologo",
    ]
    print("Running:", " ".join(cmd))
    subprocess.check_call(cmd)

    core_dir = Path(args.core)
    tar_path = out_dir / "uw4_rl.tar.xz"
    print(f"Packing {tar_path} ...")
    with tarfile.open(tar_path, "w:xz", preset=6) as tf:
        tf.add(pub_dir, arcname="uw4/bot")
        tf.add(core_dir / "data", arcname="uw4/data")
        for save_file in sorted((core_dir / "saves").glob("newgame_*.json")):
            tf.add(save_file, arcname=f"uw4/saves/{save_file.name}")
        brief = core_dir / "BRIEF.md"
        if brief.exists():
            tf.add(brief, arcname="uw4/BRIEF.md")
        py_dir = Path(r"D:\UW4_PPO\python")
        for py_file in sorted(py_dir.glob("*.py")):
            tf.add(py_file, arcname=f"uw4/python/{py_file.name}")

    total = tar_path.stat().st_size
    chunk_idx = 0
    with tar_path.open("rb") as f:
        while True:
            buf = f.read(args.chunk_bytes)
            if not buf:
                break
            part = chunks_dir / f"part{chunk_idx:02d}"
            part.write_bytes(buf)
            chunk_idx += 1

    print(f"Done: {tar_path} = {total:,} bytes ({total / 1024 / 1024:.2f} MB) -> {chunk_idx} chunks in {chunks_dir}")
    for p in sorted(chunks_dir.glob("part*")):
        print(f"  {p.name}: {p.stat().st_size:,} bytes")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
