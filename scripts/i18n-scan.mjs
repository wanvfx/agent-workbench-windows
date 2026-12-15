// Lists web/src files that still contain hard-coded English UI text.
// Usage: node scripts/i18n-scan.mjs   (from the repository root)
import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative } from "node:path";

const root = join(process.cwd(), "web", "src");
const files = [];
(function walk(dir) {
  for (const name of readdirSync(dir)) {
    const p = join(dir, name);
    if (statSync(p).isDirectory()) walk(p);
    else if (/\.(tsx|ts)$/.test(name)) files.push(p);
  }
})(root);

const patterns = [
  /(aria-label|title|placeholder|alt|label)="[A-Za-z][^"]{2,}"/g,
  />\s*[A-Z][A-Za-z][^<>{}]{2,}\s*</g,
];
const rows = [];
for (const f of files) {
  const name = relative(root, f).replaceAll("\\", "/");
  if (name.includes(".test.") || name === "i18n.tsx" || name.startsWith("i18n/")) continue;
  const text = readFileSync(f, "utf8");
  let count = 0;
  for (const re of patterns) count += (text.match(re) ?? []).length;
  if (count > 0) rows.push({ name, count, migrated: text.includes("useI18n") });
}
rows.sort((a, b) => b.count - a.count);
for (const r of rows) console.log(`${String(r.count).padStart(3)}  ${r.migrated ? "[has useI18n]" : "             "}  ${r.name}`);
console.log(`\n${rows.length} files with candidate English UI text (${rows.filter((r) => !r.migrated).length} not yet using useI18n)`);
