import sys,json
sys.path.insert(0,'C:/Users/Pinchia/AppData/Local/Temp/claude/s/217605993512/scratchpad')
import importlib.util
spec=importlib.util.spec_from_file_location('season','C:/Users/Pinchia/AppData/Local/Temp/claude/s/217605993512/scratchpad/season.py')
m=importlib.util.module_from_spec(spec); sys.argv=['x','0-1']
try: spec.loader.exec_module(m)
except SystemExit: pass
TS={t['id']:t['name'] for t in m.TS}
out=open('D:/UW4_PPO/huamei/notes/season_routes.tsv','w',encoding='utf-8')
out.write('# manual-sail estimate per autosail-graph route, both directions, both half-years (layer0=Jan-Jun, layer1=Jul-Dec).\n')
out.write('# idx = Core-formula best-VMG speed index (t29 [13,13,13]+bow+stern, wind offset 10, all sail angles incl. the TurnSail dead zone); px/day ~= idx*0.25 (measured average, seed 6) .. idx*0.37 (best open-water legs)\n')
out.write('route\tfrom\tto\tfrom_name\tto_name\tlength\tidx_H1\tidx_H2\tdays_H1\tdays_H2\tbetter\n')
for r in m.R['routes']:
    pts=m.route_pts(r)
    for rev in (False,True):
        a,b=(r['start_town_id'],r['end_town_id']) if not rev else (r['end_town_id'],r['start_town_id'])
        idx=[round(r['length']/m.leg_time(pts,ly,rev,step=300)) for ly in (0,1)]
        days=[round(r['length']/(i*0.25),1) for i in idx]
        out.write(f"{r['id']}\t{a}\t{b}\t{TS[a]}\t{TS[b]}\t{r['length']}\t{idx[0]}\t{idx[1]}\t{days[0]}\t{days[1]}\t{'H1' if idx[0]>=idx[1] else 'H2'}\n")
    out.flush()
out.close(); print('done')
