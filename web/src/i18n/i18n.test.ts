import { describe, expect, it } from "vitest";
import { STRINGS } from "../i18n";

const placeholders = (s: string) =>
  [...s.matchAll(/\{(\w+)\}/g)]
    .map((m) => m[1])
    .sort()
    .join(",");

describe("i18n dictionaries", () => {
  const en = Object.keys(STRINGS.en);
  const zh = Object.keys(STRINGS.zh);

  it("has the same keys in en and zh", () => {
    expect(zh.filter((k) => !en.includes(k))).toEqual([]);
    expect(en.filter((k) => !zh.includes(k))).toEqual([]);
  });

  it("has non-empty values and matching placeholders", () => {
    for (const k of en) {
      const [a, b] = [STRINGS.en[k], STRINGS.zh[k]];
      // A suffix may legitimately be empty in one language only.
      expect(a || b, `empty:${k}`).toBeTruthy();
      if (!a || !b) continue;
      expect(placeholders(b), `placeholders:${k}`).toBe(placeholders(a));
    }
  });
});
