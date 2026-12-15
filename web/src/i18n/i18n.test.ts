// The two message tables must carry the same keys: a key in one language and
// not the other is a screen that reads half translated, and the fallback would
// hide it (it shows English, so nothing looks broken). This test is what makes
// the fallback safe to keep.
import { describe, expect, it } from "vitest";
import en from "./en.json";
import zhHans from "./zh-Hans.json";
import { languageOf } from "./language";

// The tables are imported as their literal shape; the tests treat them as
// plain maps, which is also how the translator indexes them.
const asMap = (m: object) => m as Record<string, string>;
const keys = (m: object) => Object.keys(m).sort();

describe("i18n tables", () => {
  it("English and Simplified Chinese have the same keys", () => {
    expect(keys(zhHans)).toEqual(keys(en));
  });

  it("no key is empty in either language", () => {
    for (const [k, v] of Object.entries(asMap(en))) {
      expect(v.trim(), `en.${k}`).not.toBe("");
    }
    for (const [k, v] of Object.entries(asMap(zhHans))) {
      expect(v.trim(), `zh-Hans.${k}`).not.toBe("");
    }
  });

  // A placeholder dropped in translation fills with nothing, or worse, stays
  // as "{reason}"; checking every key of both tables against the other's
  // placeholders catches it before a user sees it.
  it("placeholders match across languages", () => {
    const holes = (s: string) => [...s.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort();
    for (const k of keys(en)) {
      expect(holes(asMap(zhHans)[k] ?? ""), `zh-Hans.${k}`).toEqual(holes(asMap(en)[k]));
    }
  });

  it("keys are grouped by the screen that owns them", () => {
    for (const k of keys(en)) {
      expect(k, `${k} has no owner prefix`).toMatch(/^[a-z]+\.[A-Za-z]/);
    }
  });
});

describe("languageOf", () => {
  it("picks Simplified Chinese for any Chinese, English otherwise", () => {
    expect(languageOf("zh-CN")).toBe("zh-Hans");
    expect(languageOf("zh-Hans-CN")).toBe("zh-Hans");
    expect(languageOf("zh-TW")).toBe("zh-Hans");
    expect(languageOf("en-US")).toBe("en");
    expect(languageOf("fr-FR")).toBe("en");
    expect(languageOf("")).toBe("en");
  });
});
