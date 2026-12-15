import { readdirSync, readFileSync, statSync } from "node:fs";
import { join, relative } from "node:path";
const root = join(process.cwd(), "web", "src");
const files = [];
(function walk(d) {
  for (const n of readdirSync(d)) {
    const q = join(d, n);
    if (statSync(q).isDirectory()) walk(q);
    else if (/\.(tsx|ts)$/.test(n)) files.push(q);
  }
})(root);
const re =
  /(aria-label|title|placeholder|alt|label)="([A-Za-z][^"]{2,})"|>\s*([A-Z][A-Za-z][^<>{}]{2,})\s*</g;
for (const f of files) {
  if (/\.test\.|i18n/.test(f)) continue;
  const t = readFileSync(f, "utf8");
  let m;
  const hits = [];
  while ((m = re.exec(t))) hits.push(m[0].trim().slice(0, 100));
  if (hits.length) console.log(relative(root, f) + "\n  " + hits.join("\n  "));
}
