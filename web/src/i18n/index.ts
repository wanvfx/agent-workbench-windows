// The translator the page reads its text through.
//
// t("composer.send") looks the key up in the active language, falls back to
// English when that language has not translated it yet, and falls back to the
// key itself when even English lacks it (which makes a missing key visible in
// the UI instead of blank, and easy to grep for).
//
// `{count}` style placeholders are filled from the second argument:
// t("x", {count: 3}). A placeholder with no value is left as written, so a
// translator who drops one does not get "undefined" on screen.
//
// The active language is a context, not a prop: the sidebar, the composer and
// the approval cards all draw text, and threading a language through every
// component's props would touch every signature to change one word. A
// component that draws text calls useT() and gets the current translator.
import {
  createContext,
  createElement,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from "react";
import en from "./en.json";
import zhHans from "./zh-Hans.json";
import {
  isLanguage,
  loadLanguage,
  saveLanguage,
  type Language,
  type Messages,
} from "./language";

const TABLES: Record<Language, Messages> = {
  en: en as Messages,
  "zh-Hans": zhHans as Messages,
};

export type Translate = (
  key: string,
  vars?: Record<string, string | number>,
) => string;

function make(lang: Language): Translate {
  const table = TABLES[lang] ?? TABLES.en;
  return (key, vars) => {
    let text = table[key] ?? TABLES.en[key] ?? key;
    if (vars) {
      for (const [k, v] of Object.entries(vars)) {
        text = text.replaceAll(`{${k}}`, String(v));
      }
    }
    return text;
  };
}

type LanguageState = {
  language: Language;
  setLanguage: (l: Language) => void;
  t: Translate;
};

const DEFAULT: LanguageState = {
  language: "en",
  setLanguage: () => {},
  t: make("en"),
};

const LanguageContext = createContext<LanguageState>(DEFAULT);

// LanguageProvider owns the choice: it reads the remembered one, writes it
// back on a change, and keeps <html lang> in step for a screen reader and the
// browser's own hyphenation.
export function LanguageProvider({ children }: { children: ReactNode }) {
  const [language, set] = useState<Language>(() => loadLanguage());
  const setLanguage = useCallback((l: Language) => {
    if (!isLanguage(l)) return;
    saveLanguage(l);
    set(l);
  }, []);
  useEffect(() => {
    document.documentElement.lang = language === "zh-Hans" ? "zh-Hans" : "en";
  }, [language]);
  const value = useMemo<LanguageState>(
    () => ({ language, setLanguage, t: make(language) }),
    [language, setLanguage],
  );
  return createElement(LanguageContext.Provider, { value }, children);
}

// useT is the translator for the active language. A component that draws text
// calls this once and keeps the result.
export function useT(): Translate {
  return useContext(LanguageContext).t;
}

// useLanguage reads and changes the choice (Settings → General).
export function useLanguage(): {
  language: Language;
  setLanguage: (l: Language) => void;
} {
  const { language, setLanguage } = useContext(LanguageContext);
  return { language, setLanguage };
}

// For code outside React (a message built in a callback): the language the
// page was last told to use.
let active: Language = "en";
export function rememberLanguage(lang: Language): void {
  active = lang;
}
export function tNow(key: string, vars?: Record<string, string | number>): string {
  return make(active)(key, vars);
}