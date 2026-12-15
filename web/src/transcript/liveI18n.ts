// Translation for module-level helpers and non-React code (adapters, hooks
// outside a component's render): the language saved by the provider, or the
// language the provider put on <html>; English when there is none (tests and
// static renders), so assertions on the upstream wording keep working.
import { transcriptPart } from "../i18n/parts/transcript";
import { approvalPart } from "../i18n/parts/approval";

export type Translate = (
  key: string,
  vars?: Record<string, string | number>,
) => string;

const fill = (s: string, v?: Record<string, string | number>) =>
  v ? s.replace(/\{(\w+)\}/g, (m, k) => (k in v ? String(v[k]) : m)) : s;

type Lang = "en" | "zh";
const dict: Record<Lang, Record<string, string>> = {
  en: { ...transcriptPart.en, ...approvalPart.en },
  zh: { ...transcriptPart.zh, ...approvalPart.zh },
};

export function currentLanguage(): Lang {
  try {
    const v = localStorage.getItem("workbench-ui-language");
    if (v === "en" || v === "zh") return v;
  } catch {
    // No storage (static render): fall through.
  }
  if (
    typeof document !== "undefined" &&
    /^zh/i.test(document.documentElement.lang)
  )
    return "zh";
  return "en";
}

export function liveT(): Translate {
  const lang = currentLanguage();
  return (k, v) => fill(dict[lang][k] ?? dict.en[k] ?? k, v);
}

export const enT: Translate = (k, v) => fill(dict.en[k] ?? k, v);
