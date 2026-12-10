import json,statistics
rs=json.load(open('/home/claude/exp/baseline_v10f.json')); cap=6000
cl=sorted(r['Days'] for r in rs if r['Gate4Ok'] and r['Days']<=cap)
capped=[(r['Days'] if r['Gate4Ok'] and r['Days']<=cap else cap+500) for r in rs]
p192=[r['Proof192Day'] for r in rs if r['Proof192Day']>0]
print('baseline cap6000: clears',len(cl),'best',cl[0],'med',statistics.median(cl),'capMean',round(statistics.mean(capped)),'#192',len(p192),'med192',statistics.median(p192))
