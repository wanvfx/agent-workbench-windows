import { Lock, LockOpen, Moon, Sun } from "lucide-react";
import type { ReactNode } from "react";
import { usePreferences, type AwakeItem } from "../composer/suggestion";
import { useI18n } from "../i18n";
import { sidebarPart } from "../i18n/parts/sidebar";

// Keeping the computer the workbench runs on awake (server keepawake.go):
// two switches, off unless turned on. While one is on and the workbench
// runs, that computer does not sleep, or does not lock its screen when idle,
// so agents keep a display for browsers and screenshots.

// The line under a switch: what the computer holds now.
export function awakeHint(
  on: boolean,
  item: AwakeItem | undefined,
  offText: string,
  t?: (key: string, vars?: Record<string, string | number>) => string,
): string {
  const en = sidebarPart.en;
  if (!on) return offText;
  if (item?.error) return item.error;
  if (item?.on)
    return item.via
      ? t
        ? t("toggles.awake.onVia", { via: item.via })
        : en["toggles.awake.onVia"].replace("{via}", item.via)
      : t
        ? t("toggles.on")
        : en["toggles.on"];
  return t ? t("toggles.awake.pending") : en["toggles.awake.pending"];
}

export function KeepAwakeToggles() {
  const { t: tr } = useI18n();
  const { prefs, error, update } = usePreferences();
  const sleep = prefs?.preventSleep ?? false;
  const lock = prefs?.preventLock ?? false;
  const row = (
    labelKey: string,
    titleKey: string,
    on: boolean,
    item: AwakeItem | undefined,
    offKey: string,
    icon: ReactNode,
    toggle: () => void,
  ) => {
    const hint =
      error ||
      (!prefs
        ? tr("toggles.loading")
        : awakeHint(on, item, tr(offKey), tr));
    const problem = !!error || (on && !!item?.error);
    return (
      <button
        type="button"
        className="notify-toggle"
        role="switch"
        aria-checked={on}
        disabled={!prefs}
        title={`${tr(titleKey)} ${tr("toggles.awake.onlyHere")}`}
        onClick={toggle}
      >
        {icon}
        <span className="notify-text">
          <span>{tr(labelKey)}</span>
          <small className={problem ? "awake-problem" : undefined}>
            {hint}
          </small>
        </span>
        <span className="notify-state">
          {tr(on ? "toggles.on" : "toggles.off")}
        </span>
      </button>
    );
  };
  return (
    <>
      {row(
        "toggles.awake.sleep.label",
        "toggles.awake.sleep.title",
        sleep,
        prefs?.awake?.sleep,
        "toggles.awake.sleep.off",
        sleep ? <Sun size={14} /> : <Moon size={14} />,
        () => void update({ preventSleep: !sleep }),
      )}
      {row(
        "toggles.awake.lock.label",
        "toggles.awake.lock.title",
        lock,
        prefs?.awake?.lock,
        "toggles.awake.lock.off",
        lock ? <LockOpen size={14} /> : <Lock size={14} />,
        () => void update({ preventLock: !lock }),
      )}
    </>
  );
}
