import re, sys, json, collections
# usage: nav2.py <log> <out> ...  -- classify wasted legs: same-port returns by cause, diversions
port = re.compile(r'^\[([^\]]+)\] d(\d+) (\S+?)\((\d+)\) gold=.*?→ (\S+?)\((\d+)\)')
port0 = re.compile(r'^\[([^\]]+)\] d(\d+) (\S+?)\((\d+)\) gold=')
emerg = re.compile(r'緊急：.*→ 改去 (\S+)')
tot = collections.defaultdict(lambda: [0, 0])
for log, out in zip(sys.argv[1::2], sys.argv[2::2]):
    pd = json.loads(re.search(r'"PhaseDays":(\[[^\]]*\])', open(out, encoding='utf-8').read()).group(1))
    ph = lambda d: max(i for i, s in enumerate(pd) if 0 <= s <= d)
    per = collections.defaultdict(lambda: [0, 0])
    prev = None; between = []
    for ln in open(log, encoding='utf-8'):
        m = port0.match(ln)
        if not m:
            if prev: between.append(ln)
            continue
        day, town, name = int(m[2]), int(m[4]), m[3]
        m2 = port.match(ln)
        if prev:
            pday, ptown, pdest, pname = prev
            txt = ''.join(between)
            if day == pday and town == ptown and not txt.strip(): pass  # same visit, two log lines
            elif town == ptown:
                if '[自動移動失敗]' in txt: k = 'return:autosail-refused'
                elif any(e == name for e in emerg.findall(txt)): k = 'return:emergency(supplies)'
                elif '撤退' in txt: k = 'return:after-battle'
                else: k = 'return:other'
                per[k][0] += 1; per[k][1] += day - pday
                per[f'{k}@P{ph(pday)}'][0] += 1; per[f'{k}@P{ph(pday)}'][1] += day - pday
            elif pdest is not None and town != pdest:
                k = 'divert:emergency' if emerg.search(txt) else 'divert:missed' if 'missed' in txt else 'divert:other'
                per[k][0] += 1
        prev = (day, town, int(m2[6]) if m2 else None, name); between = []
    print(log.split('/')[-1], ' '.join(f"{k}={v[0]}/{v[1]}d" for k, v in sorted(per.items()) if '@' not in k))
    print('   ', ' '.join(f"{k.split(':')[1]}={v[0]}/{v[1]}d" for k, v in sorted(per.items()) if '@' in k))
    for k, v in per.items():
        if '@' not in k: tot[k][0] += v[0]; tot[k][1] += v[1]
print('TOTAL', ' '.join(f"{k}={v[0]}/{v[1]}d" for k, v in sorted(tot.items(), key=lambda kv: -kv[1][1])))
