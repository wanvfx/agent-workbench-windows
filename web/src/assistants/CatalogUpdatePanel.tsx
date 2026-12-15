import { useState } from "react";
import { Loader2, RefreshCw } from "lucide-react";
import { api } from "../lib/api";
import {
  assistantsChanged,
  UPDATE_RESULT,
  type Assistant,
  type CatalogUpdate,
} from "../lib/assistants";
import { Button } from "../components/ui/button";
import { useI18n } from "../i18n";
import { assistantsPart } from "../i18n/parts/assistants";
import type { Translate } from "../routines/when";

const fillVars = (s: string, v?: Record<string, string | number>) =>
  v ? s.replace(/\{(\w+)\}/g, (m, k) => (k in v ? String(v[k]) : m)) : s;

// English fallback for mergeRequest called without a translator (tests).
const enT: Translate = (key, vars) =>
  fillVars(
    (assistantsPart.en as unknown as Record<string, string>)[key] ?? key,
    vars,
  );

// An installed assistant's update from its catalog (docs/architecture.md#catalogs): first what
// it would do, file by file (what runs stands out); a conflict is the
// user's to choose, or to merge with Moss; then Update.
export function CatalogUpdatePanel({
  assistant: a,
  onUpdated,
}: {
  assistant: Assistant;
  // Updated: the settings form around it holds the old values.
  onUpdated?: () => void;
}) {
  const { t: tr } = useI18n();
  const [plan, setPlan] = useState<CatalogUpdate | null>(
    a.catalog?.update ?? null,
  );
  const [choices, setChoices] = useState<Record<string, "mine" | "theirs">>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [note, setNote] = useState("");
  const run = async (apply: boolean) => {
    setBusy(true);
    setError("");
    setNote("");
    try {
      const v = await api<CatalogUpdate>(
        `assistants/${encodeURIComponent(a.dir)}/update`,
        "POST",
        // Apply what was shown: the server refuses if the catalog moved on.
        { apply, choices, commit: apply ? plan?.commit : undefined },
      );
      setPlan(v);
      setChoices({});
      if (!v.commit || !v.files?.length)
        setNote(tr("catalog.upToDate"));
      if (v.applied) {
        setNote(
          tr("catalog.updatedTo", { commit: v.commit?.slice(0, 7) ?? "" }),
        );
        setPlan(null);
        assistantsChanged();
        onUpdated?.();
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };
  const [asked, setAsked] = useState<Record<string, boolean>>({});
  const askMoss = async (f: NonNullable<CatalogUpdate["files"]>[number]) => {
    if (asked[f.rel] || !f.theirs) return;
    setAsked({ ...asked, [f.rel]: true });
    try {
      await api("assistants/main/message", "POST", {
        text: mergeRequest(a, f, tr),
      });
      setNote(tr("catalog.askedMossNote"));
    } catch (e) {
      setAsked({ ...asked, [f.rel]: false });
      setError(e instanceof Error ? e.message : String(e));
    }
  };

  if (!a.catalog) return null;
  const files = plan?.commit ? (plan.files ?? []) : [];
  // Files that change here; "same" and "kept" are only said.
  const changing = files.filter(
    (f) => f.result !== "same" && f.result !== "kept",
  );
  const runs = files.filter((f) => f.runs);
  return (
    <div className="catalog-update">
      <div className="catalog-bar">
        <Button
          type="button"
          variant="outline"
          size="sm"
          disabled={busy}
          onClick={() => void run(false)}
        >
          {busy ? (
            <Loader2 size={14} className="spin" />
          ) : (
            <RefreshCw size={14} />
          )}
          {changing.length
            ? tr("catalog.updateAvailable", { n: changing.length })
            : tr("catalog.checkUpdates")}
        </Button>
        {note && <span className="subtle">{note}</span>}
      </div>
      {files.length > 0 && (
        <>
          <p className="subtle">
            {tr("catalog.fromVersion")}
            <code>{plan!.from.slice(0, 7)}</code>
            {tr("catalog.toVersion")}
            <code>{plan!.commit!.slice(0, 7)}</code>
            {tr("catalog.updateKeep")}
          </p>
          {runs.length > 0 && (
            <p className="catalog-warn">
              {tr("catalog.runsWarning", {
                files: runs.map((f) => f.rel).join(", "),
              })}
            </p>
          )}
          <ul className="catalog-plan">
            {files.map((f) => (
              <li key={f.rel}>
                <code>{f.rel}</code>:{" "}
                {UPDATE_RESULT[f.result]
                  ? tr(UPDATE_RESULT[f.result])
                  : f.result}
                {f.runs && (
                  <strong className="catalog-runs">
                    {tr("catalog.runs")}
                  </strong>
                )}
                {f.notes?.map((n) => (
                  <span key={n} className="subtle catalog-note">
                    {" "}
                    {n}
                  </span>
                ))}
                {f.result === "conflict" && (
                  <span className="catalog-choice">
                    <span
                      role="radiogroup"
                      aria-label={tr("catalog.whichVersion", {
                        file: f.rel,
                      })}
                    >
                      {(["mine", "theirs"] as const).map((c) => (
                        <label key={c}>
                          <input
                            type="radio"
                            name={`choice-${f.rel}`}
                            checked={(choices[f.rel] ?? "mine") === c}
                            onChange={() =>
                              setChoices({ ...choices, [f.rel]: c })
                            }
                          />
                          {tr(
                            c === "mine"
                              ? "catalog.keepMine"
                              : "catalog.useCatalog",
                          )}
                        </label>
                      ))}
                    </span>
                    <Button
                      type="button"
                      variant="ghost"
                      size="sm"
                      disabled={!f.theirs || asked[f.rel]}
                      onClick={() => void askMoss(f)}
                    >
                      {tr(
                        asked[f.rel]
                          ? "catalog.askedMossButton"
                          : "catalog.askMossMerge",
                      )}
                    </Button>
                  </span>
                )}
              </li>
            ))}
          </ul>
          <div className="confirm-actions">
            <Button
              type="button"
              size="sm"
              disabled={busy}
              onClick={() => void run(true)}
            >
              {busy && <Loader2 size={14} className="spin" />}
              {tr("catalog.update")}
            </Button>
          </div>
        </>
      )}
      {error && <p className="error-text">{error}</p>}
    </div>
  );
}

// What Moss is asked: the file's name quoted as data (a catalog chooses
// its files' names), and where the two catalog versions are.
export function mergeRequest(
  a: Assistant,
  f: { rel: string; base?: string; theirs?: string },
  t: Translate = enT,
): string {
  const quote = (v: string) =>
    JSON.stringify(v.replace(/[\u0000-\u001f\u007f]/g, " "));
  return [
    t("catalog.merge.intro", { dir: quote(a.dir) }),
    t("catalog.merge.file", { path: quote(a.path + "/" + f.rel) }),
    t("catalog.merge.base", {
      base: f.base ? quote(f.base) : t("catalog.merge.baseNone"),
    }),
    t("catalog.merge.theirs", { theirs: quote(f.theirs ?? "") }),
    t("catalog.merge.tail"),
  ].join("\n");
}
