"""Summarize result jsonl files: python3 score.py <glob> [cap]"""
import glob, json, statistics, sys
from pathlib import Path
pat = sys.argv[1]; cap = int(sys.argv[2]) if len(sys.argv) > 2 else 6000
rows = []
for f in sorted(glob.glob(pat)):
    rs = [json.loads(l) for l in Path(f).read_text().splitlines() if l.strip()]
    if not rs: continue
    cl = sorted(r["Days"] for r in rs if r.get("Gate4Ok") and r["Days"] <= cap)
    capped = [ (r["Days"] if r.get("Gate4Ok") and r["Days"] <= cap else cap + 500) for r in rs]
    p192 = [r["Proof192Day"] for r in rs if r.get("Proof192Day", -1) > 0]
    go = sum(1 for r in rs if r.get("GameOver")); rt = sum(1 for r in rs if r.get("ReturnedTitle"))
    rows.append((Path(f).stem, len(rs), len(cl), cl[0] if cl else None, statistics.median(cl) if cl else None,
                 round(statistics.mean(capped)), len(p192), statistics.median(p192) if p192 else None, go, rt))
print(f"{'tag':38s} n  clr  best   med    capMean #192 med192 GO RT")
for r in rows:
    print(f"{r[0]:38s} {r[1]:<3d}{r[2]:<4d} {str(r[3]):6s} {str(r[4]):7s} {r[5]:<7d} {r[6]:<4d} {str(r[7]):6s} {r[8]:<2d} {r[9]}")
