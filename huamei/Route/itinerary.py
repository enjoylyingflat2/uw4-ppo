"""Price an itinerary with the route tick matrix (both season layers; per-leg min = optimistic)."""
import json, sys

mat = json.load(open(sys.argv[1], encoding="utf-8"))
names = [p["name"] for p in mat["points"]]
idx = {}
for i, n in enumerate(names):
    idx[n.split(" ")[0]] = i  # T54, V20, P148

# AX B itinerary (Lime #21 detour omitted: not a matrix point)
legs_txt = [
    "T54 T57 T81 T42 T34 T65",
    "T65 T61 V17 T71 P154 T2",
    "T2 T0 T2 T0 P148 T13",
    "T13 T15 T19 T25 T22 T12 T22 P149 T29",
    "T29 P150 T38 P151 T80 T47 T50 T84 T47",
    "T47 V20 T49 P152 T59 T56 T59 V22 T55 P153 T54",
]
tot = [0, 0, 0]
out = []
for seg in legs_txt:
    stops = seg.split()
    st = [0, 0, 0]
    for a, b in zip(stops, stops[1:]):
        t0 = mat["ticks"][0][idx[a]][idx[b]]
        t1 = mat["ticks"][1][idx[a]][idx[b]]
        if t0 < 0 or t1 < 0:
            out.append(f"  UNREACHABLE {a}->{b}")
            continue
        st[0] += t0; st[1] += t1; st[2] += min(t0, t1)
    for k in range(3):
        tot[k] += st[k]
    out.append(f"{seg:55s} layer0 {st[0]/48:6.1f} d  layer1 {st[1]/48:6.1f} d  min {st[2]/48:6.1f} d")
print("\n".join(out))
print(f"TOTAL sailing days: layer0 {tot[0]/48:.0f}  layer1 {tot[1]/48:.0f}  per-leg-min {tot[2]/48:.0f}")
