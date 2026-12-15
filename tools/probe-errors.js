// Collects the page's console errors and failed requests, which is what a
// blank window hides from a screenshot: the server answered 200 and the page
// still drew nothing because a script threw on load.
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

function collect(wsUrl, ms) {
  return new Promise((resolve, reject) => {
    const ws = new WebSocket(wsUrl);
    const out = { console: [], exceptions: [], requests: [] };
    const timer = setTimeout(() => {
      ws.close();
      resolve(out);
    }, ms);
    ws.onopen = () => {
      ws.send(JSON.stringify({ id: 1, method: 'Runtime.enable' }));
      ws.send(JSON.stringify({ id: 2, method: 'Log.enable' }));
      ws.send(JSON.stringify({ id: 3, method: 'Network.enable' }));
      // Reload, so the whole load path is observed from the start.
      ws.send(JSON.stringify({ id: 4, method: 'Page.enable' }));
      ws.send(JSON.stringify({ id: 5, method: 'Page.reload', params: { ignoreCache: true } }));
    };
    ws.onmessage = (e) => {
      const m = JSON.parse(e.data);
      if (m.method === 'Runtime.consoleAPICalled') {
        out.console.push({
          type: m.params.type,
          text: (m.params.args || []).map((a) => a.value ?? a.description ?? a.type).join(' ').slice(0, 400),
        });
      }
      if (m.method === 'Runtime.exceptionThrown') {
        const d = m.params.exceptionDetails;
        out.exceptions.push({
          text: (d.text || '') + ' ' + (d.exception?.description || ''),
          url: d.url,
          line: d.lineNumber,
        });
      }
      if (m.method === 'Log.entryAdded') {
        const en = m.params.entry;
        if (en.level === 'error' || en.level === 'warning') {
          out.console.push({ type: 'log:' + en.level, text: (en.text || '').slice(0, 400) });
        }
      }
      if (m.method === 'Network.responseReceived') {
        const r = m.params.response;
        if (r.status >= 400) out.requests.push({ status: r.status, url: r.url });
      }
      if (m.method === 'Network.loadingFailed') {
        out.requests.push({ failed: m.params.errorText, type: m.params.type });
      }
    };
    ws.onerror = (e) => { clearTimeout(timer); reject(e); };
  });
}

(async () => {
  const targets = await getTargets();
  const page = targets.find((t) => t.type === 'page');
  if (!page) { console.log('NO PAGE TARGET'); process.exit(1); }
  const out = await collect(page.webSocketDebuggerUrl, 8000);
  console.log('=== exceptions ===');
  out.exceptions.forEach((e) => console.log(JSON.stringify(e)));
  console.log('=== console (error/warn) ===');
  out.console.filter((c) => c.type !== 'log').forEach((c) => console.log(`[${c.type}] ${c.text}`));
  console.log('=== failed requests ===');
  out.requests.forEach((r) => console.log(JSON.stringify(r)));
})();
