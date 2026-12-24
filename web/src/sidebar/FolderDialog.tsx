import { useEffect, useState } from "react";
import { Archive, Trash2 } from "lucide-react";
import { Dialog, DialogContent, DialogTitle } from "../components/ui/dialog";
import { Button } from "../components/ui/button";
import { api } from "../lib/api";
import { useI18n, type StringKey } from "../i18n";
import type { FolderOp } from "./Sidebar";

export type FolderTarget = { path: string; name: string; op: FolderOp };

type Skip = { id: string; title: string; reason: string };
// What archiving or deleting a folder's sessions does (archive.go).
type Result = {
  codex: number;
  // Of those, codex exec runs (listed under Other).
  automated: number;
  claude: number;
  agy?: number;
  opencode?: number;
  dsh?: number;
  skipped: Skip[];
  failed: Skip[];
};

// Confirms archiving or deleting every session in a project folder and its
// folders: it shows what will happen first (a dry run), then what did.
export function FolderDialog({
  target,
  onClose,
  onDone,
}: {
  target: FolderTarget;
  onClose: () => void;
  onDone: () => void;
}) {
  const { t, uiLanguage } = useI18n();
  const { path, name, op } = target;
  const [plan, setPlan] = useState<Result | null>(null);
  const [done, setDone] = useState<Result | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  useEffect(() => {
    let live = true;
    api<Result>("folders/sessions", "POST", { path, op, dryRun: true })
      .then((r) => live && setPlan(r))
      .catch((e) => live && setError(String(e?.message ?? e)));
    return () => {
      live = false;
    };
  }, [path, op]);
  const run = async () => {
    setBusy(true);
    setError("");
    try {
      setDone(await api<Result>("folders/sessions", "POST", { path, op }));
      onDone();
    } catch (e) {
      setError(String((e as Error)?.message ?? e));
    } finally {
      setBusy(false);
    }
  };
  // "3 Codex sessions" / "3 个 Codex 会话"
  const count = (n: number, unit: StringKey) => {
    const s = `${n.toLocaleString()} ${t(unit)}`;
    return uiLanguage === "en" && n !== 1 ? s + "s" : s;
  };
  const del = op === "delete";
  const verb = del ? t("folder.delete") : t("folder.archive");
  const nothing =
    plan &&
    plan.codex === 0 &&
    plan.claude === 0 &&
    (plan.agy ?? 0) === 0 &&
    (plan.opencode ?? 0) === 0 &&
    (plan.dsh ?? 0) === 0;
  return (
    <Dialog
      open
      onOpenChange={(open) => {
        if (!open && !busy) onClose();
      }}
    >
      <DialogContent className="modal modal-content confirm-dialog">
        <DialogTitle asChild>
          <h2>{t(del ? "folder.titleDelete" : "folder.titleArchive", { name })}</h2>
        </DialogTitle>
        <p className="subtle" title={path}>
          {t("folder.scope", { path })}
        </p>
        {!plan && !error && <p>{t("folder.counting")}</p>}
        {plan && !done && (
          <>
            {nothing ? (
              <p>{t(del ? "folder.nothingDelete" : "folder.nothingArchive")}</p>
            ) : (
              <ul className="folder-plan">
                {plan.codex > 0 && (
                  <li>
                    {t(del ? "folder.codexDelete" : "folder.codexArchive", {
                      count: count(plan.codex, "unit.codex"),
                      auto:
                        plan.automated > 0
                          ? t("folder.automated", {
                              n: plan.automated.toLocaleString(),
                            })
                          : "",
                    })}
                  </li>
                )}
                {(plan.agy ?? 0) > 0 && (
                  <li>{t("folder.agy", { count: count(plan.agy!, "unit.agy") })}</li>
                )}
                {(plan.opencode ?? 0) > 0 && (
                  <li>
                    {t(del ? "folder.opencodeDelete" : "folder.opencodeArchive", {
                      count: count(plan.opencode!, "unit.opencode"),
                    })}
                  </li>
                )}
                {(plan.dsh ?? 0) > 0 && (
                  <li>
                    {t(del ? "folder.dshDelete" : "folder.dshArchive", {
                      count: count(plan.dsh!, "unit.dsh"),
                    })}
                  </li>
                )}
                {(plan.dsh ?? 0) > 0 && (
                  <li>
                    {count(plan.dsh!, "DSH session")} will be deleted from
                    DeepSeek Harness. This cannot be undone.
                  </li>
                )}
                {plan.claude > 0 && (
                  <li>
                    {t("folder.claude", {
                      count: count(plan.claude, "unit.claude"),
                    })}
                  </li>
                )}
              </ul>
            )}
            {plan.skipped.length > 0 && (
              <p className="subtle">
                {t("folder.skipped", {
                  count: count(plan.skipped.length, "unit.session"),
                })}
              </p>
            )}
          </>
        )}
        {done && (
          <>
            <p>
              {done.codex > 0 &&
                t(del ? "folder.doneDeleted" : "folder.doneArchived", {
                  count: count(done.codex, "unit.codex"),
                  auto:
                    done.automated > 0
                      ? t("folder.doneAutomated", {
                          n: done.automated.toLocaleString(),
                        })
                      : "",
                })}
              {(done.agy ?? 0) > 0 &&
                t("folder.doneAgy", { count: count(done.agy!, "unit.agy") })}
              {(done.opencode ?? 0) > 0 &&
                t("folder.doneOpenCode", {
                  count: count(done.opencode!, "unit.opencode"),
                })}
              {(done.dsh ?? 0) > 0 &&
                t("folder.doneDsh", { count: count(done.dsh!, "unit.dsh") })}
              {done.claude > 0 &&
                t("folder.doneHid", { count: count(done.claude, "unit.session") })}
              {done.skipped.length > 0 &&
                t("folder.doneSkipped", {
                  count: count(done.skipped.length, "unit.session"),
                })}
              {done.codex +
                (done.agy ?? 0) +
                (done.opencode ?? 0) +
                (done.dsh ?? 0) +
                done.claude +
                done.skipped.length ===
                0 && t("folder.nothingChanged")}
            </p>
            {done.failed.length > 0 && (
              <>
                <p className="error-text">
                  {t(del ? "folder.failedDelete" : "folder.failedArchive", {
                    count: count(done.failed.length, "unit.session"),
                  })}
                </p>
                <ul className="folder-plan">
                  {done.failed.slice(0, 10).map((f) => (
                    <li key={f.id}>
                      {f.title || f.id}: {f.reason}
                    </li>
                  ))}
                  {done.failed.length > 10 && (
                    <li>{t("folder.more", { n: done.failed.length - 10 })}</li>
                  )}
                </ul>
              </>
            )}
          </>
        )}
        {error && <p className="error-text">{error}</p>}
        <div className="confirm-actions">
          {done ? (
            <Button onClick={onClose}>{t("common.close")}</Button>
          ) : (
            <>
              <Button variant="ghost" disabled={busy} onClick={onClose}>
                {t("common.cancel")}
              </Button>
              <Button
                className={del ? "danger-button" : undefined}
                disabled={busy || !plan || !!nothing}
                onClick={() => void run()}
              >
                {del ? <Trash2 size={14} /> : <Archive size={14} />}
                {busy
                  ? t(del ? "folder.deleting" : "folder.archiving")
                  : verb}
              </Button>
            </>
          )}
        </div>
      </DialogContent>
    </Dialog>
  );
}
