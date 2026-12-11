"""Extract ports.json + sail route sanity stats for UW4 route planner (read-only on Core data)."""
import json, math, struct, sys, heapq

DATA = "D:/UW4_PPO_core/data"
OUT = "D:/UW4_PPO/docs/claude_line/ports.json"

def load(n):
    with open(f"{DATA}/{n}", encoding="utf-8") as f:
        return json.load(f)

towns = load("town_statics.json")
prices = load("sea_area_prices.json")
routes_doc = load("sail_routes.json")
assert all(p["id"] == i for i, p in enumerate(prices)), "sea_area_prices id != index"
region_names = {a["id"]: a["name"] for a in routes_doc["sea_areas"]}

def region_of(t):
    a = t["sea_area_id"]
    return prices[a]["region_index"] if a < len(prices) else 0  # TownQueries.RegionOf

ports = []
for t in towns:
    off = 24 if t["is_major_port"] else 16
    ports.append({
        "id": t["id"], "name": t["name"],
        "sea_area_id": t["sea_area_id"],
        "sea_area_name": prices[t["sea_area_id"]]["name"] if t["sea_area_id"] < len(prices) else None,
        "region": region_of(t), "region_name": region_names.get(region_of(t)),
        "x": t["map_x"], "y": t["map_y"],
        "dock_x": t["map_x"] + off, "dock_y": t["map_y"] + off,
        "sea_entry_x": t["sea_entry_x"], "sea_entry_y": t["sea_entry_y"],
        "is_major": t["is_major_port"],
        "governing_force_id": t["governing_force_id"],
    })
with open(OUT, "w", encoding="utf-8") as f:
    json.dump({"_note": "x,y=town_statics map_x/map_y; dock_*=map+24(major)/16 (SailingRules.PortOffset); "
                         "sea_entry=autosail node; region=sea_area_prices[sea_area_id].region_index (0..6)",
               "ports": ports}, f, ensure_ascii=False, indent=1)
print("wrote", OUT, len(ports))

# ---- route sanity: stored length vs geometric length, seam crossing ----
wp = {p["id"]: (p["x"], p["y"]) for p in routes_doc["waypoints"]}
def nodes(r):
    a, b = towns[r["start_town_id"]], towns[r["end_town_id"]]
    pts = [(a["sea_entry_x"], a["sea_entry_y"])]
    pts += [wp[w["point_id"]] for w in sorted(r["waypoints"], key=lambda w: w["slot"])]
    pts.append((b["sea_entry_x"], b["sea_entry_y"]))
    return pts
ratios, seam = [], 0
for r in routes_doc["routes"]:
    pts = nodes(r)
    geo = sum(math.dist(pts[i], pts[i + 1]) for i in range(len(pts) - 1))
    ratios.append(r["length"] / geo if geo else 0)
    if any(abs(pts[i][0] - pts[i + 1][0]) > 20000 for i in range(len(pts) - 1)):
        seam += 1
ratios.sort()
print("routes", len(ratios), "length/geo min/med/max", round(ratios[0], 3), round(ratios[len(ratios)//2], 3), round(ratios[-1], 3), "seam-crossing legs", seam)
maxwp = max(len(r["waypoints"]) for r in routes_doc["routes"])
print("max waypoints/route", maxwp)

# ---- climate headwind fraction along routes (autosail test: (wind - heading)&255 in 96..160) ----
clim = open(f"{DATA}/climate_zones.bin", "rb").read()
def wind(layer, x, y):
    gx = min(max(x // 800, 0), 49); gy = min(max(y // 800, 0), 24)
    w = struct.unpack_from("<H", clim, (gx + 50 * (gy + 25 * layer)) * 2)[0]
    return (w & 15) << 4, (w >> 4) & 15
def heading(dx, dy):  # 0=north,64=east, y grows south
    return int(round(math.atan2(dx, -dy) / (2 * math.pi) * 256)) & 255
for layer in (0, 1):
    for off in (0, 10, 20):
        tot = head = 0.0
        for r in routes_doc["routes"]:
            pts = nodes(r)
            for i in range(len(pts) - 1):
                (x0, y0), (x1, y1) = pts[i], pts[i + 1]
                L = math.dist(pts[i], pts[i + 1]); n = max(1, int(L // 100))
                for fwd in (True, False):
                    h = heading(x1 - x0, y1 - y0) if fwd else heading(x0 - x1, y0 - y1)
                    for k in range(n):
                        x = int(x0 + (x1 - x0) * (k + .5) / n); y = int(y0 + (y1 - y0) * (k + .5) / n)
                        d = ((wind(layer, x, y)[0] + off) - h) & 255
                        tot += L / n
                        if 96 <= d <= 160: head += L / n
        print(f"layer {layer} (months {'1-6' if layer==0 else '7-12'}) offset {off}: headwind share {head/tot:.2%}")

# ---- shortest route-graph lengths from Basra (all ports passable) ----
adj = {i: [] for i in range(97)}
for r in routes_doc["routes"]:
    adj[r["start_town_id"]].append((r["end_town_id"], r["length"]))
    adj[r["end_town_id"]].append((r["start_town_id"], r["length"]))
def dij(s):
    d = {s: 0}; pq = [(0, s)]
    while pq:
        c, u = heapq.heappop(pq)
        if c > d[u]: continue
        for v, w in adj[u]:
            if c + w < d.get(v, 1 << 60):
                d[v] = c + w; heapq.heappush(pq, (c + w, v))
    return d
d = dij(38)
print("reachable from Basra:", len(d), "of 97; unreachable:", [towns[i]["name"] for i in range(97) if i not in d])
for name in ["亞丁", "霍爾木茲", "卡利卡特", "果亞", "麻六甲", "杭州", "伊斯坦堡", "里斯本", "倫敦", "開普敦", "哈瓦那"]:
    ids = [t["id"] for t in towns if t["name"] == name]
    if ids and ids[0] in d:
        print(f"Basra->{name}#{ids[0]}: {d[ids[0]]} px")
