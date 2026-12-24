import { useEffect, useRef, useState } from "react";
import { api } from "../lib/api";
import { randomUUID } from "../lib/uuid";
import { bankedResets, resetUsable, type ResetCredit } from "../lib/resets";
import { Dialog, DialogContent, DialogTitle } from "./ui/dialog";
import { Button } from "./ui/button";
import { useI18n } from "../i18n";

type Attempt = { accountId: string; creditId?: string; idempotencyKey: string };
export function BankedResets({
  agent,
  usage,
  onRefresh,
}: {
  agent: string;
  usage?: Record<string, any>;
  onRefresh: () => void;
}) {
  const { t: tr } = useI18n();
  const [choice, setChoice] = useState<{ credit?: ResetCredit } | null>(null);
  const [busy, setBusy] = useState(false);
  const working = useRef(false);
  const [message, setMessage] = useState("");
  const [uncertain, setUncertain] = useState(false);
  const { count, credits, partial } = bankedResets(usage);
  const accountId = typeof usage?.accountId === "string" ? usage.accountId : "";
  const storageKey = "workbench:reset-attempt:" + accountId;
  useEffect(() => {
    try {
      const pending = !!sessionStorage.getItem(storageKey);
      setUncertain(pending);
      if (pending)
        setMessage(tr("app.banked.unresolved"));
    } catch {}
  }, [storageKey]);
  const consume = async () => {
    if (working.current || !accountId) return;
    working.current = true;
    setBusy(true);
    setMessage("");
    try {
      const saved = sessionStorage.getItem(storageKey);
      const attempt: Attempt = saved
        ? JSON.parse(saved)
        : {
            accountId,
            creditId: choice?.credit?.id,
            idempotencyKey: randomUUID(),
          };
      if (attempt.accountId !== accountId)
        throw Error(tr("app.banked.accountChanged"));
      sessionStorage.setItem(storageKey, JSON.stringify(attempt));
      const result = await api<{
        outcome: string;
        usageError?: string;
        message?: string;
      }>("agents/codex/usage/reset", "POST", attempt);
      if (result.outcome === "notAttempted") {
        sessionStorage.removeItem(storageKey);
        setUncertain(false);
        setChoice(null);
        setMessage(
          tr("app.banked.noResetUsed", { message: result.message ?? "" }),
        );
        onRefresh();
        return;
      }
      if (result.outcome === "uncertain")
        throw Error(result.message || tr("app.banked.unknownResult"));
      const messages: Record<string, string> = {
        reset: "app.banked.success",
        alreadyRedeemed: "app.banked.alreadyRedeemed",
        nothingToReset: "app.banked.nothingToReset",
        noCredit: "app.banked.noCredit",
      };
      if (!messages[result.outcome])
        throw Error(tr("app.banked.unknownOutcome"));
      sessionStorage.removeItem(storageKey);
      setUncertain(false);
      setChoice(null);
      setMessage(
        tr(messages[result.outcome]) +
          (result.usageError ? " " + result.usageError : ""),
      );
      window.dispatchEvent(
        new CustomEvent("workbench:usage", { detail: { agent } }),
      );
      onRefresh();
    } catch (e) {
      setChoice(null);
      setUncertain(true);
      setMessage(
        (e instanceof Error ? e.message : String(e)) +
          " " +
          tr("app.banked.outcomeUnknownSuffix"),
      );
    } finally {
      working.current = false;
      setBusy(false);
    }
  };
  if (agent === "agy" || agent === "dsh") return null;
  if (agent === "claude")
    return (
      <section className="banked-resets">
        <h4>{tr("app.banked.title")}</h4>
        <p>{tr("app.banked.cliNoInfo")}</p>
        <a
          href="https://claude.ai/settings/usage"
          target="_blank"
          rel="noreferrer"
        >
          {tr("app.banked.openClaudeUsage")}
        </a>
        <small>{tr("app.banked.checkOfficial")}</small>
      </section>
    );
  return (
    <section className="banked-resets">
      <h4>{tr("app.banked.title")}</h4>
      <p>
        {count == null
          ? tr("app.banked.unavailable")
          : tr(
              count === 1
                ? "app.banked.availableOne"
                : "app.banked.availableMany",
              { count },
            )}
      </p>
      {credits.map((c) => (
        <div className="banked-reset-row" key={c.id}>
          <strong>{c.title || tr("app.banked.reset")}</strong>
          <span>{c.description || ""}</span>
          <small>
            {c.expiresAt === null
              ? tr("app.banked.noExpire")
              : typeof c.expiresAt === "number"
                ? tr("app.banked.expires", {
                    date: new Date(c.expiresAt * 1000).toLocaleString(),
                  })
                : tr("app.banked.expiryUnavailable")}{" "}
            · {c.status}
          </small>
          <small>
            {c.resetType === "codexRateLimits"
              ? tr("app.banked.fullReset")
              : tr("app.banked.unsupported")}
          </small>
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={busy || uncertain || !accountId || !resetUsable(c)}
            onClick={() => setChoice({ credit: c })}
          >
            {tr("app.banked.useReset")}
          </Button>
        </div>
      ))}
      {partial && (
        <>
          <p>
            {tr("app.banked.partial")}
          </p>
          <Button
            type="button"
            size="sm"
            variant="outline"
            disabled={busy || uncertain || !accountId}
            onClick={() => setChoice({})}
          >
            {tr("app.banked.useNext")}
          </Button>
        </>
      )}
      {count != null && count > 0 && !accountId && (
        <p>{tr("app.banked.refreshUsage")}</p>
      )}
      {message && <p role="status">{message}</p>}
      {uncertain && (
        <Button
          type="button"
          size="sm"
          variant="outline"
          disabled={busy}
          onClick={() => void consume()}
        >
          {tr("app.banked.retrySame")}
        </Button>
      )}
      <Dialog
        open={choice !== null}
        onOpenChange={(open) => {
          if (!open && !busy) setChoice(null);
        }}
      >
        <DialogContent>
          <DialogTitle>{tr("app.banked.dialogTitle")}</DialogTitle>
          <p>
            {choice?.credit?.title ||
              tr("app.banked.cliSelects")}
          </p>
          <p>
            {tr("app.banked.confirmBody")}
          </p>
          {choice?.credit?.expiresAt != null && (
            <p>
              {tr("app.banked.expires", {
                date: new Date(choice.credit.expiresAt * 1000).toLocaleString(),
              })}
            </p>
          )}
          <Button type="button" disabled={busy} onClick={() => void consume()}>
            {busy ? tr("app.banked.using") : tr("app.banked.confirmUse")}
          </Button>
          <Button
            type="button"
            variant="ghost"
            disabled={busy}
            onClick={() => setChoice(null)}
          >
            {tr("common.cancel")}
          </Button>
        </DialogContent>
      </Dialog>
    </section>
  );
}
