"""Claude line Colab batch: [CL_SEEDS=a,b] python3 cl_colab.py <variant> <bot_dir> KEY=VAL ... ; seeds a..b-1 (default 1..32), results to Drive uw4_cl/<variant>.jsonl"""
from concurrent.futures import ThreadPoolExecutor, as_completed
import json, os, subprocess, sys, time
from pathlib import Path
OUT = Path('/content/drive/MyDrive/uw4_cl'); ROOT = Path('/content/uw4')
variant, bot_dir = sys.argv[1], Path(sys.argv[2])
SEEDS = range(*map(int, os.environ.get('CL_SEEDS', '1,33').split(',')))
extra = dict(a.split('=', 1) for a in sys.argv[3:])
def run(seed):
    env = dict(os.environ, UW4SR_KITE='none', UW4SR_VILLAGE='0', UW4SR_WAF11='0', **extra)
    log = OUT / 'logs' / f'{variant}-s{seed:02d}.log'
    cmd = [str(bot_dir / 'Uw4.Rl.Bot'), 'woodin-speedrun', '--root', str(ROOT), '--gate', '4', '--seed', str(seed),
           '--max-days', '8000', '--max-steps', '400000', '--minutes', '12', '--log-out', str(log)]
    t = time.monotonic()
    p = subprocess.run(cmd, check=True, capture_output=True, text=True, encoding='utf-8', env=env)
    row = json.loads(p.stdout.split('SPEEDRUN_JSON:', 1)[1]); row.update(Variant=variant, WallSec=round(time.monotonic() - t, 1))
    return row
(OUT / 'logs').mkdir(parents=True, exist_ok=True)
target = OUT / f'{variant}.jsonl'
done = {json.loads(l)['Seed'] for l in target.read_text().splitlines()} if target.exists() else set()
with ThreadPoolExecutor(os.cpu_count()) as ex:
    futs = [ex.submit(run, s) for s in SEEDS if s not in done]
    for f in as_completed(futs):
        try:
            r = f.result()
            with target.open('a') as fh: fh.write(json.dumps(r, ensure_ascii=False) + '\n')
            print(variant, r['Seed'], r['Days'], r.get('FailCode') or 'CLEAR', flush=True)
        except Exception as e:
            print('ERR', repr(e)[:300], flush=True)
(OUT / f'{variant}.done').write_text('ok')
