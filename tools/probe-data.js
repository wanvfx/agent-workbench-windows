// Evaluates a snippet in the running page and prints what it returns, so a
// crash can be traced to the data that caused it instead of guessed from a
// minified stack.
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
    const timer = setTimeout(() => reject(new Error('timeout')), 20000);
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
  // Ask the page for the data the sidebar groups by: the sessions list as the
  // page received it, and which rows lack the fields the grouping needs.
  const expr = `(async () => {
    const r = await fetch('/api/sessions').then(r => r.json());
    const rows = Array.isArray(r) ? r : [];
    const bad = rows.filter(s => typeof (s.workspace || s.cwd) !== 'string');
    return JSON.stringify({
      count: rows.length,
      bad: bad.length,
      sampleBad: bad.slice(0, 3),
      types: [...new Set(rows.map(s => typeof (s.workspace || s.cwd)))],
    });
  })()`;
  const out = await evaluate(page.webSocketDebuggerUrl, expr);
  if (out.exceptionDetails) {
    console.log('EXCEPTION', JSON.stringify(out.exceptionDetails).slice(0, 600));
    process.exit(1);
  }
  console.log(out.result.value);
})();