// Minimal Chrome DevTools Protocol helper for the AI Chrome (port 9333).
// node cdp.mjs tabs
// node cdp.mjs open <url>
// node cdp.mjs eval <tabIdPrefix|url-substring> <js-file-or-expression>
// node cdp.mjs shot <tab> <out.png>
// node cdp.mjs key <tab> <text>        (types text via Input.insertText)
const BASE = 'http://127.0.0.1:9333';
const [cmd, a1, a2] = process.argv.slice(2);
import { readFileSync, writeFileSync, existsSync } from 'node:fs';

async function tabs() {
  return (await (await fetch(`${BASE}/json/list`)).json()).filter(t => t.type === 'page');
}
async function pick(sel) {
  const ts = await tabs();
  return ts.find(t => t.id.startsWith(sel)) || ts.find(t => t.url.includes(sel)) || ts.find(t => t.title.includes(sel));
}
function session(wsUrl) {
  const ws = new WebSocket(wsUrl);
  let id = 0; const pending = new Map();
  ws.onmessage = ev => { const m = JSON.parse(ev.data); if (m.id && pending.has(m.id)) { pending.get(m.id)(m); pending.delete(m.id); } };
  const ready = new Promise(r => ws.onopen = r);
  const send = async (method, params = {}) => { await ready; const i = ++id; ws.send(JSON.stringify({ id: i, method, params })); return new Promise(r => pending.set(i, r)); };
  return { send, close: () => ws.close() };
}

if (cmd === 'tabs') {
  for (const t of await tabs()) console.log(t.id.slice(0, 8), t.url.slice(0, 120), '|', t.title.slice(0, 60));
} else if (cmd === 'open') {
  const r = await fetch(`${BASE}/json/new?${encodeURI(a1)}`, { method: 'PUT' });
  const t = await r.json(); console.log(t.id.slice(0, 8), t.url);
} else if (cmd === 'eval' || cmd === 'shot' || cmd === 'key' || cmd === 'activate' || cmd === 'close' || cmd === 'click') {
  const t = await pick(a1); if (!t) { console.error('no tab', a1); process.exit(1); }
  if (cmd === 'activate') { await fetch(`${BASE}/json/activate/${t.id}`); process.exit(0); }
  if (cmd === 'close') { await fetch(`${BASE}/json/close/${t.id}`); process.exit(0); }
  const s = session(t.webSocketDebuggerUrl);
  if (cmd === 'eval') {
    const expr = existsSync(a2) ? readFileSync(a2, 'utf8') : a2;
    const r = await s.send('Runtime.evaluate', { expression: expr, awaitPromise: true, returnByValue: true, userGesture: true });
    const v = r.result?.result; console.log(r.result?.exceptionDetails ? 'EXC ' + JSON.stringify(r.result.exceptionDetails).slice(0, 800) : (typeof v?.value === 'string' ? v.value : JSON.stringify(v?.value ?? v)));
  } else if (cmd === 'shot') {
    const r = await s.send('Page.captureScreenshot', { format: 'png' });
    writeFileSync(a2, Buffer.from(r.result.data, 'base64')); console.log('saved', a2);
  } else if (cmd === 'click') {
    const [x, y] = a2.split(',').map(Number);
    for (const type of ['mousePressed', 'mouseReleased'])
      await s.send('Input.dispatchMouseEvent', { type, x, y, button: 'left', clickCount: 1 });
  } else if (cmd === 'key') {
    await s.send('Input.insertText', { text: a2 });
  }
  s.close();
}
