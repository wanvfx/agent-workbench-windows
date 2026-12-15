import { Bell, BellOff } from "lucide-react";
import { setNotify, useNotifyState } from "../attention";
import { useI18n } from "../i18n";

const HINT_KEYS: Record<string, string> = {
  on: "toggles.notify.hint.on",
  off: "toggles.notify.hint.off",
  "needs-permission": "toggles.notify.hint.needsPermission",
  blocked: "toggles.notify.hint.blocked",
  unsupported: "toggles.notify.hint.unsupported",
};

// Desktop notifications for sessions that need the user, per browser; in
// the header's ⋯ menu next to the appearance settings.
export function NotifyToggle() {
  const { t: tr } = useI18n();
  const state = useNotifyState();
  const on = state === "on";
  const disabled = state === "unsupported" || state === "blocked";
  const hint = tr(HINT_KEYS[state] ?? state);
  return (
    <button
      type="button"
      className="notify-toggle"
      role="switch"
      aria-checked={on}
      disabled={disabled}
      title={hint}
      onClick={() => void setNotify(!on)}
    >
      {on ? <Bell size={14} /> : <BellOff size={14} />}
      <span className="notify-text">
        <span>{tr("toggles.notify.title")}</span>
        <small>{hint}</small>
      </span>
      <span className="notify-state">{tr(on ? "toggles.on" : "toggles.off")}</span>
    </button>
  );
}
