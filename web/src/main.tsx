import { createRoot } from "react-dom/client";
import { LanguageProvider } from "./i18n";
import { ThemeProvider } from "./theme";
import App from "./App";
import "./style.css";
import "./themes.css";
createRoot(document.getElementById("root")!).render(
  <ThemeProvider>
    <LanguageProvider>
      <App />
    </LanguageProvider>
  </ThemeProvider>,
);