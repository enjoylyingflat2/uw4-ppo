import json,math,struct,sys
D='D:/UW4_PPO_dottas/data/'
sinq=json.load(open(D+'sail_tables.json'))['sin_quarter']
def Dir(a):
    a&=255
    if a<=64: return sinq[a]
    if a<=128: return sinq[128-a]
    if a<=192: return -sinq[a-128]
    return -sinq[256-a]
clim=open(D+'climate_zones.bin','rb').read(); cur=open(D+'ocean_currents.bin','rb').read()
COLS,ROWS,CELL=50,25,800
def climate(layer,gx,gy): return struct.unpack_from('<H',clim,(gx+COLS*(gy+ROWS*layer))*2)[0]
def current(gx,gy): return struct.unpack_from('<H',cur,(gx+COLS*gy)*2)[0]
RIG=(30,20,110,134)  # F,M,Z,L : t29 [13,13,13] + bow + stern
def speed(heading,x,y,layer,off=10,rig=RIG):
    gx=min(max(int(x)//CELL,0),COLS-1); gy=min(max(int(y)//CELL,0),ROWS-1)
    w=climate(layer,gx,gy); wa=(off+((w&15)<<4))&255; ws=((w>>4)&15)+6
    c=current(gx,gy); cd=(c&15)<<4; cs=(c>>4)&15
    F,M,Z,L=rig; best=0
    for sa in range(0,256,4):
        edi=M+F; ebp=L+Z; ad=abs(heading-wa)
        if ad<32: edi=M*ad//32+F; ebp=L*ad//32+Z
        d1=Dir((sa+64)&255); d2=Dir((sa+heading-wa+64)&255)
        raw=(d1*d2*ebp*ws)//131072 if 42<sa<214 else ((d1*edi+(ebp<<7))*d2*ws)//131072
        th=96 if raw<=0 else raw+ebp+192
        term=Dir((cd-heading+64)&255)*cs*th//256
        sp=int(math.isqrt(max(0,th*th+cs*cs+term)))
        best=max(best,sp)
    return best
def ang(dx,dy): return int(round(math.atan2(dx,-dy)/(2*math.pi)*256))&255
def vmg(desired,x,y,layer):
    b=0
    for h in range(0,256,8):
        diff=((h-desired+128)&255)-128
        if abs(diff)>=64: continue
        v=speed(h,x,y,layer)*math.cos(diff*2*math.pi/256)
        b=max(b,v)
    return b
R=json.load(open(D+'sail_routes.json',encoding='utf-8'))
WP={w['id']:(w['x'],w['y']) for w in R['waypoints']}
TS=json.load(open(D+'town_statics.json',encoding='utf-8'))
TS=TS if isinstance(TS,list) else next(iter(TS.values()))
ENT={t['id']:(t['sea_entry_x'],t['sea_entry_y']) for t in TS}
def route_pts(r):
    pts=[ENT[r['start_town_id']]]+[WP[w['point_id']] for w in r['waypoints']]+[ENT[r['end_town_id']]]
    out=[pts[0]]
    for q in pts[1:]:
        if q!=out[-1]: out.append(q)
    return out
def leg_time(pts,layer,rev=False,step=200):
    if rev: pts=pts[::-1]
    t=0.0
    for (x0,y0),(x1,y1) in zip(pts,pts[1:]):
        L=math.dist((x0,y0),(x1,y1)); h=ang(x1-x0,y1-y0); n=max(1,int(L//step))
        for i in range(n):
            x=x0+(x1-x0)*(i+.5)/n; y=y0+(y1-y0)*(i+.5)/n
            v=vmg(h,x,y,layer); t+=(L/n)/max(v,1)
    return t  # units: px / speedunit
if __name__=='__main__':
    routes={(r['start_town_id'],r['end_town_id']):r for r in R['routes']}
    legs=[(int(a),int(b)) for a,b in (s.split('-') for s in sys.argv[1].split(','))]
    for a,b in legs:
        r=routes.get((a,b)); rev=False
        if r is None: r=routes[(b,a)]; rev=True
        pts=route_pts(r)
        print(a,b,r['length'],[round(r['length']/leg_time(pts,ly,rev)) for ly in (0,1)])
