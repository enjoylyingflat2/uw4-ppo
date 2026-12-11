import json,heapq,sys
D="D:/UW4_PPO_core/"
S=json.load(open(D+"saves/newgame_5.json",encoding='utf-8'))
R=json.load(open(D+"data/sail_routes.json",encoding='utf-8'))
T=S['towns'];TS=S['town_statics'];C=S['commodities'];SAP=S['sea_area_prices'];P=S['player_force_id']
out=open(sys.argv[1],'w',encoding='utf-8')
adj={i:[] for i in range(97)}
for r in R['routes']:
    adj[r['start_town_id']].append((r['end_town_id'],r['length']));adj[r['end_town_id']].append((r['start_town_id'],r['length']))
def dij(s):
    d={s:0};pq=[(0,s)]
    while pq:
        c,u=heapq.heappop(pq)
        if c>d[u]:continue
        for v,w in adj[u]:
            if c+w<d.get(v,1<<60):d[v]=c+w;heapq.heappush(pq,(c+w,v))
    return d
M={s:dij(s) for s in range(97)}
json.dump({"_note":"shortest route-graph length (px) between ports, Dijkstra over data/sail_routes.json route.length, all ports passable (autosail additionally needs player share>0 at every port on path). days ~= px / (px per day); see A_機制公式.md section 5","px":[[M[a].get(b) for b in range(97)] for a in range(97)]},open("D:/UW4_PPO/docs/claude_line/route_px.json","w",encoding='utf-8'))
def region(t):return SAP[TS[t]['sea_area_id']]['region_index']
def share(t):return sum(s['share_percent'] for s in T[t]['force_shares'] if s['force_id']==P)
def grade(t,sl):
    st=TS[t]['specialty_slots'][sl];cid=st['commodity_id']
    if cid>=105 or not (C[cid]['trade_flags']&1) or T[t]['economy_dev']<st['required_dev']:return None
    g=C[cid]['grade_step'];return 5 if g<=0 else max(1,min(5,6-(T[t]['economy_dev']-st['required_dev'])//g))
RATE={1:150,2:130,3:120,4:110,5:100}
def idx(t,cid):return T[t]['category_price_index'][C[cid]['category_id']]
def price(t,base,cid,gr):return base*idx(t,cid)*RATE[gr]//100//100
def local(t,cid):
    for sl in range(5):
        if TS[t]['specialty_slots'][sl]['commodity_id']==cid and grade(t,sl):return sl
    return None
def sellp(t,cid,gr):
    sl=local(t,cid)
    if sl is not None:return price(t,T[t]['specialty_slots'][sl]['base_buy_price'],cid,gr)>>1
    return price(t,SAP[TS[t]['sea_area_id']]['base_sell_prices'][cid],cid,gr)
offers=[]
for t in range(97):
    if not(T[t]['town_flags']&1):continue
    for sl in range(5):
        gr=grade(t,sl)
        if not gr:continue
        st=TS[t]['specialty_slots'][sl];cid=st['commodity_id']
        full=st['base_supply']*(T[t]['economy_dev']//50+100)//100
        offers.append(dict(t=t,sl=sl,cid=cid,gr=gr,buy=price(t,T[t]['specialty_slots'][sl]['base_buy_price'],cid,gr),full=full,quota=min(full,share(t)*full//100)))
print("cargo-crate offers in IO (region3) & player quota at start:",file=out)
for o in offers:
    if region(o['t'])==3:print(o['t'],TS[o['t']]['name'],C[o['cid']]['name'],'cat',C[o['cid']]['category_id'],'gr',o['gr'],'buy',o['buy'],'full',o['full'],'quota',o['quota'],file=out)
# best pairs within distance limit from IO towns
print("\nbest margins: source in region 3/4/2, dest any, margin per crate, route px",file=out)
pairs=[]
for o in offers:
    if region(o['t']) not in (3,):continue
    for d in range(97):
        if d==o['t'] or not(T[d]['town_flags']&1):continue
        dist=M[o['t']].get(d)
        if dist is None or dist>6000:continue
        m=sellp(d,o['cid'],o['gr'])-o['buy']
        if m>0:pairs.append((m,o['t'],d,o['cid'],o['buy'],dist,o['quota'],o['full']))
pairs.sort(reverse=True)
for m,s,d,cid,b,dist,q,full in pairs[:80]:
    print(f"{TS[s]['name']}#{s} -> {TS[d]['name']}#{d} {C[cid]['name']} buy {b} margin {m} ({m*100//b}%) dist {dist} quota {q}/{full}",file=out)
# per-town: for Basra region the price list of sale of everything
print("\n=== Gulf/Arabian loop matrix: best goods per leg (start shares) ===",file=out)
G=[38,41,40,39,76,77,46,43,42,44]
for s in G:
    for d in G:
        if s==d:continue
        best=[]
        for o in offers:
            if o['t']!=s:continue
            m=sellp(d,o['cid'],o['gr'])-o['buy']
            best.append((m,C[o['cid']]['name'],o['buy'],o['quota'],o['full']))
        best.sort(reverse=True)
        print(f"{TS[s]['name']}#{s}->{TS[d]['name']}#{d} {M[s][d]}px :", '; '.join(f"{n} {b}->+{m} q{q}/{f}" for m,n,b,q,f in best[:4]),file=out)
