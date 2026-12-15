// Reads the live DOM of the running window through the WebView2 devtools
// protocol, so the check is "what the user sees", not "what the server sent".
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
    const timer = setTimeout(() => reject(new Error('timeout')), 15000);
    ws.onopen = () => {
      const id = 1;
      ws.onmessage = (e) => {
        const m = JSON.parse(e.data);
        if (m.id === id) {
          clearTimeout(timer);
          ws.close();
          resolve(m.result);
        }
      };
      ws.send(JSON.stringify({
        id,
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
  if (!page) {
    console.log('NO PAGE TARGET');
    process.exit(1);
  }
  console.log('target url:', page.url, '| title:', page.title);
  const expr = `JSON.stringify({
    title: document.title,
    url: location.href,
    readyState: document.readyState,
    rootChildren: document.getElementById('root') ? document.getElementById('root').children.length : -1,
    bodyText: (document.body.innerText || '').replace(/\\s+/g, ' ').slice(0, 700),
    buttons: document.querySelectorAll('button').length,
    textareas: document.querySelectorAll('textarea').length,
    links: document.querySelectorAll('a').length,
    visibleRoot: (() => { const r = document.getElementById('root'); if (!r) return false; const b = r.getBoundingClientRect(); return b.width > 100 && b.height > 100; })()
  })`;
  const result = await evaluate(page.webSocketDebuggerUrl, expr);
  if (result.exceptionDetails) {
    console.log('EXCEPTION:', JSON.stringify(result.exceptionDetails).slice(0, 500));
    process.exit(1);
  }
  console.log(result.result.value);
})();
