// Verifies that every literal translation key used in web/src exists in both
// dictionaries, and reports keys defined but never used.
import { readdirSync, readFileSync, statSync } from "node:fs";
import { join } from "node:path";

const root = join(process.cwd(), "web", "src");
const files = [];
(function walk(d) {
  for (const n of readdirSync(d)) {
    const q = join(d, n);
    if (statSync(q).isDirectory()) walk(q);
    else if (/\.(tsx|ts)$/.test(n)) files.push(q);
  }
})(root);

const i18n = readFileSync(join(root, "i18n.tsx"), "utf8");
const keys = new Set();
for (const m of i18n.matchAll(/^\s*"([a-zA-Z0-9_.]+)":/gm)) keys.add(m[1]);
for (const n of readdirSync(join(root, "i18n", "parts"))) {
  const t = readFileSync(join(root, "i18n", "parts", n), "utf8");
  for (const m of t.matchAll(/^\s*"([a-zA-Z0-9_.]+)":/gm)) keys.add(m[1]);
}
console.log(`dictionary keys: ${keys.size}`);

const used = new Set();
const missing = [];
for (const f of files) {
  if (f.endsWith("i18n.tsx") || f.includes("i18n\\parts") || f.includes("i18n/parts")) continue;
  const t = readFileSync(f, "utf8");
  for (const m of t.matchAll(/\b(?:t|tr|liveT)\(\s*"([a-zA-Z0-9_.]+)"/g)) {
    used.add(m[1]);
    if (!keys.has(m[1])) missing.push(`${f}: ${m[1]}`);
  }
}
console.log(`literal keys used: ${used.size}`);
console.log(`missing keys: ${missing.length}`);
for (const m of missing.slice(0, 50)) console.log("  MISSING " + m);
const unused = [...keys].filter((k) => !used.has(k));
console.log(`defined but not used literally: ${unused.length} (may be referenced via key maps)`);
