// 扫描已跟踪文件中的敏感信息：token、密钥、本机路径、私人数据。
import { readFileSync } from "node:fs";
import { execFileSync } from "node:child_process";

const root = "F:\\agent-workbench-windows";
const files = execFileSync("git", ["ls-files"], { cwd: root, encoding: "utf8", maxBuffer: 32 * 1024 * 1024 })
  .split(/\r?\n/).filter(Boolean);

const patterns = [
  { name: "GitHub token", re: /\bgh[pousr]_[A-Za-z0-9]{20,}/ },
  { name: "GitHub OAuth", re: /\bgho_[A-Za-z0-9]{20,}/ },
  { name: "AWS key", re: /\bAKIA[0-9A-Z]{16}\b/ },
  { name: "private key", re: /-----BEGIN (RSA |EC |OPENSSH )?PRIVATE KEY-----/ },
  { name: "OpenAI key", re: /\bsk-[A-Za-z0-9]{20,}/ },
  { name: "DeepSeek/other sk-", re: /\bsk-[A-Za-z0-9]{8,}/ },
  { name: "本机用户名路径", re: /C:\\\\?Users\\\\?Administrator/i },
  { name: "本机仓库路径", re: /F:\\\\?agent-workbench-windows/i },
  { name: "email", re: /[a-zA-Z0-9._%+-]+@(?!example\.(com|org)|github\.com|users\.noreply\.github\.com)[a-zA-Z0-9.-]+\.[a-z]{2,}/i },
  { name: "硬编码密码", re: /(password|passwd|pwd)\s*[:=]\s*["'][^"']{4,}["']/i },
  { name: "硬编码 secret", re: /(secret|apikey|api_key|access_key)\s*[:=]\s*["'][^"']{6,}["']/i },
  { name: "Bearer token", re: /Bearer\s+[A-Za-z0-9._-]{20,}/ },
];

const hits = [];
const skip = new Set(["node_modules", ".git", "dist"]);
for (const f of files) {
  if (f.startsWith("node_modules/") || f.includes("/node_modules/") || f.endsWith(".png") || f.endsWith(".ico") || f.endsWith(".jpg") || f.endsWith(".exe") || f.endsWith(".dll")) continue;
  let text;
  try { text = readFileSync(root + "\\" + f, "utf8"); } catch { continue; }
  for (const p of patterns) {
    const m = text.match(p.re);
    if (m) hits.push({ file: f, kind: p.name, sample: m[0].slice(0, 60) });
  }
}
console.log(`checked ${files.length} tracked files, hits: ${hits.length}`);
for (const h of hits.slice(0, 60)) console.log(`  [${h.kind}] ${h.file} :: ${h.sample}`);
