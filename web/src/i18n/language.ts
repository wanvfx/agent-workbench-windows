// What a language is, and where its strings live (web/src/i18n/<code>.json).
//
// One file per language, flat keys, English in en.json as the reference: a
// missing key in any other file falls back to English, so a half-translated
// language ships and reads, rather than showing a key. Keys are grouped by the
// screen that owns them (`app.`, `composer.`, `approval.`), because a string's
// owner is the thing a translator needs to know to get its tone right.

export type Language = "en" | "zh-Hans";

export const LANGUAGES: { code: Language; name: string; native: string }[] = [
  { code: "en", name: "English", native: "English" },
  { code: "zh-Hans", name: "Simplified Chinese", native: "简体中文" },
];

// A flat map of key to text. `{name}` placeholders are filled by t().
export type Messages = Record<string, string>;

// What the page picks when the user has not chosen: the browser's own
// language, narrowed to the languages this build ships.
export function languageOf(locale: string): Language {
  const l = (locale || "").toLowerCase();
  // zh-TW/HK/MO are Traditional; this build ships Simplified, and a reader of
  // one reads the other more comfortably than English.
  if (l.startsWith("zh")) return "zh-Hans";
  return "en";
}

// The language the page is read in, remembered where the theme is remembered
// so both survive a reload the same way.
const KEY = "workbench-language";

export function loadLanguage(): Language {
  try {
    const saved = localStorage.getItem(KEY);
    if (saved === "en" || saved === "zh-Hans") return saved;
  } catch {
    // Private mode, or a storage that refuses: the browser's own language.
  }
  return languageOf(navigator.language);
}

export function saveLanguage(lang: Language): void {
  try {
    localStorage.setItem(KEY, lang);
  } catch {
    // Same as loadLanguage: the choice lives for this page only.
  }
}

export function isLanguage(v: string): v is Language {
  return v === "en" || v === "zh-Hans";
}
