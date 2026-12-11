import json,sys,math
S=json.load(open(sys.argv[1],encoding='utf-8'))
out=open(sys.argv[2],'w',encoding='utf-8')
T=S['towns'];TS=S['town_statics'];F=S['forces'];SAP=S['sea_area_prices'];C=S['commodities']
P=S['player_force_id']
print('player force',P,'treasury',F[P]['treasury_gold'],'infl',F[P]['sea_area_influence'],file=out)
print('player_person gold?',{k:v for k,v in S['player_person'].items() if 'gold' in k.lower()} if isinstance(S['player_person'],dict) else S['player_person'],file=out)
RN=['北海','地中海','非洲','印度洋','東南亞','東亞','新大陸']
def fname(f): return F[f]['name'] if f<len(F) else str(f)
rows=[]
for i,(t,st) in enumerate(zip(T,TS)):
    if not (t['town_flags']&1): continue
    sea=st['sea_area_id']; reg=SAP[sea]['region_index'] if sea<len(SAP) else -1
    sh=[(s['force_id'],s['share_percent']) for s in t['force_shares'] if s['force_id']!=26]
    occ=sum(p for f,p in sh); mine=sum(p for f,p in sh if f==P)
    fb=t['facility_bitmask']; ex=bool(fb&2); pal=bool(fb&(1<<6)) or bool(fb&(1<<7))
    E,M=t['economy_dev'],t['military_dev']; k=E+M+1000
    free=100-occ
    # cheapest per-% price once share>0
    opts=[]
    if ex: opts.append(E//2)
    if pal: opts.append(max(1,M//2))
    per=min(opts) if opts else None
    entry=(E+M)//4 if pal else None
    rows.append(dict(id=i,name=st['name'],reg=reg,E=E,M=M,k=k,sh=sh,free=free,mine=mine,ex=ex,pal=pal,per=per,entry=entry,major=st['is_major_port'],caps=[f for f in range(len(F)) if F[f]['capital_town_id']==i]))
for r in range(7):
    rr=[x for x in rows if x['reg']==r]
    tot=0;cost=0;days=0
    print(f'\n## region {r} {RN[r]}  player infl={F[P]["sea_area_influence"][r]}',file=out)
    print('id name E M k shares free mine ex pal per%gold entry gain_free gold_free g/infl',file=out)
    for x in sorted(rr,key=lambda x:x['id']):
        g=x['k']*x['free']//2000 if (x['free']>0) else 0
        # cost: if mine==0 need contract (pal) for first chunk else invest
        if x['free']>0 and (x['per'] or x['entry']):
            if x['mine']>0 and x['per']: c=x['per']*x['free']
            elif x['entry'] and x['per']: c=x['entry']*1+x['per']*(x['free']-1)
            elif x['entry']: c=x['entry']*x['free']
            else: c=None  # exchange only, share 0 -> invest only fills pool
        else: c=None
        gi=(c/g) if (c and g) else None
        if c: tot+=g;cost+=c
        shs=','.join(f'{fname(f)[:6]}:{p}' for f,p in x['sh'])
        print(x['id'],x['name'],x['E'],x['M'],x['k'],'['+shs+']',x['free'],x['mine'],int(x['ex']),int(x['pal']),x['per'],x['entry'],g,c,round(gi) if gi else None,'MAJOR' if x['major'] else '', 'CAP'+str(x['caps']) if x['caps'] else '',file=out)
    print(f'  => free-share influence reachable (peace) = +{tot} at {cost} gold; total = {F[P]["sea_area_influence"][r]+tot}',file=out)
# forces summary
print('\n## forces',file=out)
for f in range(len(F)):
    fo=F[f]
    if fo['capital_town_id']==26 or fo['capital_town_id']>=97: continue
    print(f,fo['name'],'cap',fo['capital_town_id'],TS[fo['capital_town_id']]['name'],'infl',fo['sea_area_influence'],'gold',fo['treasury_gold'],'dipl_with_player',fo['diplomatic_states'][P] if P<len(fo['diplomatic_states']) else None,file=out)
