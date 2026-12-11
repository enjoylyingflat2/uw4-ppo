import json,sys
S=json.load(open("D:/UW4_PPO_core/saves/newgame_5.json",encoding='utf-8'))
T=S['towns'];TS=S['town_statics'];SAP=S['sea_area_prices'];F=S['forces'];P=S['player_force_id']
out=open(sys.argv[1],'w',encoding='utf-8')
RN=['北海','地中海','非洲','印度洋','東南亞','東亞','新大陸']
def conv(v,pool,step):
    a=pool
    while a>0:
        band=v//1000+1;unit=band*step;take=max(1,a//unit);room=band*1000-v;take=min(take,room);v+=take;a-=take*unit
        if v>=9999:return 9999
    return v
res={}
for r in range(7):
    L=[]
    for i,(t,st) in enumerate(zip(T,TS)):
        if not(t['town_flags']&1) or SAP[st['sea_area_id']]['region_index']!=r:continue
        sh=[(s['force_id'],s['share_percent']) for s in t['force_shares'] if s['force_id']!=26]
        mine=sum(p for f,p in sh if f==P);free=100-sum(p for f,p in sh)
        E,M=t['economy_dev'],t['military_dev'];k=E+M+1000
        fb=t['facility_bitmask'];ex=bool(fb&2);pal=bool(fb&(3<<6))
        if free<=0:continue
        # plan: if mine==0: contract 1% (needs palace) ; then cheapest of eco/mil invest for the rest, in chunks of 20
        useMil = pal and (not ex or M<=E)
        per=(M//2) if useMil else (E//2)
        cost=0;infl=0;poolE=0;poolM=0;rem=free;days=0
        if mine==0:
            fee=(E+M)//4;n=min(20,rem) if per>=fee else 1
            cost+=fee*n;poolE+=fee*n//2;poolM+=fee*n//2;infl+=k*n//2000;rem-=n;days+=1
        while rem>0:
            n=min(20,rem);cost+=per*n;infl+=k*n//2000;rem-=n;days+=1
            if useMil:poolM+=per*n
            else:poolE+=per*n
        end=mine+free;step=10 if end==100 else 20
        dE=conv(E,poolE,step)-E;dM=conv(M,poolM,step)-M
        bonus=end*(dE+dM)//2000
        band=min(E,M)//1000+1
        L.append(dict(id=i,name=st['name'],E=E,M=M,free=free,mine=mine,cost=cost,infl=infl,bonus=bonus,days=days,gpi=round(cost/(infl+bonus)),pump=200*band,pumpday=min(E,M)//(20*band) if end==100 else 0,mono=end==100))
    L.sort(key=lambda x:x['gpi'])
    base=F[P]['sea_area_influence'][r]
    print(f"\n## {r} {RN[r]} start {base}",file=out)
    cum=base;cg=0;cd=0
    for x in L:
        cum+=x['infl']+x['bonus'];cg+=x['cost'];cd+=x['days']
        print(f"{x['id']:>2} {x['name']} E{x['E']} M{x['M']} free{x['free']} cost{x['cost']} infl+{x['infl']} month+{x['bonus']} g/infl {x['gpi']} actDays{x['days']} {'MONO pump '+str(x['pump'])+'g/infl '+str(x['pumpday'])+'/day' if x['mono'] else ''} | cum {cum} gold {cg} days {cd}",file=out)
    res[r]=L
js=[]
for r,L in res.items():
    for x in L:
        t=T[x['id']]
        js.append(dict(id=x['id'],name=x['name'],region=r,eco=x['E'],mil=x['M'],k=x['E']+x['M']+1000,
          shares_start=[[s['force_id'],s['share_percent']] for s in t['force_shares'] if s['force_id']!=26],
          free_pct=x['free'],player_pct=x['mine'],
          price_per_pct_eco=x['E']//2,price_per_pct_mil=max(1,x['M']//2),contract_fee_per_pct=(x['E']+x['M'])//4,
          buy_free_cost=x['cost'],buy_free_infl_now=x['infl'],buy_free_infl_monthstart=x['bonus'],gold_per_infl=x['gpi'],invest_actions=x['days'],
          monopoly_after=x['mono'],pump_gold_per_infl=x['pump'] if x['mono'] else None))
json.dump({"_note":"Woodin newgame_5 start state. Peace-only (free share). infl_now=floor((E+M+1000)*pct/2000) per 20%-action; monthstart=share*dDev/2000 after ConvertPool (step10 if 100% else 20). pump=gold per influence for further dev investment at 100% (200*band). See A_機制公式.md §1-2.","towns":js},open("D:/UW4_PPO/docs/claude_line/influence_towns.json","w",encoding='utf-8'),ensure_ascii=False,indent=0)
