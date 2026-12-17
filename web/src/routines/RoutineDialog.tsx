import { useMemo, useState } from "react";
import { Loader2, X } from "lucide-react";
import { Dialog, DialogContent, DialogTitle } from "../components/ui/dialog";
import { Button } from "../components/ui/button";
import { Input } from "../components/ui/input";
import { Textarea } from "../components/ui/textarea";
import { AgentPicker } from "../components/AgentPicker";
import { pickable, type AgentsView } from "../lib/agents";
import { ProjectPicker } from "../newsession/ProjectPicker";
import type { RecentProject } from "../newsession/recent";
import { api } from "../lib/api";
import { useI18n } from "../i18n";
import { DAYS, routineOf, type Draft, type Routine } from "./when";
import { setUpAssistants, type Assistant } from "../lib/assistants";

// One small segmented choice, styled like the new-session agent switch.
function Choice<T extends string>({
  label,
  value,
  options,
  onChange,
}: {
  label: string;
  value: T;
  options: [T, string][];
  onChange: (v: T) => void;
}) {
  return (
    <div className="agent-switch" role="radiogroup" aria-label={label}>
      {options.map(([v, text]) => (
        <button
          type="button"
          role="radio"
          aria-checked={value === v}
          key={v}
          className={value === v ? "on" : ""}
          onClick={() => onChange(v)}
        >
          {text}
        </button>
      ))}
    </div>
  );
}

// Make or change a routine: what it does, where it goes, and when.
export function RoutineDialog({
  draft: initial,
  recent,
  assistants,
  agents,
  sessionTitle,
  onClose,
  onSaved,
}: {
  draft: Draft;
  recent: RecentProject[];
  assistants: Assistant[];
  // The tools a routine can run in, as Settings shows them: the same list the
  // new-session form offers, so a routine can name any tool that can chat.
  agents?: AgentsView;
  sessionTitle: (id: string) => string;
  onClose: () => void;
  onSaved?: (r: Routine) => void;
}) {
  const { t: tr } = useI18n();
  const [d, setD] = useState<Draft>(initial);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const set = (patch: Partial<Draft>) => {
    setD((x) => ({ ...x, ...patch }));
    setError("");
  };
  const sends = d.what === "message" || d.handOff;
  // What the agent picker offers: every tool a conversation can start with
  // now that Settings has not hidden, plus the routine's current one so the
  // list always has a matching entry. Before the list loads, the three core
  // engines keep the old behaviour.
  const agentChoices = useMemo<string[]>(() => {
    if (!agents) return ["claude", "codex", "agy"];
    const ids = Object.keys(agents).filter((id) => pickable(agents[id]));
    return ids.includes(d.agent) ? ids : [...ids, d.agent];
  }, [agents, d.agent]);
  const save = async () => {
    const out = routineOf(d, tr);
    if ("error" in out) return setError(out.error);
    setBusy(true);
    try {
      const saved = d.id
        ? await api<Routine>(`routines/${d.id}`, "PUT", out.routine)
        : await api<Routine>("routines", "POST", out.routine);
      onSaved?.(saved);
      onClose();
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  };
  return (
    <Dialog open onOpenChange={(open) => !open && !busy && onClose()}>
      <DialogContent className="modal modal-content routine-dialog">
        <DialogTitle asChild>
          <h2>{tr(d.id ? "routines.dialog.edit" : "routines.dialog.new")}</h2>
        </DialogTitle>
        <button
          className="modal-close"
          aria-label={tr("common.close")}
          disabled={busy}
          onClick={onClose}
        >
          <X size={18} />
        </button>
        <form
          className="routine-form"
          onSubmit={(e) => {
            e.preventDefault();
            void save();
          }}
        >
          <div className="routine-row">
            <span className="routine-label">{tr("routines.dialog.does")}</span>
            <Choice
              label={tr("routines.dialog.whatItDoes")}
              value={d.what}
              options={[
                ["message", tr("routines.dialog.sendMessage")],
                ["command", tr("routines.dialog.runCommand")],
              ]}
              onChange={(what) => set({ what })}
            />
          </div>

          {d.what === "command" && (
            <>
              <label className="routine-field">
                <span className="routine-label">
                  {tr("routines.dialog.command")}
                </span>
                <Input
                  className="routine-mono"
                  value={d.run}
                  placeholder="uv run tools/check.py"
                  onChange={(e) => set({ run: e.target.value })}
                />
              </label>
              <div className="routine-field">
                <span className="routine-label">
                  {tr("routines.dialog.runsIn")}
                </span>
                <ProjectPicker
                  value={d.dir}
                  recent={recent}
                  onChange={(dir) => set({ dir })}
                />
              </div>
              <div className="routine-row">
                <span className="routine-label">
                  {tr("routines.dialog.then")}
                </span>
                <Choice
                  label={tr("routines.dialog.whatHappensToOutput")}
                  value={d.handOff ? "send" : "keep"}
                  options={[
                    ["keep", tr("routines.dialog.keepOutput")],
                    ["send", tr("routines.dialog.sendToAgent")],
                  ]}
                  onChange={(v) => set({ handOff: v === "send" })}
                />
              </div>
              <p className="subtle routine-hint">
                {tr(
                  d.handOff
                    ? "routines.dialog.handOffHint"
                    : "routines.dialog.keepHint",
                )}
              </p>
              {!d.handOff && (
                <label className="routine-check">
                  <input
                    type="checkbox"
                    checked={d.notifyOnOutput}
                    onChange={(e) => set({ notifyOnOutput: e.target.checked })}
                  />
                  {tr("routines.dialog.notifyOnOutput")}
                </label>
              )}
            </>
          )}

          {sends && (
            <>
              <div className="routine-row">
                <span className="routine-label">{tr("routines.dialog.to")}</span>
                <Choice
                  label={tr("routines.dialog.whereMessageGoes")}
                  value={d.target}
                  options={[
                    ...(d.session
                      ? ([["session", sessionTitle(d.session)]] as [
                          "session",
                          string,
                        ][])
                      : []),
                    ...(assistants.length
                      ? ([
                          ["assistant", tr("routines.dialog.anAssistant")],
                        ] as [
                          "assistant",
                          string,
                        ][])
                      : []),
                    ["new", tr("routines.dialog.newSessionEachTime")],
                  ]}
                  onChange={(target) =>
                    set({
                      target,
                      assistant:
                        target === "assistant" && !d.assistant
                          ? (assistants[0]?.dir ?? "")
                          : d.assistant,
                    })
                  }
                />
              </div>
              {!assistants.length && (
                <div className="routine-row">
                  <span className="subtle">{tr("assistants.none")}</span>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    onClick={() => {
                      onClose();
                      setUpAssistants();
                    }}
                  >
                    {tr("routines.dialog.setUpAssistants")}
                  </Button>
                </div>
              )}
              {d.target === "assistant" && (
                <label className="routine-field">
                  <span className="routine-label">
                    {tr("routines.dialog.assistant")}
                  </span>
                  <select
                    className="routine-select"
                    value={d.assistant}
                    onChange={(e) => set({ assistant: e.target.value })}
                  >
                    {assistants.map((a) => (
                      <option key={a.dir} value={a.dir}>
                        {a.name}
                        {a.sessions === "continuous"
                          ? tr("routines.dialog.ongoingTopic")
                          : tr("routines.dialog.newSessionSuffix")}
                      </option>
                    ))}
                  </select>
                </label>
              )}
              {d.target === "new" && (
                <div className="routine-field">
                  <span className="routine-label">
                    {tr("routines.dialog.in")}
                  </span>
                  <div className="routine-inline">
                    <div className="routine-grow">
                      <ProjectPicker
                        value={d.cwd}
                        recent={recent}
                        onChange={(cwd) => set({ cwd })}
                      />
                    </div>
                    <AgentPicker
                      label={tr("routines.dialog.agent")}
                      value={d.agent}
                      options={agentChoices}
                      // The picker sits at the row's right edge, so its list
                      // opens leftwards: opening right would push the dialog
                      // wider and put a scrollbar along the bottom.
                      className="agent-picker-end"
                      onChange={(agent) => set({ agent })}
                    />
                  </div>
                </div>
              )}
              <label className="routine-field">
                <span className="routine-label">
                  {tr("routines.dialog.message")}
                </span>
                <Textarea
                  value={d.message}
                  rows={3}
                  placeholder={
                    d.what === "command"
                      ? tr("routines.dialog.outputPlaceholder")
                      : tr("routines.dialog.messagePlaceholder")
                  }
                  onChange={(e) => set({ message: e.target.value })}
                />
              </label>
            </>
          )}

          <div className="routine-row">
            <span className="routine-label">
              {tr("routines.dialog.when")}
            </span>
            <Choice
              label={tr("routines.dialog.whenItRuns")}
              value={d.whenKind}
              options={[
                ["daily", tr("routines.dialog.daily")],
                ["interval", tr("routines.dialog.every")],
                ["once", tr("routines.dialog.once")],
                ["cron", tr("routines.dialog.cron")],
              ]}
              onChange={(whenKind) => set({ whenKind })}
            />
          </div>
          {d.whenKind === "daily" && (
            <div className="routine-inline routine-indent">
              <Input
                type="time"
                className="routine-time"
                value={d.time}
                onChange={(e) => set({ time: e.target.value })}
              />
              <div
                className="routine-days"
                role="group"
                aria-label={tr("routines.dialog.daysAria")}
              >
                {DAYS.map((name, i) => (
                  <button
                    type="button"
                    key={name}
                    aria-pressed={d.days.includes(i)}
                    onClick={() =>
                      set({
                        days: d.days.includes(i)
                          ? d.days.filter((x) => x !== i)
                          : [...d.days, i],
                      })
                    }
                  >
                    {tr(name)}
                  </button>
                ))}
              </div>
            </div>
          )}
          {d.whenKind === "interval" && (
            <div className="routine-inline routine-indent">
              <Input
                type="number"
                min={1}
                className="routine-number"
                value={d.every}
                onChange={(e) => set({ every: Number(e.target.value) })}
              />
              <Choice
                label={tr("routines.dialog.unit")}
                value={d.unit}
                options={[
                  ["minutes", tr("routines.dialog.unit.minutes")],
                  ["hours", tr("routines.dialog.unit.hours")],
                  ["days", tr("routines.dialog.unit.days")],
                ]}
                onChange={(unit) => set({ unit })}
              />
            </div>
          )}
          {d.whenKind === "cron" && (
            <div className="routine-inline routine-indent">
              <Input
                className="routine-mono"
                aria-label={tr("routines.dialog.cronAria")}
                placeholder="0 9 1 * *"
                value={d.cron}
                onChange={(e) => set({ cron: e.target.value })}
              />
              <span className="subtle">
                {tr("routines.dialog.cronHint")}
              </span>
            </div>
          )}
          {d.whenKind === "once" && (
            <div className="routine-inline routine-indent">
              <Input
                type="datetime-local"
                className="routine-datetime"
                value={d.at}
                onChange={(e) => set({ at: e.target.value })}
              />
            </div>
          )}

          <label className="routine-field">
            <span className="routine-label">{tr("routines.dialog.name")}</span>
            <Input
              value={d.name}
              placeholder={tr("routines.dialog.namePlaceholder")}
              onChange={(e) => set({ name: e.target.value })}
            />
          </label>

          {error && (
            <p className="error-text" role="alert">
              {error}
            </p>
          )}
          <div className="confirm-actions">
            <Button type="button" variant="ghost" onClick={onClose}>
              {tr("common.cancel")}
            </Button>
            <Button type="submit" disabled={busy}>
              {busy && <Loader2 size={14} className="spin" />}
              {tr(d.id ? "routines.dialog.save" : "routines.dialog.create")}
            </Button>
          </div>
        </form>
      </DialogContent>
    </Dialog>
  );
}
