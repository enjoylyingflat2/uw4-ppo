"""Parse P8 milestones from --log-out logs. usage: p8parse.py logdir"""
import re, sys, json, glob, statistics as st
from pathlib import Path
CAR = {61,62,63,64,65,66,67,68,70}
rows = []
for f in sorted(glob.glob(sys.argv[1] + "/s*.log"), key=lambda p: int(re.findall(r"s(\d+)\.log", p)[0])):
    seed = int(re.findall(r"s(\d+)\.log", f)[0])
    out = Path(f[:-4] + ".out").read_text(errors="ignore")
    m = re.search(r"SPEEDRUN_JSON:(\{.*\})", out); res = json.loads(m.group(1)) if m else {}
    L = Path(f).read_text(errors="ignore").splitlines()
    d = dict(seed=seed, days=res.get("Days"), ok=res.get("Gate4Ok"), fail=res.get("FailCode"))
    for l in L:
        if "P8 New World" in l and "p8" not in d:
            d["p8"] = int(re.search(r"d(\d+)", l).group(1))
        if l.startswith("[P8]"):
            mm = re.match(r"\[P8\] d(\d+) .*?\((\d+)\) gold=([\d,]+)", l)
            if not mm: continue
            day, town, gold = int(mm.group(1)), int(mm.group(2)), int(mm.group(3).replace(",", ""))
            d.setdefault("gold0", gold)
            if town in CAR: d.setdefault("arrive", day)
            if "tf=19" in l: d.setdefault("tf19", day)
            if "tf=19 strike=True" in l:
                d.setdefault("strike19", day)
                if not d.get("_s19on"): d["strike19L"] = day
                d["_s19on"] = True
            elif "tf=19 strike=False" in l: d["_s19on"] = False
            if "tf=18 strike=True" in l: d.setdefault("strike18", day)
        if "#198 -> P9" in l: d["p198"] = int(re.search(r"d(\d+)", l).group(1))
    rows.append(d)
keys = ["seed","days","ok","p8","gold0","arrive","strike18","tf19","strike19","strike19L","p198","fail"]
print(" ".join(f"{k:>8}" for k in keys))
for d in rows: print(" ".join(f"{str(d.get(k,'-')):>8}" for k in keys))
def seg(a,b):
    v=[d[b]-d[a] for d in rows if a in d and b in d]
    return f"{a}->{b}: n{len(v)} med {st.median(v) if v else '-'} min {min(v) if v else '-'} max {max(v) if v else '-'}"
for a,b in [("p8","arrive"),("arrive","tf19"),("arrive","strike18"),("strike18","tf19"),("tf19","strike19L"),("strike19L","p198"),("p8","p198")]: print(seg(a,b))
