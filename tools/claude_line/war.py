import json
S=json.load(open("D:/UW4_PPO_core/saves/newgame_5.json",encoding='utf-8'))
T=S['towns'];TS=S['town_statics'];SAP=S['sea_area_prices'];F=S['forces'];P=S['player_force_id']
def conv(v,pool,step):
    a=pool
    while a>0:
        band=v//1000+1;unit=band*step;take=max(1,a//unit);room=band*1000-v;take=min(take,room);v+=take;a-=take*unit
        if v>=9999:return 9999
    return v
caps={F[f]['capital_town_id'] for f in range(len(F))}
for r in (2,4,5,0):
    tot=0;gold=0;bon=0;days=0;rows=[]
    for i,(t,st) in enumerate(zip(T,TS)):
        if not(t['town_flags']&1) or SAP[st['sea_area_id']]['region_index']!=r:continue
        E,M=t['economy_dev'],t['military_dev'];k=E+M+1000
        floor=5 if i in caps else 0
        n=100-floor
        per=min(E,M)//2; cost=(E+M)//4+per*(n-1)
        infl=k*n//2000
        end=100-floor;step=10 if end==100 else 20
        useM=M<=E
        dE=conv(E,0 if useM else cost,step)-E;dM=conv(M,cost if useM else 0,step)-M
        b=end*(dE+dM)//2000
        tot+=infl;bon+=b;gold+=cost;days+=(n+19)//20
    print(r,'war-all-towns infl',tot,'month bonus',bon,'gold',gold,'actdays',days,'=> total',tot+bon)
