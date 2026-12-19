import { createRoot } from "react-dom/client";
import { ThemeProvider } from "./theme";
import { I18nProvider } from "./i18n";
import App from "./App";
import "./style.css";
import "./themes.css";

const host = document.getElementById("root")!;
createRoot(host).render(
  <I18nProvider>
    <ThemeProvider>
      <App />
    </ThemeProvider>
  </I18nProvider>,
);

// The desktop shell keeps its native splash until the page reports it painted,
// so the WebView2 surface never flashes white over the splash. Two frames: the
// first commit has reached the DOM, the second has been painted by the
// compositor, which is when the shell may show the control.
const tellShell = (window as { chrome?: { webview?: { postMessage(m: unknown): void } } })
  .chrome?.webview?.postMessage;
if (tellShell) {
  requestAnimationFrame(() =>
    requestAnimationFrame(() => {
      try {
        tellShell("app-ready");
      } catch {
        // A browser without the shell: nothing to tell.
      }
    }),
  );
}
