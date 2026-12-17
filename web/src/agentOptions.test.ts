import { describe, expect, it } from "vitest";
import {
  defaultLabel,
  findModel,
  modelName,
  optionName,
  resolveOption,
} from "./agentOptions";
import type { Translate } from "./transcript/liveI18n";

const claude = [
  {
    value: "default",
    displayName: "Default (recommended)",
    resolvedModel: "claude-opus-5-5",
  },
  { value: "opus", displayName: "Opus 5.5", resolvedModel: "claude-opus-5-5" },
  {
    value: "sonnet",
    displayName: "Sonnet 5.5",
    resolvedModel: "claude-sonnet-5-5",
  },
];
const codex = [
  { model: "gpt-a", displayName: "GPT-A" },
  { model: "gpt-b", displayName: "GPT-B", isDefault: true },
];

describe("resolveOption", () => {
  it("prefers the override, then live values, then defaults", () => {
    const defaults = { effort: "low", speed: "default" };
    const live = { effort: "high" };
    expect(resolveOption("effort", { effort: "max" }, live, defaults)).toBe(
      "max",
    );
    expect(resolveOption("effort", { effort: "" }, live, defaults)).toBe(
      "high",
    );
    expect(resolveOption("speed", {}, live, defaults)).toBe("default");
    expect(resolveOption("mode", {}, live, defaults)).toBe("");
    expect(resolveOption("mode", undefined, undefined)).toBe("");
  });
});

describe("models", () => {
  it("matches Claude's resolved name to the named entry, not the alias", () => {
    expect(findModel(claude, "claude-opus-5-5")?.value).toBe("opus");
    expect(findModel(claude, "sonnet")?.value).toBe("sonnet");
    expect(findModel(codex, "")?.model).toBe("gpt-b");
    expect(findModel(codex, "unknown")).toBeUndefined();
  });
  it("names the default alias after what it resolves to", () => {
    expect(modelName(claude, "default")).toBe("Opus 5.5");
    expect(modelName(claude, "claude-opus-5-5")).toBe("Opus 5.5");
    expect(modelName(codex, "gpt-a")).toBe("GPT-A");
    expect(modelName(codex, "gpt-z")).toBe("gpt-z");
  });
});

describe("optionName", () => {
  it("uses short names, then option labels, then the raw value", () => {
    expect(optionName("permissions", ":workspace")).toBe("Workspace");
    expect(optionName("permissions", "manual")).toBe("Ask");
    expect(optionName("speed", "default")).toBe("Standard");
    expect(optionName("speed", "priority")).toBe("Fast");
    expect(
      optionName("mode", "default", [{ value: "default", label: "Execute" }]),
    ).toBe("Execute");
    expect(optionName("effort", "low")).toBe("low");
    expect(optionName("effort", "")).toBe("");
  });
  it("labels the clearing entry with the value it falls back to", () => {
    expect(defaultLabel("low")).toBe("Default (low)");
    expect(defaultLabel("")).toBe("Default");
    expect(defaultLabel("Default")).toBe("Default");
  });
});

// A translate that answers from a table, so a test says what each value reads
// as in a language without loading the whole dictionary.
const table = (dict: Record<string, string>): Translate =>
  ((key: string) => dict[key] ?? key) as Translate;

const zh = table({
  "options.mode.build": "构建",
  "options.permissions.plan": "计划",
  "options.permissions.askAll": "每次询问",
  "options.permissions.allowAll": "全部允许",
  "options.permissions.denyAll": "全部拒绝",
  "options.model.free": "免费",
});

const en = table({
  "options.mode.build": "Build",
  "options.permissions.plan": "Plan",
  "options.permissions.askAll": "Ask every time",
  "options.permissions.allowAll": "Allow all",
  "options.permissions.denyAll": "Deny all",
  "options.model.free": "Free",
});

// OpenCode names its own values; each one still reads in the page's language.
describe("OpenCode's mode, permission and model names", () => {
  it("names its session modes in the page's language", () => {
    expect(optionName("mode", "build", [], zh)).toBe("构建");
    expect(optionName("mode", "build", [], en)).toBe("Build");
    expect(optionName("mode", "plan", [], zh)).toBe("计划");
    expect(optionName("mode", "plan", [], en)).toBe("Plan");
  });

  it("names its permissions in the page's language", () => {
    expect(optionName("permissions", "ask", [], zh)).toBe("每次询问");
    expect(optionName("permissions", "allow", [], zh)).toBe("全部允许");
    expect(optionName("permissions", "deny", [], zh)).toBe("全部拒绝");
    expect(optionName("permissions", "ask", [], en)).toBe("Ask every time");
    expect(optionName("permissions", "allow", [], en)).toBe("Allow all");
    expect(optionName("permissions", "deny", [], en)).toBe("Deny all");
  });

  it("translates the tier word in a model name, keeping the model's own", () => {
    const models = [
      {
        value: "opencode/deepseek-v4.1-flash-free",
        displayName: "OpenCode API / DeepSeek V4.1 Flash Free",
      },
      { value: "ollama/qwen2.5:7b", displayName: "Ollama / qwen2.5:7b" },
    ];
    expect(modelName(models, "opencode/deepseek-v4.1-flash-free", zh)).toBe(
      "OpenCode API / DeepSeek V4.1 Flash 免费",
    );
    expect(modelName(models, "opencode/deepseek-v4.1-flash-free", en)).toBe(
      "OpenCode API / DeepSeek V4.1 Flash Free",
    );
    // A name with no tier word comes through untouched in either language.
    expect(modelName(models, "ollama/qwen2.5:7b", zh)).toBe("Ollama / qwen2.5:7b");
  });

  it("falls back to the raw value when nothing names it", () => {
    expect(optionName("permissions", "unknown-mode", [], zh)).toBe("unknown-mode");
  });
});
