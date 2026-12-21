import { createRoot } from "react-dom/client";
import { ThemeProvider } from "./theme";
import { I18nProvider } from "./i18n";
import App, { whenAppReady } from "./App";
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

// The desktop shell keeps its own splash window until the page says it is
// ready, and this is what "ready" means: the app has finished connecting and
// the first real screen is on the page, not the connecting card. Reporting any
// earlier shows that card, and the user sees a second loading screen after the
// splash. Two frames after that: the first commit has reached the DOM, the
// second has been painted.
//
// The steps before that are named by App's boot with "stage:" messages, so the
// splash says what the wait is for.
const tellShell = (window as { chrome?: { webview?: { postMessage(m: unknown): void } } })
  .chrome?.webview?.postMessage;
if (tellShell) {
  void whenAppReady().then(() =>
    requestAnimationFrame(() =>
      requestAnimationFrame(() => {
        try {
          tellShell("app-ready");
        } catch {
          // A browser without the shell: nothing to tell.
        }
      }),
    ),
  );
}
