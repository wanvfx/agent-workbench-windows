import { describe, expect, it } from "vitest";
import { renderToStaticMarkup } from "react-dom/server";
import { NewSession } from "./NewSession";
import type { Assistant } from "../lib/assistants";
import { emptyPrefs } from "../sidebar/tree";

const render = (
  assistant: Partial<Assistant>,
  installed?: Record<string, boolean>,
) =>
  renderToStaticMarkup(
    <NewSession
      sessions={[]}
      workspaces={[]}
      prefs={emptyPrefs()}
      assistant={
        {
          dir: "cr",
          path: "/a/cr",
          name: "CR",
          sessions: "per-task",
          ...assistant,
        } as Assistant
      }
      installed={installed}
      onCreated={() => {}}
    />,
  );

const option = (html: string, value: string) =>
  html.match(
    new RegExp(
      `<button[^>]*role="option"[^>]*data-agent="${value}"[^>]*>[\\s\\S]*?</button>`,
    ),
  )?.[0] ?? "";

describe("a request to an assistant (docs/usage.md#assistants)", () => {
  it("starts on its default agent and offers the others", () => {
    const html = render({ agent: "codex" });
    expect(option(html, "codex")).toContain('aria-selected="true"');
    expect(option(html, "claude")).toContain('aria-selected="false"');
    expect(option(html, "claude")).not.toContain("disabled");
  });

  it("offers only the agents its author made it for, and installed ones", () => {
    const html = render(
      { agent: "claude", agents: ["claude", "codex"] },
      { claude: true, codex: false, agy: true },
    );
    expect(option(html, "claude")).not.toContain("disabled");
    expect(option(html, "codex")).toContain("disabled");
    expect(option(html, "codex")).toContain("not installed");
    expect(option(html, "agy")).toContain("disabled");
    expect(option(html, "agy")).toContain("not made for it");
  });
});
