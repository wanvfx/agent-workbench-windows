// Runs a crashing expression against the page's real data and reports the
// arguments that break it, so a minified stack ("wC at 676:5294") becomes a
// field name.
const http = require('http');

function getTargets() {
  return new Promise((resolve, reject) => {
    http.get('http://127.0.0.1:9222/json/list', (res) => {
      let body = '';
      res.on('data', (c) => (body += c));
      res.on('end', () => resolve(JSON.parse(body)));
    }).on('error', reject);
  });
}

function evaluate(wsUrl, expression) {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(wsUrl);
    const timer = setTimeout(() => reject(new Error('timeout')), 25000);
    ws.onopen = () => {
      ws.onmessage = (e) => {
        const m = JSON.parse(e.data);
        if (m.id === 1) {
          clearTimeout(timer);
          ws.close();
          resolve(m.result);
        }
      };
      ws.send(JSON.stringify({
        id: 1,
        method: 'Runtime.evaluate',
        params: { expression, returnByValue: true, awaitPromise: true },
      }));
    };
    ws.onerror = (e) => { clearTimeout(timer); reject(e); };
  });
}

(async () => {
  const targets = await getTargets();
  const page = targets.find((t) => t.type === 'page');
  if (!page) { console.log('NO PAGE'); process.exit(1); }
  // Walk every session through the two functions the sidebar calls, and count
  // which field each one needs; the first non-string is the culprit.
  const expr = `(async () => {
    const rows = await fetch('/api/sessions').then(r => r.json());
    const problems = [];
    for (const s of rows) {
      for (const f of ['id','agent','cwd','workspace','title','nativeId','status','updated','origin']) {
        const v = s[f];
        const t = typeof v;
        if (v !== undefined && v !== null && t !== 'string') {
          problems.push({ id: s.id, field: f, type: t, value: JSON.stringify(v).slice(0,80) });
        }
      }
      for (const f of ['related','labels','pins']) {
        const v = s[f];
        if (v !== undefined && !Array.isArray(v)) {
          problems.push({ id: s.id, field: f, type: Array.isArray(v)?'array':typeof v, value: JSON.stringify(v).slice(0,80) });
        }
      }
    }
    return JSON.stringify({ total: rows.length, problems: problems.slice(0, 10), problemCount: problems.length });
  })()`;
  const out = await evaluate(page.webSocketDebuggerUrl, expr);
  if (out.exceptionDetails) {
    console.log('EXCEPTION', JSON.stringify(out.exceptionDetails).slice(0, 800));
    process.exit(1);
  }
  console.log(out.result.value);
})();