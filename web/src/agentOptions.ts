import { liveT, type Translate } from "./transcript/liveI18n";

export type Options = {
  model?: string;
  effort?: string;
  speed?: string;
  mode?: string;
  permissions?: string;
};
// The settings a new session starts with that an assistant can keep as its
// own (docs/architecture.md#files-and-settings); speed stays per session.
export const OPTION_KEYS = ["model", "effort", "mode", "permissions"] as const;
export type OptionItem = { value: string; label: string; disabled?: boolean };
export type ModelRef = {
  value?: string;
  model?: string;
  id?: string;
  resolvedModel?: string;
  isDefault?: boolean;
  displayName: string;
};

// The value a setting resolves to: the first layer that has one, in the order
// given (override, then live engine, then the CLI's configured default).
export function resolveOption(
  key: keyof Options,
  ...layers: (Options | undefined)[]
): string {
  for (const layer of layers) {
    const v = layer?.[key];
    if (v) return v;
  }
  return "";
}

export const modelValue = (m: ModelRef) => m.value ?? m.model ?? m.id ?? "";

// The catalog entry for a model id or a resolved model name. Claude reports
// the resolved name (claude-opus-5-5), which both "default" and "opus" map
// to; prefer the named entry over the alias.
export function findModel<M extends ModelRef>(
  models: M[] | undefined,
  id: string,
): M | undefined {
  if (!models?.length) return undefined;
  if (!id) return models.find((m) => m.isDefault) ?? models[0];
  return (
    models.find((m) => modelValue(m) === id) ??
    models.find((m) => m.resolvedModel === id && modelValue(m) !== "default") ??
    models.find((m) => m.resolvedModel === id)
  );
}

// Short display name for a model; the "Default" alias shows what it resolves to.
export function modelName(
  models: ModelRef[] | undefined,
  id: string,
  tr: Translate = liveT(),
): string {
  const m = findModel(models, id);
  if (!m) return id;
  const name = m.displayName.replace(/\s*\(recommended\)/i, "");
  if (/^default$/i.test(name) && m.resolvedModel) {
    const named = models?.find(
      (o) => o !== m && o.resolvedModel === m.resolvedModel,
    );
    if (named) return modelLabel(named.displayName, tr);
  }
  return modelLabel(name, tr);
}

// A model's name is mostly its own: the vendor and the model keep the words
// their maker gave them. Only the word that says what kind of offering it is
// (a free tier) is translated, so the line still reads in the page's language.
function modelLabel(name: string, tr: Translate): string {
  const free = tr("options.model.free");
  if (!free || free === "options.model.free") return name;
  return name.replace(/\bFree\b/g, free);
}

const NAMES: Partial<Record<keyof Options, Record<string, string>>> = {
  mode: {
    "accept-edits": "options.permissions.acceptEdits",
    auto: "options.permissions.auto",
    plan: "options.permissions.plan",
    // OpenCode's Session Mode: build (act) and plan (outline first).
    build: "options.mode.build",
  },
  permissions: {
    ":read-only": "options.permissions.readOnly",
    ":workspace": "options.permissions.workspace",
    "auto-review": "options.permissions.autoReview",
    ":danger-full-access": "options.permissions.fullAccess",
    "full-access": "options.permissions.fullAccess",
    manual: "options.permissions.ask",
    default: "options.permissions.ask",
    acceptEdits: "options.permissions.acceptEdits",
    "accept-edits": "options.permissions.acceptEdits",
    auto: "options.permissions.auto",
    dontAsk: "options.permissions.dontAsk",
    bypassPermissions: "options.permissions.bypass",
    plan: "options.permissions.plan",
    "read-only": "options.permissions.readOnly",
    "workspace-write": "options.permissions.workspace",
    "danger-full-access": "options.permissions.fullAccess",
    // OpenCode's permission: one action for every tool.
    ask: "options.permissions.askAll",
    allow: "options.permissions.allowAll",
    deny: "options.permissions.denyAll",
  },
  speed: {
    default: "options.speed.standard",
    standard: "options.speed.standard",
    priority: "options.speed.fast",
    fast: "options.speed.fast",
  },
};

// Display name for a setting value: a known short name, then the option's own
// label, then the raw value.
export function optionName(
  key: keyof Options,
  value: string,
  items: OptionItem[] = [],
  tr: Translate = liveT(),
): string {
  if (!value) return "";
  const nameKey = NAMES[key]?.[value];
  return (
    (nameKey ? tr(nameKey) : undefined) ??
    items.find((i) => i.value === value)?.label ??
    value
  );
}

// Text for the dropdown entry that clears the override.
export const defaultLabel = (name: string, tr: Translate = liveT()) =>
  name && !/^default$/i.test(name)
    ? tr("options.defaultWith", { name })
    : tr("options.default");
