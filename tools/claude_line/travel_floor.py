"""Travel floor for Woodin: shortest precedence-respecting port sequence that covers every story stop
needed for the 7 proofs (docs/claude_line/woodin_chain.json), solved with simulated annealing.
Ignores money, influence, battles: it is the pure sailing lower bound.

usage: python tools/claude_line/travel_floor.py [px_per_day ...]
"""
import json, math, random, re, sys
from pathlib import Path

D = Path(__file__).resolve().parents[2] / "docs" / "claude_line"
G = json.loads((D / "woodin_chain.json").read_text(encoding="utf-8"))
PORTS = json.loads((D / "ports.json").read_text(encoding="utf-8"))
PX = json.loads((D / "route_px.json").read_text(encoding="utf-8"))["px"]
REG = {v: int(k) for k, v in G["regions"].items()}

ports = PORTS["ports"] if isinstance(PORTS, dict) and "ports" in PORTS else PORTS
plist = ports if isinstance(ports, list) else list(ports.values())
pid = lambda p: int(p.get("id", p.get("town_id", -1)))
BY_ID = {pid(p): p for p in plist}
IDS = sorted(BY_ID)


def dist(a, b):
    if a == b:
        return 0.0
    row = PX[str(a)] if isinstance(PX, dict) else PX[a]
    v = row[str(b)] if isinstance(row, dict) else row[b]
    return float(v) if v is not None and v >= 0 else 1e9


def region_of(t):
    p = BY_ID[t]
    return p.get("region", p.get("big_area"))


def resolve(loc):
    """-> (candidate town ids or None for 'anywhere', extra px for a sea point)"""
    if not loc or loc in ("-", "ANY", "海上") or loc.startswith("任一港"):
        return None, 0.0
    m = re.match(r"海上 \((\d+),(\d+)\)", loc)
    if m:
        x, y = int(m[1]), int(m[2])
        best = min(IDS, key=lambda t: math.dist((x, y), (BY_ID[t]["x"], BY_ID[t]["y"])))
        return [best], 2 * math.dist((x, y), (BY_ID[best]["x"], BY_ID[best]["y"]))
    if loc.startswith("region:"):
        name = loc[7:].split()[0]
        r = REG[name]
        excl = {int(t) for t in re.findall(r"T(\d+)", loc[7:])}
        incl = [int(t) for t in re.findall(r"T(\d+)", loc[7:].split("(")[1])] if "seaArea13" in loc else None
        if incl:
            return incl, 0.0
        return [t for t in IDS if region_of(t) == r and t not in excl], 0.0
    ts = [int(t) for t in re.findall(r"T(\d+)", loc)]
    return (ts or None), 0.0


N = {n["id"]: n for n in G["nodes"]}

# closure of what the 7 proofs need (requires_any: first option)
need, stack = set(), [f"P{p}" for p in range(192, 199)]
while stack:
    i = stack.pop()
    if i in need or i not in N:
        continue
    need.add(i)
    stack += N[i].get("requires", [])
    if N[i].get("requires_any"):
        stack.append(N[i]["requires_any"][0])

stops = []
for i in need:
    n = N[i]
    if n["kind"] in ("influence", "force"):
        continue
    cand, extra = resolve(n.get("town"))
    stops.append((i, cand, extra))
idx = {s[0]: k for k, s in enumerate(stops)}
pre = {s[0]: [r for r in N[s[0]].get("requires", []) + N[s[0]].get("requires_any", [])[:1] if r in idx] for s in stops}

START = 38  # Basra


def cost(order):
    cur, px, ports_visited = START, 0.0, 0
    for i in order:
        _, cand, extra = stops[idx[i]]
        if cand is None:
            continue
        nxt = cur if cur in cand else min(cand, key=lambda t: dist(cur, t))
        if nxt != cur:
            px += dist(cur, nxt)
            ports_visited += 1
        px += extra
        cur = nxt
    return px, ports_visited


def valid(order):
    pos = {i: k for k, i in enumerate(order)}
    return all(pos[r] < pos[i] for i in order for r in pre[i])


def topo(rng):
    left, done, out = set(pre), set(), []
    while left:
        ready = [i for i in left if all(r in done for r in pre[i])]
        i = rng.choice(ready)
        out.append(i); done.add(i); left.remove(i)
    return out


def anneal(seed, iters=200_000):
    rng = random.Random(seed)
    cur = topo(rng)
    c = cost(cur)[0]
    best, bc = cur[:], c
    for k in range(iters):
        t = 3000 * (1 - k / iters) + 1
        a, b = sorted(rng.sample(range(len(cur)), 2))
        cand = cur[:]
        if rng.random() < 0.5:
            cand.insert(b, cand.pop(a))
        else:
            seg = cand[a:b + 1]
            cand[a:b + 1] = seg[::-1]
        if not valid(cand):
            continue
        cc = cost(cand)[0]
        if cc < c or rng.random() < math.exp((c - cc) / t):
            cur, c = cand, cc
            if c < bc:
                best, bc = cur[:], c
    return best, bc


if __name__ == "__main__":
    speeds = [float(a) for a in sys.argv[1:]] or [192, 300, 450]
    print(f"stops {len(stops)} (needed nodes {len(need)})")
    best, bc = min((anneal(s) for s in range(4)), key=lambda r: r[1])
    px, nports = cost(best)
    print(f"best path {px:,.0f} px, {nports} port moves")
    for v in speeds:
        print(f"  {v:.0f} px/day: {px / v + nports:,.0f} days (sailing {px / v:,.0f} + 1 day per port {nports})")
    cur, seq = START, []
    for i in best:
        _, cand, _ = stops[idx[i]]
        if cand is None:
            seq.append(i); continue
        nxt = cur if cur in cand else min(cand, key=lambda t: dist(cur, t))
        seq.append(f"{i}@T{nxt}"); cur = nxt
    (D / "travel_floor_order.txt").write_text("\n".join(seq), encoding="utf-8")
