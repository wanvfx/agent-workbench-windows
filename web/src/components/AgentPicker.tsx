import { agentName } from "../lib/agents";
import { useEffect, useRef, useState } from "react";
import { ChevronDown } from "lucide-react";
import { AgentIcon } from "./AgentIcon";

// AgentPicker is the tool chooser used everywhere a tool is picked: the new
// session composer, an assistant's settings and the setup dialog. It is the
// composer's own look — the tool's pixel icon, its name, and a list — so the
// choices read the same wherever they appear.
export function AgentPicker({
  value,
  options,
  onChange,
  // Why a tool cannot be chosen here, keyed by id: shown beside its name and
  // the row is disabled. The current value is never disabled.
  disabled,
  label,
  className,
}: {
  value: string;
  options: string[];
  onChange: (id: string) => void;
  disabled?: Record<string, string | undefined>;
  // What the control chooses (its accessible name, e.g. "Agent").
  label: string;
  className?: string;
}) {
  const [open, setOpen] = useState(false);
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open) return;
    const down = (e: MouseEvent) => {
      if (!ref.current?.contains(e.target as Node)) setOpen(false);
    };
    const key = (e: KeyboardEvent) => {
      if (e.key === "Escape") setOpen(false);
    };
    document.addEventListener("mousedown", down);
    document.addEventListener("keydown", key);
    return () => {
      document.removeEventListener("mousedown", down);
      document.removeEventListener("keydown", key);
    };
  }, [open]);
  const name = (id: string) => agentName(id);
  return (
    <div className={"agent-picker" + (className ? " " + className : "")} ref={ref}>
      <button
        type="button"
        className="agent-picker-trigger"
        aria-label={label}
        aria-haspopup="listbox"
        aria-expanded={open}
        onClick={() => setOpen((o) => !o)}
      >
        <AgentIcon agent={value} size={16} decorative />
        <span className="agent-picker-name">{name(value)}</span>
        <ChevronDown size={13} className="agent-picker-chevron" />
      </button>
      <div
        className="agent-picker-list"
        role="listbox"
        aria-label={label}
        hidden={!open}
      >
        {options.map((a) => {
          const why = a === value ? undefined : disabled?.[a];
          return (
            <button
              key={a}
              type="button"
              role="option"
              aria-selected={a === value}
              data-agent={a}
              disabled={!!why}
              title={why ? `${name(a)}: ${why}` : name(a)}
              className={
                "agent-picker-item" +
                (a === value ? " on" : "") +
                (why ? " disabled" : "")
              }
              onClick={() => {
                if (why) return;
                setOpen(false);
                if (a !== value) onChange(a);
              }}
            >
              <AgentIcon agent={a} size={16} decorative />
              <span className="agent-picker-item-name">{name(a)}</span>
              {why && <small className="agent-picker-item-why">{why}</small>}
            </button>
          );
        })}
      </div>
    </div>
  );
}
