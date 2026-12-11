"""Run python code in a new cell of the open Colab tab and print its output.
usage: python colab_exec.py <code.py> [wait_seconds] [tab]"""
import json, subprocess, sys, time
code = open(sys.argv[1], encoding='utf-8').read()
wait = float(sys.argv[2]) if len(sys.argv) > 2 else 60
tab = sys.argv[3] if len(sys.argv) > 3 else 'colab'
here = __file__.rsplit('\\', 1)[0].rsplit('/', 1)[0]
def ev(js):
    open(here + '/_ev.js', 'w', encoding='utf-8').write(js)
    return subprocess.run(['node', here + '/cdp.mjs', 'eval', tab, here + '/_ev.js'], capture_output=True, text=True, encoding='utf-8', timeout=30).stdout.strip()
cid = ev("""(()=>{const n=colab.global.notebook;const id=n.addNewCell('code');const c=n.cells.find(x=>x.getId&&x.getId()===id)||n.cells[n.cells.length-1];c.setText(%s);c.manualExecute?c.manualExecute():c.autoExecute();return n.cells.indexOf(c)})()""" % json.dumps(code))
print('cell', cid)
t0 = time.time()
while True:
    time.sleep(3)
    r = ev("""(()=>{const c=colab.global.notebook.cells[%s];return JSON.stringify({run:c.isRunning(),out:(c.getOutputArea&&c.getOutputArea()&&c.getOutputArea().element_?c.getOutputArea().element_.innerText:(c.element_?c.element_.innerText:'')).slice(-4000)})})()""" % cid)
    try: d = json.loads(r)
    except Exception: print(r); break
    if not d['run'] or time.time() - t0 > wait:
        print(d['out']); print('running' if d['run'] else 'done'); break
