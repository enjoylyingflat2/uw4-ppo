import re, sys, json
# usage: nav.py <log> <out>  -- auto-sail refusals and same-port re-docks, per phase
log, out = sys.argv[1], sys.argv[2]
pd = json.loads(re.search(r'"PhaseDays":(\[[^\]]*\])', open(out, encoding='utf-8').read()).group(1))
def phase(d): return max(i for i, s in enumerate(pd) if 0 <= s <= d)
port = re.compile(r'^\[([^\]]+)\] d(\d+) (\S+?)\((\d+)\) gold=')
fail = re.compile(r'^\[自動移動失敗\] d(\d+) (\S+?)\((\d+)\) → (\S+?)\((\d+)\) fix=(\w+)')
ev = []
for ln in open(log, encoding='utf-8'):
    m = fail.match(ln)
    if m: ev.append(('F', int(m[1]), int(m[3]), m[2], int(m[5]), m[4])); continue
    m = port.match(ln)
    if m: ev.append(('P', int(m[2]), int(m[4]), m[3], m[1]))
stats = {}
rows = []
for i, e in enumerate(ev):
    if e[0] != 'F' or (i + 1 < len(ev) and ev[i+1][0] == 'F'): continue  # same refusal logged twice: count once
    nxt = next((x for x in ev[i+1:] if x[0] == 'P'), None)
    ph = phase(e[1]); st = stats.setdefault(ph, [0, 0, 0])
    st[0] += 1
    if nxt and nxt[2] == e[2]:
        st[1] += 1; st[2] += nxt[1] - e[1]
        rows.append(f"  P{ph} d{e[1]} {e[3]} -> {e[5]}: back at {e[3]} d{nxt[1]} (+{nxt[1]-e[1]})")
    else:
        rows.append(f"  P{ph} d{e[1]} {e[3]} -> {e[5]}: next {nxt[3] if nxt else '-'} d{nxt[1] if nxt else '-'}")
if '-v' in sys.argv: print('\n'.join(rows))
tot = [sum(v[k] for v in stats.values()) for k in range(3)]
print('fails/bounces/days per phase:', ' '.join(f"P{p}:{v[0]}/{v[1]}/{v[2]}" for p, v in sorted(stats.items())), '| total', '/'.join(map(str, tot)))
