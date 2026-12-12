"""Li Huamei (hero 3) B-route ordering: sailing-only lower bound with precedence constraints.

Tasks come from the event dependency closure of E56 (notes/deps_E56.md) and the advisor's seven-proof table
(docs/claude_line/AX_*.md section 3). Each task = a port call at one of several allowed points; consecutive tasks at
the same point cost 0 sailing. Before the fast ship is bought the junk matrix is used, after it the fast-ship matrix.
Season layer follows elapsed days (months 1-6 -> layer 0). Waits: E261 >= 30 days after E257.
Not modelled (counted separately, not in sailing days): days in port, ruin exploration, battles, force eliminations,
buying cargo for St George, barmaid repeat visits, ship remodel time.

usage: python order.py fast.json junk.json [iters] [restarts] [seed]
"""
import json, math, random, sys

fast = json.load(open(sys.argv[1], encoding="utf-8"))
junk = json.load(open(sys.argv[2], encoding="utf-8"))
ITERS = int(sys.argv[3]) if len(sys.argv) > 3 else 60000
RESTARTS = int(sys.argv[4]) if len(sys.argv) > 4 else 6
random.seed(int(sys.argv[5]) if len(sys.argv) > 5 else 1)
names = [p["name"] for p in fast["points"]]
idx = {n.split()[0]: i for i, n in enumerate(names)}
FT, JT = fast["ticks"], junk["ticks"]

R = {0: [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 88, 90], 1: [11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 30, 31, 87, 91, 92],
     2: [29, 32, 33, 34, 35, 36, 37, 72, 73, 74, 75], 3: [38, 39, 40, 41, 42, 43, 44, 45, 46, 76, 77, 78, 79],
     4: [47, 48, 49, 50, 51, 52, 53, 80, 81, 82, 83, 84, 93], 5: [54, 55, 56, 57, 58, 59, 60, 85, 89, 94, 95],
     6: [61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 86, 96]}
def T(*ids): return [idx[f"T{i}"] for i in ids]
def P(k): return [idx[k]]

# name: (allowed points, predecessors)
TASKS = {
    "SHIP": (T(47, 50, 51, 52, 53, 38, 39, 40, 41, 42, 43, 44, 45), []),
    # North Sea
    "N_buy128_162": (T(2), []),
    "N_mary": (T(0), ["N_buy128_162"]),
    "N_E256": (T(*R[0]), ["N_mary"]),
    "LIME_quest": (T(*R[2]), []),
    "LIME_get": (P("P21"), ["LIME_quest"]),
    "N_E257_borrow": (T(0), ["N_E256", "LIME_get"]),
    "N_E261_E255_E90": (T(0), ["N_E257_borrow"]),
    "N_E124": (T(0), []),
    "N_E125": (T(2), ["N_E124"]),
    "N_E126": (T(*R[0]), ["N_E261_E255_E90", "N_E125"]),
    "N_P148": (P("P148"), ["N_E126"]),
    # Mediterranean
    "M_buy136": (T(15), []),
    "M_nellie_E221_E120_E121": (T(25), ["M_buy136"]),
    "M_E268": (T(*R[1]), []),
    "M_E269_E106": (T(22), ["M_E268"]),
    "M_E92_ceuta": (T(12), ["M_E269_E106"]),
    "M_E93": (T(22), ["M_E92_ceuta"]),
    "M_buy164": (T(19), []),
    "M_E267_E91": (T(22), ["M_E93", "M_buy164"]),
    "M_E122": (T(*R[1]), ["M_nellie_E221_E120_E121", "M_E267_E91"]),
    "M_P149": (P("P149"), ["M_E122"]),
    # Africa
    "A_E290_293_E288_E99": (T(29), []),
    "A_E49": (T(34), []),
    "A_E119": (T(*R[2]), ["A_E290_293_E288_E99", "A_E49"]),
    "A_P150": (P("P150"), ["A_E119"]),
    # Indian Ocean
    "I_buy142": (T(57), []),
    "I_E116": (T(42), ["I_buy142"]),
    "I_charlie_E63": (T(61), []),
    "I_second": (T(29, 25, 11), []),
    "I_E274_E276": (T(38), ["I_charlie_E63", "I_second"]),
    "I_E117": (T(*R[3]), ["I_E116", "I_E274_E276"]),
    "I_P151": (P("P151"), ["I_E117"]),
    # South-East Asia
    "S_E134": (T(42), []),
    "S_E129": (T(38), []),
    "S_E263": (T(47), ["S_E134", "S_E129"]),
    "S_E105": (T(50, 51, 52, 53, 80, 82, 83, 84, 93), ["S_E263"]),
    "S_E264": (T(47), ["S_E105"]),
    "S_buy168": (T(50), []),
    "S_E262_E266": (T(47), ["S_E264", "S_buy168"]),
    "S_E112": (T(*[t for t in R[4] if t != 47]), []),
    "S_E113": (T(47), ["S_E112"]),
    "S_E300": (P("V20"), ["S_E113"]),
    "S_E114": (T(*R[4]), ["S_E262_E266", "S_E300"]),
    "S_P152": (P("P152"), ["S_E114"]),
    # East Asia
    "E_E141": (T(47, 48, 49, 81), []),
    "E_E278": (T(59), ["E_E141"]),
    "E_E279_E281": (T(56), ["E_E278"]),
    "E_E282": (T(59), ["E_E279_E281"]),
    "E_buy171": (T(42), []),
    "E_E277_E96": (T(59), ["E_E282", "E_buy171"]),
    "E_E305": (P("V22"), ["E_E277_E96"]),
    "E_E108": (T(54), []),
    "E_E109": (T(*R[5]), ["E_E305", "E_E108"]),
    "E_P153": (P("P153"), ["E_E109"]),
    # New World
    "W_E298": (T(61), []),
    "W_E34_E29": (T(61, 62, 63, 64, 86), ["W_E298"]),
    "W_E299": (T(61), ["W_E34_E29"]),
    "W_buy172": (T(65), []),
    "W_E296_E102": (T(61), ["W_E299", "W_buy172"]),
    "W_E127": (T(65), []),
    "W_E301": (P("V17"), ["W_E127"]),
    "W_E128": (T(*R[6]), ["W_E296_E102", "W_E301"]),
    "W_P154": (P("P154"), ["W_E128"]),
}
# W_E34 must be a different call than W_E298 (enter a sea-19 port after the guild talk): forbid same point 61 back to back
SAME_FORBID = {("W_E298", "W_E34_E29")}
WAIT_AFTER = {"N_E261_E255_E90": ("N_E257_borrow", 30 * 48)}
EARLIEST = {"E_E108": 60 * 48}   # needs East-Asia first + Kurushima truce/elimination; assume not before day 60
DEADLINE = {"M_E93": ("M_E269_E106", 30 * 48)}   # Ceuta round trip must finish within 30 days (penalised)
names_t = list(TASKS)
pre = {k: set(v[1]) for k, v in TASKS.items()}
START, END = idx["T54"], idx["T54"]
TPD = 48

def layer(tick):
    day = tick // TPD
    return 0 if (day % 365) < 181 else 1

def leg(a, b, tick, has_ship):
    if a == b: return 0
    m = FT if has_ship else JT
    v = m[layer(tick)][a][b]
    return v if v >= 0 else 10 ** 7

def evaluate(order, detail=False):
    t, here, ship = 0, START, False
    done_t, log, pen = {}, [], 0
    for i, name in enumerate(order):
        pts = TASKS[name][0]
        nxt = TASKS[order[i + 1]][0] if i + 1 < len(order) else [END]
        best = None
        for p in pts:
            if p == here and (order[i - 1] if i else None, name) in SAME_FORBID: continue
            c1 = leg(here, p, t, ship)
            c2 = min(leg(p, q, t + c1, ship or name == "SHIP") for q in nxt)
            if best is None or c1 + c2 < best[0]: best = (c1 + c2, p, c1)
        _, p, c1 = best
        t += c1
        if name in WAIT_AFTER:
            dep, gap = WAIT_AFTER[name]
            if t < done_t[dep] + gap: t = done_t[dep] + gap
        if name in EARLIEST and t < EARLIEST[name]: t = EARLIEST[name]
        if name in DEADLINE:
            dep, lim = DEADLINE[name]
            if t - done_t[dep] > lim: pen += (t - done_t[dep] - lim) * 10
        here = p; done_t[name] = t
        if name == "SHIP": ship = True
        if detail: log.append((name, names[p], t))
    t += leg(here, END, t, ship)
    if detail: log.append(("END E54/E56", names[END], t))
    return t + pen, log

def feasible(order):
    seen = set()
    for n in order:
        if not pre[n] <= seen: return False
        seen.add(n)
    return True

def greedy():
    order, seen, t, here, ship = [], set(), 0, START, False
    rest = set(names_t)
    while rest:
        cand = [n for n in rest if pre[n] <= seen]
        def cost(n): return min(leg(here, p, t, ship) for p in TASKS[n][0])
        n = min(cand, key=lambda n: (cost(n), random.random()))
        p = min(TASKS[n][0], key=lambda p: leg(here, p, t, ship))
        t += leg(here, p, t, ship); here = p; ship |= n == "SHIP"
        order.append(n); seen.add(n); rest.remove(n)
    return order

def anneal(order):
    cur = order[:]; cc, _ = evaluate(cur); best, bc = cur[:], cc
    T0 = 2000.0
    for it in range(ITERS):
        temp = T0 * (1 - it / ITERS) + 1
        new = cur[:]
        r = random.random()
        if r < 0.5:   # move one task
            i = random.randrange(len(new)); x = new.pop(i); new.insert(random.randrange(len(new) + 1), x)
        elif r < 0.8:  # move a block
            i = random.randrange(len(new)); j = min(len(new), i + random.randint(2, 6)); blk = new[i:j]; del new[i:j]
            k = random.randrange(len(new) + 1); new[k:k] = blk
        else:          # reverse a short segment
            i = random.randrange(len(new)); j = min(len(new), i + random.randint(2, 5)); new[i:j] = new[i:j][::-1]
        if not feasible(new): continue
        nc, _ = evaluate(new)
        if nc <= cc or random.random() < math.exp((cc - nc) / temp):
            cur, cc = new, nc
            if cc < bc: best, bc = cur[:], cc
    return best, bc

results = []
for r in range(RESTARTS):
    o, c = anneal(greedy())
    results.append((c, o)); print(f"restart {r}: {c / TPD:.1f} days", flush=True)
c, o = min(results, key=lambda x: x[0])
_, log = evaluate(o, detail=True)
calls, last = 0, None
print(f"\nBEST sailing-only: {c / TPD:.1f} days, tasks {len(o)}")
for name, where, t in log:
    if where != last: calls += 1
    last = where
    print(f"  day {t / TPD:7.1f}  {where:<12} {name}")
print(f"distinct port calls: {calls}")
json.dump({"days": c / TPD, "order": o, "log": log}, open(sys.argv[6] if len(sys.argv) > 6 else sys.argv[1].replace(".json", "_order.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
