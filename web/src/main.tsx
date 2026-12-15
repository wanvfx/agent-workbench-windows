import { createRoot } from "react-dom/client";
import { ThemeProvider } from "./theme";
import { I18nProvider } from "./i18n";
import App from "./App";
import "./style.css";
import "./themes.css";
createRoot(document.getElementById("root")!).render(
  <I18nProvider>
    <ThemeProvider>
      <App />
    </ThemeProvider>
  </I18nProvider>,
);
