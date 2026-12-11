"""Offline trade-loop optimizer for Woodin (UW4). Pure Python; reads Core data + a save, never reads rng_state.

Model (Core refs in docs/claude_line/M_貿易最佳化.md): prices PriceRules.cs:25-91, quota TradeCartRules.cs:102-108/481-485,
index push SettlementRules.cs:181-212 + MarketImpactRules.cs:23-46, monthly drift TownEconomyRules.cs:474-491 (expected value,
the +-rand(2) becomes +-0.5), restock TownEconomyRules.cs:621-642, bulk-sell recovery SettlementRules.cs:226-240,
invest pool -> dev ConvertPool TownEconomyRules.cs:602-616, cargo rooms TradeCartRules.cs:462-470 (<=5/ship, 5 ships).

  python tools/claude_line/trade_opt.py search --regions 3 --invest            # best 2-3 port loops (shares bought first)
  python tools/claude_line/trade_opt.py curve  --regions 3 --invest --pump 100000 --days 1700   # money curve
  python tools/claude_line/trade_opt.py fleets --regions 3 --invest            # owner's 2-Arabian plan vs alternatives
  python tools/claude_line/trade_opt.py loop 38 41 40 --days 117               # one loop (validation vs bot log)
  python tools/claude_line/trade_opt.py big --regions 5 --invest --save <world.json> --cap 19 --speed 300   # loops of 2-8 ports
"""
import argparse, copy, itertools, json, os

CORE = "D:/UW4_PPO_core"
HERE = os.path.dirname(os.path.abspath(__file__))
ROUTE = os.path.join(HERE, "../../docs/claude_line/route_px.json")
RATE = {1: 150, 2: 130, 3: 120, 4: 110, 5: 100}
EVERY, ODD, EVEN, QUARTER = {0, 1, 5, 8, 17}, {2, 3, 4, 11, 14}, {7, 9, 12, 15, 16, 18}, {6, 10, 13}
MONTH_DAYS = [31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31]
MONTH_START = [sum(MONTH_DAYS[:m]) for m in range(12)]
PLAYER = 13


def month_of(day):
    d = int(day) % 365
    return max(m for m in range(12) if MONTH_START[m] <= d)


def convert_pool(value, pool, step):
    """TownEconomyRules.ConvertPool: every 1000 dev is a band, a dev point costs band*step gold."""
    while pool > 0 and value < 9999:
        band = value // 1000 + 1
        unit = band * step
        take = min(max(1, pool // unit), band * 1000 - value)
        value += take
        pool -= take * unit
    return min(9999, value)


class Market:
    def __init__(self, save):
        S = json.load(open(save, encoding="utf-8"))
        self.TS, self.C, P = S["town_statics"], S["commodities"], S["player_force_id"]
        self.area = [list(a["base_sell_prices"]) for a in S["sea_area_prices"]]
        self.region_of_area = [a["region_index"] for a in S["sea_area_prices"]]
        T = S["towns"]
        self.active = [bool(t["town_flags"] & 1) for t in T]
        self.idx = [[float(x) for x in t["category_price_index"]] for t in T]
        self.E = [t["economy_dev"] for t in T]
        self.M = [t["military_dev"] for t in T]
        self.share = [sum(s["share_percent"] for s in t["force_shares"] if s["force_id"] == P) for t in T]
        self.others = [sum(s["share_percent"] for s in t["force_shares"] if s["force_id"] not in (P, 98)) for t in T]
        self.slots_full = [sum(1 for s in t["force_shares"] if s["force_id"] not in (P, 98) and s["share_percent"] > 0) >= 3 for t in T]
        self.stock = [[s["stock"] for s in t["specialty_slots"]] for t in T]
        self.bought = [[s["monthly_bought"] for s in t["specialty_slots"]] for t in T]
        self.base_buy = [[s["base_buy_price"] for s in t["specialty_slots"]] for t in T]
        self.closed = [[bool(s["flags"] & 1) for s in t["specialty_slots"]] for t in T]
        self.pool = [0] * len(T)
        self.star = S["annual_star_commodity_id"]
        self.day0 = S["world_tick"] // 48
        self.px = json.load(open(ROUTE, encoding="utf-8"))["px"]
        self.cat_members = {}
        for cid, c in enumerate(self.C):
            if c["trade_flags"] & 1:
                self.cat_members.setdefault(c["category_id"], []).append(cid)

    def region(self, t):
        return self.region_of_area[self.TS[t]["sea_area_id"]]

    def name(self, t):
        return self.TS[t]["name"]

    # --- specialty slots (SpecialtyRules.cs:20-71) ---
    def grade(self, t, sl):
        st = self.TS[t]["specialty_slots"][sl]
        cid = st["commodity_id"]
        if cid >= len(self.C) or not (self.C[cid]["trade_flags"] & 1) or self.closed[t][sl] or self.E[t] < st["required_dev"]:
            return None
        step = self.C[cid]["grade_step"]
        return 5 if step <= 0 else max(1, min(5, 6 - (self.E[t] - st["required_dev"]) // step))

    def offers(self, t):
        for sl in range(5):
            g = self.grade(t, sl)
            if g:
                yield sl, self.TS[t]["specialty_slots"][sl]["commodity_id"], g

    def full(self, t, sl):
        return self.TS[t]["specialty_slots"][sl]["base_supply"] * (self.E[t] // 50 + 100) // 100

    # --- prices (PriceRules.cs:25-91); trend multiplier = 100 (fashion is RNG) ---
    def core(self, t, base, cid, g):
        rate = 200 if g == 1 and cid == self.star else RATE[g]
        return max(1.0, base * self.idx[t][self.C[cid]["category_id"]] * rate / 10000)

    def local_slot(self, t, cid):
        for sl, c, g in self.offers(t):
            if c == cid:
                return sl
        return None

    def buy_price(self, t, cid, g):
        sl = self.local_slot(t, cid)
        return self.core(t, self.base_buy[t][sl] if sl is not None else self.C[cid]["default_buy_price"], cid, g)

    def sell_price(self, t, cid, g):
        if self.local_slot(t, cid) is not None:
            return self.buy_price(t, cid, g) / 2
        return self.core(t, self.area[self.TS[t]["sea_area_id"]][cid], cid, g)

    def quota(self, t, sl, overbuy):
        """TradeCartRules.GetBuyQuota; with purser accounting >=160 and share<100 the rest of the stock at 2x price."""
        q = max(0, min(self.stock[t][sl], self.share[t] * self.full(t, sl) // 100 - self.bought[t][sl]))
        extra = self.stock[t][sl] - q if overbuy and self.share[t] < 100 else 0
        return q, extra

    # --- settlement (SettlementRules.cs:181-278, MarketImpactRules.cs:23-46) ---
    def _avg(self, t, cat, sell):
        sea = self.TS[t]["sea_area_id"]
        ps = [self.core(t, self.area[sea][c], c, 4) if sell else self.buy_price(t, c, 4) for c in self.cat_members[cat]]
        return sum(ps) / len(ps)

    def settle(self, t, bought, sold):
        """bought: {(sl,cid,g): n}; sold: {(cid,g): (n, unit)}. Applies index pushes, stock, bulk-sell recovery."""
        push = {}
        for (sl, cid, g), n in bought.items():
            cat = self.C[cid]["category_id"]
            q, s = push.get((cat, 1), (0, 0.0))
            push[(cat, 1)] = (q + n, s + n * self.buy_price(t, cid, g))
        for (cid, g), (n, unit) in sold.items():
            cat = self.C[cid]["category_id"]
            q, s = push.get((cat, -1), (0, 0.0))
            push[(cat, -1)] = (q + n, s + n * unit)
        for sign in (1, -1):  # buys first, then sells
            for (cat, sg), (q, s) in push.items():
                if sg != sign:
                    continue
                step = max(1, min(13, int(s / self._avg(t, cat, sign < 0))))
                self.idx[t][cat] = min(500.0, self.idx[t][cat] + step) if sign > 0 else max(25.0, self.idx[t][cat] - step)
        for (sl, cid, g), n in bought.items():
            self.stock[t][sl] = max(0, self.stock[t][sl] - n)
            self.bought[t][sl] += n
        sea = self.TS[t]["sea_area_id"]
        for (cid, g), (n, unit) in sold.items():
            d, b = self.C[cid]["default_buy_price"], self.area[sea][cid]
            if n >= 15 and d and b < d:
                self.area[sea][cid] = min(d, b + (d - b) * 2 // 10)

    # --- month start (TownEconomyRules.cs:117-133, 396-491, 621-642), expected drift ---
    def month_start(self, m):
        for t in range(len(self.idx)):
            if not self.active[t]:
                continue
            row = self.idx[t]
            for c in range(19):
                cur = row[c]
                if cur < 100:
                    row[c] = min(100.0, cur + int((100 - cur + 9) / 10) + 0.5)
                elif cur > 100:
                    row[c] = max(100.0, cur + int((100 - cur - 9) / 10) - 0.5)
            if self.pool[t]:
                self.E[t] = convert_pool(self.E[t], self.pool[t], 10 if self.share[t] >= 100 else 20)
                self.pool[t] = 0
            mm = m + 1
            cats = EVERY | (ODD if mm % 2 else EVEN) | (QUARTER if mm % 3 == 0 else set())
            for sl, cid, g in self.offers(t):
                if self.C[cid]["category_id"] in cats:
                    self.stock[t][sl] = self.full(t, sl) & 255
                    self.bought[t][sl] = 0

    def max_share(self, t):
        return 0 if (self.share[t] == 0 and self.slots_full[t]) else 100 - self.others[t]

    def buy_share(self, t, gold, upto):
        """Contract at 0% ((E+M)/4 per point, PalaceRules.cs:38-43,111-117), else commercial invest (E/2 per point,
        InvestmentRules.cs:28-33,59-98). 1 day per action (<=20 points). Returns (gold spent, days)."""
        spent = days = 0
        while self.share[t] < upto:
            n = min(20, upto - self.share[t])
            fee = (self.E[t] + self.M[t]) // 4 if self.share[t] == 0 else max(1, self.E[t] // 2)
            if gold - spent < fee * n:
                n = int((gold - spent) // fee)
                if n <= 0:
                    break
            spent += fee * n
            self.pool[t] += fee * n // (2 if self.share[t] == 0 else 1)
            self.share[t] += n
            days += 1
        return spent, days


class Sim:
    """Run a cyclic loop with a greedy cargo rule. All money effects included except RNG (bargain, fashion, NPC trade)."""

    def __init__(self, mkt, cap, speed, upkeep, overbuy=False, gold=1e9, pump=None, settle_day=1.0, next_only=False):
        self.m, self.cap, self.v, self.upkeep, self.overbuy, self.sd = mkt, cap, speed, upkeep, overbuy, settle_day
        self.next_only = next_only  # bot's TradeSingleVisit: buy only for the next port
        self.pump = pump  # gold reserve above which loop ports at max share get 20 bags of commercial invest per visit
        self.day = float(mkt.day0)
        self.gold = gold
        self.cargo = []  # (cid, g, cost, dest)
        self.pumped = 0

    def advance(self, days):
        end = self.day + days
        while True:
            nxt = (int(self.day) // 365) * 365 + next((s for s in MONTH_START if s > int(self.day) % 365), 365)
            if nxt > end:
                break
            self.day = float(nxt)
            self.m.month_start(month_of(nxt))
        self.day = end
        self.gold -= self.upkeep * days

    def visit(self, loop, i):
        m, here = self.m, loop[i % len(loop)]
        sold, keep, inc = {}, [], 0.0
        for c in self.cargo:
            if c[3] == here:
                unit = m.sell_price(here, c[0], c[1])
                n, _ = sold.get((c[0], c[1]), (0, unit))
                sold[(c[0], c[1])] = (n + 1, unit)
                inc += unit
            else:
                keep.append(c)
        free = self.cap - len(keep)
        # candidate crates: per slot, normal quota then overbuy at 2x; value = margin per day held
        ahead, cum = [], 0.0
        for k in range(1, len(loop)):
            a, b = loop[(i + k - 1) % len(loop)], loop[(i + k) % len(loop)]
            cum += m.px[a][b] / self.v + self.sd
            ahead.append((b, cum))
        if self.next_only:
            ahead = ahead[:1]
        cands = []
        for sl, cid, g in m.offers(here):
            unit = m.buy_price(here, cid, g)
            q, extra = m.quota(here, sl, self.overbuy)
            for n, cost in ((q, unit), (extra, 2 * unit)):
                if n <= 0:
                    continue
                val, dest = max(((m.sell_price(b, cid, g) - cost) / d, b) for b, d in ahead if b != here)
                if val > 0.05 * cost / ahead[-1][1]:
                    cands += [(val, sl, cid, g, cost, dest)] * n
        cands.sort(key=lambda x: -x[0])
        bought, exp = {}, 0.0
        for r, sl, cid, g, unit, dest in cands[:max(0, free)]:
            if self.gold + inc - exp < unit:
                break
            bought[(sl, cid, g)] = bought.get((sl, cid, g), 0) + 1
            keep.append((cid, g, unit, dest))
            exp += unit
        if bought or sold:
            m.settle(here, bought, sold)
            self.gold += inc - exp
            self.advance(self.sd)
        self.cargo = keep
        if self.pump is not None and m.share[here] >= m.max_share(here) and m.E[here] < 9000:
            cost = 20 * max(1, m.E[here] // 2)
            if self.gold - cost > self.pump:
                self.gold -= cost
                m.pool[here] += cost
                self.pumped += cost
                self.advance(1)
        nxt = loop[(i + 1) % len(loop)]
        self.advance(m.px[here][nxt] / self.v)
        return inc - exp

    def run(self, loop, days):
        start, i = self.day, 0
        while self.day - start < days:
            self.visit(loop, i)
            i += 1
        return self.gold


def eval_loop(mkt, loop, cap, speed, days, upkeep=150, overbuy=False, invest=False, next_only=False):
    """invest: False, True (every loop port to its peaceful max) or a set of ports to buy up."""
    m = copy.deepcopy(mkt)
    spent = setup = 0
    if invest:
        for t in (set(loop) if invest is True else set(invest) & set(loop)):
            s, d = m.buy_share(t, 10 ** 9, m.max_share(t))
            spent += s
            setup += d
    sim = Sim(m, cap, speed, upkeep, overbuy, next_only=next_only)
    sim.advance(setup)
    g = sim.run(loop, days - setup) - 1e9
    return (g - spent) / days, g, spent, setup, m


def candidates(m, regions, need_share=True):
    return [t for t in range(97) if m.active[t] and m.region(t) in regions and (m.share[t] > 0 or not need_share and m.max_share(t) > 0)]


def search(m, regions, cap, speed, days, top, maxlen, invest, overbuy, maxleg):
    towns = candidates(m, regions, need_share=not invest)
    res = []
    for L in range(2, maxlen + 1):
        for combo in itertools.permutations(towns, L):
            if combo[0] != min(combo):
                continue
            if any(m.px[combo[k]][combo[(k + 1) % L]] is None or m.px[combo[k]][combo[(k + 1) % L]] > maxleg for k in range(L)):
                continue
            r = eval_loop(m, list(combo), cap, speed, days, overbuy=overbuy, invest=invest)
            res.append((r[0], combo, r[2], r[3]))
    res.sort(key=lambda x: -x[0])
    return res[:top]


def big_search(m, regions, cap, speed, days, maxlen=8, invest=False, overbuy=False, next_only=False, maxleg=6000, starts=2):
    """Loops of up to maxlen ports in the given regions by local search: start from the best 2-3 port loops, then insert /
    remove / replace a port or reverse a stretch while money per day improves (first improvement). Restock months, quotas
    and index wear come from the Sim. invest: ports at 0% are contracted when used (their cost counted); at the end each
    other loop port is bought up to its peaceful max only if the loop then earns more net of the cost over `days`
    (investment saturation: a port whose extra quota does not pay back is left as it is)."""
    towns = candidates(m, regions, need_share=not invest)
    cache = {}

    def canon(loop):
        k = loop.index(min(loop))
        return tuple(loop[k:] + loop[:k])

    def legal(loop):
        return len(set(loop)) == len(loop) and all(
            m.px[loop[k]][loop[(k + 1) % len(loop)]] is not None and m.px[loop[k]][loop[(k + 1) % len(loop)]] <= maxleg for k in range(len(loop)))

    def score(loop, inv=frozenset()):
        key = (canon(loop), inv)
        if key not in cache:
            need = frozenset(t for t in loop if m.share[t] == 0) | inv
            cache[key] = eval_loop(m, list(loop), cap, speed, days, overbuy=overbuy, invest=need or False, next_only=next_only)[0]
        return cache[key]

    def moves(loop):
        n = len(loop)
        out = [loop[:i] + loop[i + 1:] for i in range(n)] if n > 2 else []
        for t in towns:
            if t in loop:
                continue
            out += [loop[:i] + [t] + loop[i:] for i in range(1, n + 1)] if n < maxlen else []
            out += [loop[:i] + [t] + loop[i + 1:] for i in range(n)]
        out += [loop[:i] + loop[i:j][::-1] + loop[j:] for i in range(n) for j in range(i + 2, n + 1)]
        return [l for l in out if legal(l)]

    results = []
    for _, start, _, _ in search(m, regions, cap, speed, days, starts, 3, invest, overbuy, maxleg):
        loop, best = list(start), score(list(start))
        improved = True
        while improved:
            improved = False
            for cand in moves(loop):
                s = score(cand)
                if s > best + 1:
                    loop, best, improved = cand, s, True
                    break
        inv = frozenset()
        if invest:
            for t in loop:
                if m.share[t] > 0 and m.share[t] < m.max_share(t) and score(loop, inv | {t}) > score(loop, inv) + 1:
                    inv |= {t}
        results.append((score(loop, inv), list(canon(loop)), sorted(inv)))
    return sorted(results, key=lambda r: -r[0])


def fmt(m, loop):
    return "→".join(f"{m.name(t)}{t}" for t in loop)


def curve(m, regions, gold, cap, speed, horizon, replan, maxlen, invest, overbuy, maxleg, pump=None, targets=(2e6, 5e6, 1e7)):
    """Rolling plan: every `replan` days pick the best loop for the current market, then run it.
    pump: keep this much gold, spend the rest on commercial invest in loop ports already at max share."""
    sim = Sim(m, cap, speed, 150, overbuy, gold, pump)
    hit, rows, t0 = {}, [], sim.day
    while sim.day - t0 < horizon:
        best = search(sim.m, regions, cap, speed, replan, 1, maxlen, invest, overbuy, maxleg)[0]
        if invest:
            for t in set(best[1]):
                s, d = sim.m.buy_share(t, sim.gold - 30000, sim.m.max_share(t))
                sim.gold -= s
                sim.advance(d)
        sim.cargo = []
        g0, d0 = sim.gold, sim.day
        i = 0
        while sim.day - d0 < replan:
            sim.visit(list(best[1]), i)
            i += 1
            for x in targets:
                if x not in hit and sim.gold >= x:
                    hit[x] = sim.day - t0
        rows.append((int(d0 - t0), int(sim.day - t0), fmt(sim.m, best[1]), int(g0), int(sim.gold), (sim.gold - g0) / (sim.day - d0),
                     sim.pumped, [sim.m.E[t] for t in best[1]]))
    return rows, hit


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("cmd", choices=["search", "curve", "fleets", "loop", "big"])
    ap.add_argument("towns", nargs="*", type=int)
    ap.add_argument("--save", default=f"{CORE}/saves/newgame_5.json")
    ap.add_argument("--regions", default="3")
    ap.add_argument("--cap", type=int, default=25)
    ap.add_argument("--speed", type=float, default=205, help="px per sailing day (bot early game ~205)")
    ap.add_argument("--days", type=int, default=365)
    ap.add_argument("--gold", type=float, default=170000)
    ap.add_argument("--day", type=int, default=None, help="game day to start at (sets the month for restocks)")
    ap.add_argument("--top", type=int, default=12)
    ap.add_argument("--maxlen", type=int, default=3)
    ap.add_argument("--maxleg", type=int, default=6000)
    ap.add_argument("--replan", type=int, default=120)
    ap.add_argument("--invest", action="store_true", help="buy loop ports up to max peaceful share first")
    ap.add_argument("--pump", type=float, default=None, help="curve: gold kept; the rest is pumped into loop ports' economy")
    ap.add_argument("--maxbig", type=int, default=8, help="big: most ports in a loop")
    ap.add_argument("--next-only", action="store_true", help="buy only for the next port (the bot's TradeSingleVisit)")
    ap.add_argument("--overbuy", action="store_true", help="purser accounting >=160: buy rest of stock at 2x")
    a = ap.parse_args()
    m = Market(a.save)
    if a.day is not None:
        m.day0 = a.day
    regions = {int(x) for x in a.regions.split(",")}
    if a.cmd == "big":
        for gpd, loop, inv in big_search(m, regions, a.cap, a.speed, a.days, a.maxbig, a.invest, a.overbuy, a.next_only, a.maxleg):
            print(f"{gpd:8,.0f}/day  {len(loop)} ports  {fmt(m, loop)}  invest {inv}")
    elif a.cmd == "loop":
        r = eval_loop(m, a.towns, a.cap, a.speed, a.days, overbuy=a.overbuy, invest=a.invest, next_only=a.next_only)
        print(f"{fmt(m, a.towns)}  {r[0]:,.0f}/day  gross {r[1]:,.0f}  share cost {r[2]:,}  setup {r[3]}d")
    elif a.cmd == "search":
        for gpd, loop, spent, setup in search(m, regions, a.cap, a.speed, a.days, a.top, a.maxlen, a.invest, a.overbuy, a.maxleg):
            print(f"{gpd:8,.0f}/day  {fmt(m, loop)}  shares {spent:,} ({setup}d)")
    elif a.cmd == "curve":
        rows, hit = curve(m, regions, a.gold, a.cap, a.speed, a.days, a.replan, a.maxlen, a.invest, a.overbuy, a.maxleg, a.pump)
        for r in rows:
            print(f"d{r[0]:5}-{r[1]:5}  {r[2]:32} gold {r[3]:>11,} -> {r[4]:>11,}  {r[5]:7,.0f}/day  pumped {r[6]:,} E {r[7]}")
        print("reached:", {f"{k/1e6:g}M": f"d{v:.0f}" for k, v in hit.items()})
    elif a.cmd == "fleets":
        for cap, cost, what in [(10, 0, "start fleet as is (5+4+1)"), (15, 0, "remodel ship2 #26 ->5, ship3 #25 ->5 (free, ~4d)"),
                                (20, 34000, "owner: keep fleet + 2x #25 medium Arabian, 5 holds each"),
                                (25, 34000, "owner + remodel own ships to 5 (bot opening)")]:
            best = search(m, regions, cap, a.speed, a.days, 1, a.maxlen, a.invest, a.overbuy, a.maxleg)[0]
            print(f"cap {cap:2}  cost {cost:6,}  {best[0]:7,.0f}/day  payback {cost / max(1, best[0]):5.1f}d  {fmt(m, best[1])}  [{what}]")


if __name__ == "__main__":
    main()
