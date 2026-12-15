import { useEffect, useState } from "react";
import { api } from "../../lib/api";
import { Button } from "../ui/button";
import { useI18n, type StringKey } from "../../i18n";

export type OptionsRefreshState = {
  intervalMinutes: number;
  lastRefreshed?: string;
  refreshing: boolean;
};

export const REFRESH_CHOICES: { minutes: number; label: StringKey }[] = [
  { minutes: 15, label: "optionsRefresh.every15" },
  { minutes: 30, label: "optionsRefresh.every30" },
  { minutes: 60, label: "optionsRefresh.every60" },
  { minutes: 180, label: "optionsRefresh.every180" },
  { minutes: 1440, label: "optionsRefresh.every1440" },
];

// Agent options: the models, efforts, modes and permissions the pills offer
// are kept by the workbench and read from each CLI again on this schedule,
// or now.
export function OptionsRefreshView({
  state,
  busy,
  error,
  onInterval,
  onReload,
}: {
  state?: OptionsRefreshState;
  busy?: boolean;
  error?: string;
  onInterval: (minutes: number) => void;
  onReload: () => void;
}) {
  const { t: tr } = useI18n();
  const refreshing = !!state?.refreshing;
  const choices = REFRESH_CHOICES.some(
    (c) => c.minutes === state?.intervalMinutes,
  )
    ? REFRESH_CHOICES
    : state
      ? [
          ...REFRESH_CHOICES,
          {
            minutes: state.intervalMinutes,
            label: tr("optionsRefresh.everyMinutes", {
              minutes: state.intervalMinutes,
            }),
          },
        ]
      : REFRESH_CHOICES;
  return (
    <section
      className="settings-section options-refresh"
      aria-label={tr("optionsRefresh.title")}
    >
      <h3>{tr("optionsRefresh.title")}</h3>
      <p className="subtle">{tr("optionsRefresh.intro")}</p>
      <div className="options-refresh-row">
        <select
          aria-label={tr("optionsRefresh.readAgain")}
          value={state?.intervalMinutes ?? ""}
          disabled={!state || busy}
          onChange={(e) => onInterval(Number(e.target.value))}
        >
          {!state && <option value="">{tr("optionsRefresh.loading")}</option>}
          {choices.map((c) => (
            <option key={c.minutes} value={c.minutes}>
              {tr(c.label)}
            </option>
          ))}
        </select>
        <Button
          type="button"
          variant="outline"
          size="sm"
          disabled={!state || refreshing || busy}
          onClick={onReload}
        >
          {refreshing
            ? tr("optionsRefresh.reloading")
            : tr("optionsRefresh.reloadNow")}
        </Button>
      </div>
      <p className="subtle" role="status">
        {refreshing
          ? tr("optionsRefresh.asking")
          : state?.lastRefreshed
            ? tr("optionsRefresh.lastRead", {
                time: new Date(state.lastRefreshed).toLocaleString(),
              })
            : state
              ? tr("optionsRefresh.notReadYet")
              : ""}
      </p>
      {error && (
        <p role="alert" className="error-text">
          {error}
        </p>
      )}
    </section>
  );
}

export function OptionsRefresh({ open }: { open: boolean }) {
  const [state, setState] = useState<OptionsRefreshState>();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const fail = (e: unknown) =>
    setError(e instanceof Error ? e.message : String(e));
  useEffect(() => {
    if (!open) return;
    setError("");
    api<OptionsRefreshState>("options-refresh").then(setState).catch(fail);
  }, [open]);
  // While a reload runs, see when it ends.
  useEffect(() => {
    if (!open || !state?.refreshing) return;
    const timer = setInterval(() => {
      api<OptionsRefreshState>("options-refresh")
        .then(setState)
        .catch(() => {});
    }, 1000);
    return () => clearInterval(timer);
  }, [open, state?.refreshing]);
  const run = (call: Promise<OptionsRefreshState>) => {
    setBusy(true);
    setError("");
    call
      .then(setState)
      .catch(fail)
      .finally(() => setBusy(false));
  };
  return (
    <OptionsRefreshView
      state={state}
      busy={busy}
      error={error}
      onInterval={(minutes) =>
        run(
          api<OptionsRefreshState>("options-refresh", "PUT", {
            intervalMinutes: minutes,
          }),
        )
      }
      onReload={() =>
        run(api<OptionsRefreshState>("options-refresh", "POST", {}))
      }
    />
  );
}
