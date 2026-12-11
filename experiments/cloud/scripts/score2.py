"""Per-config milestone metrics (lower is better): mean capped day of #194 (cap 3600), #192 (cap 4300), clear (cap 6500)."""
import glob, json, statistics, sys
from pathlib import Path
def m(rs, key, cap): return round(statistics.mean([(r.get(key,-1) if 0 < r.get(key,-1) <= cap else cap) for r in rs]))
print(f"{'tag':34s} n   m194  m192  mClr  clr GO RT")
for f in sorted(glob.glob(sys.argv[1])):
    rs=[json.loads(l) for l in Path(f).read_text().splitlines() if l.strip()]
    if len(rs) < int(sys.argv[2] if len(sys.argv)>2 else 1): continue
    clr=sum(1 for r in rs if r.get("Gate4Ok") and r["Days"]<=6000)
    print(f"{Path(f).stem[5:]:34s} {len(rs):<3d} {m(rs,'Proof194Day',3600):5d} {m(rs,'Proof192Day',4300):5d} {round(statistics.mean([(r['Days'] if r.get('Gate4Ok') and r['Days']<=6000 else 6500) for r in rs])):5d} {clr:3d} {sum(1 for r in rs if r.get('GameOver')):2d} {sum(1 for r in rs if r.get('ReturnedTitle')):2d}")
