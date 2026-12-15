import { needsYou } from "../attention";
import type { UpdateStatus } from "./about";

type Tr = (key: string, vars?: Record<string, string | number>) => string;

// Install and restart (docs/architecture.md#this-computer): what the About tab says before and after.

type SessionLike = {
  id: string;
  title?: string;
  nativeId?: string;
  status: string;
  attention?: string;
};

// The sessions a restart touches: working, or waiting for the user.
export function busySessions<S extends SessionLike>(sessions: S[]): S[] {
  return sessions.filter(
    (s) => needsYou(s) || ["running", "starting", "waiting"].includes(s.status),
  );
}

// What a restart does to them: engines that are units of their own keep
// running; child processes stop with the workbench.
export function restartEffect(engines?: string, tr?: Tr): string {
  if (engines === "systemd")
    return tr
      ? tr("lib.update.restart.systemd")
      : "They keep running: their agents run apart from the workbench, and the page reconnects in a few seconds.";
  return tr
    ? tr("lib.update.restart.direct")
    : "Restarting stops their current turns. Their conversations are kept, and you can continue them afterwards.";
}

const UNDER_WAY: Record<string, string> = {
  starting: "starting",
  downloading: "downloading",
  verifying: "checking the download",
  installing: "installing and restarting",
};

const UNDER_WAY_KEY: Record<string, string> = {
  starting: "lib.update.under.starting",
  downloading: "lib.update.under.downloading",
  verifying: "lib.update.under.verifying",
  installing: "lib.update.under.installing",
};

export const updateUnderWay = (s?: UpdateStatus) => !!s && s.state in UNDER_WAY;

const bare = (v?: string) => (v ?? "").replace(/^v/, "").trim();

// The last update in words, or null when there is nothing to say (an
// update that found this was already the newest).
export function lastUpdate(
  s: UpdateStatus | undefined,
  current: string,
  tr?: Tr,
): { text: string; warn?: boolean } | null {
  if (!s) return null;
  const log = s.log
    ? tr
      ? tr("lib.update.log", { log: s.log })
      : ` Its log: ${s.log}`
    : "";
  switch (s.state) {
    case "done":
      return s.from &&
        bare(s.from) !== bare(s.to) &&
        bare(s.to) === bare(current)
        ? {
            text: tr
              ? tr("lib.update.updated", { from: s.from, to: s.to ?? "" })
              : `Updated from ${s.from} to ${s.to}.`,
          }
        : null;
    case "failed":
      return {
        text: tr
          ? tr("lib.update.failed", {
              to: s.to ?? "",
              error: s.error || tr("lib.update.unknownError"),
              log,
            })
          : `The update to ${s.to} failed: ${s.error || "unknown error"}.${log}`,
        warn: true,
      };
    case "rolled-back":
      return {
        text: tr
          ? tr("lib.update.rolledBack", {
              to: s.to ?? "",
              from: s.from ?? "",
              error: s.error || tr("lib.update.unknownError"),
              log,
            })
          : `${s.to} did not start (${s.error || "unknown error"}), so ${s.from} was put back.${log}`,
        warn: true,
      };
  }
  return {
    text: tr
      ? tr("lib.update.updating", {
          to: s.to ?? "",
          state: tr(UNDER_WAY_KEY[s.state] ?? s.state),
        })
      : `Updating to ${s.to}: ${UNDER_WAY[s.state]}…`,
  };
}
