// Switches the page's language and reads the text it draws, which is the only
// proof that the i18n table is wired to the UI and not just sitting in a file.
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

  // Set the stored language to each and reload, then read what the sidebar
  // says. The page reads the choice on boot (i18n/language.ts loadLanguage).
  for (const lang of ['en', 'zh-Hans']) {
    await evaluate(page.webSocketDebuggerUrl, `localStorage.setItem('workbench-language', '${lang}'); location.reload(); 'ok'`);
    await new Promise((r) => setTimeout(r, 3500));
    const again = (await getTargets()).find((t) => t.type === 'page');
    const out = await evaluate(again.webSocketDebuggerUrl, `JSON.stringify({
      lang: document.documentElement.lang,
      text: (document.body.innerText || '').replace(/\\s+/g, ' ').slice(0, 220)
    })`);
    console.log(`--- ${lang} ---`);
    console.log(out.result.value);
  }
})();