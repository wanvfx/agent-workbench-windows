import {
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
} from "react";
import {
  Copy,
  Download,
  ExternalLink,
  FileText,
  Folder,
  Globe,
  Maximize,
  Maximize2,
  Minimize2,
  MoreHorizontal,
  RefreshCw,
  SquarePen,
  SquareTerminal,
  X,
} from "lucide-react";
import { api, download } from "../lib/api";
import { PopupMenu } from "../components/PopupMenu";
import { absolutePath } from "./FileList";
import {
  canonicalAddress,
  fileFrameSandbox,
  previewMode,
  type PreviewMode,
} from "../lib/preview";
import { Button } from "../components/ui/button";
import { useI18n } from "../i18n";
import {
  VIEWPORTS,
  scaleFor,
  tabLabel,
  tabTitle,
  type Preview,
  type PreviewTab,
  type ViewportId,
} from "./tabs";
import type { PreviewTabsApi } from "./usePreviewTabs";
import { TextEditor } from "./TextEditor";
import { TextView } from "./TextView";
import { TerminalView } from "./TerminalView";
import { inTerminal } from "./terminal";

const VIEWPORT_KEY = "workbench-preview-viewport";

function storedViewport(): ViewportId {
  try {
    const v = localStorage.getItem(VIEWPORT_KEY);
    if (VIEWPORTS.some((x) => x.id === v)) return v as ViewportId;
  } catch {
    // Blocked storage: Fit.
  }
  return "fit";
}

// The preview panel's tabs: the file list, then what the session opened.
// Only the tab shown has a page; the panel hidden, it has none.
export function PreviewPanel({
  session,
  cwd = "",
  tabs,
  opening,
  files,
  expanded,
  onExpand,
  onError,
}: {
  session: string;
  // The session's directory, to copy absolute paths.
  cwd?: string;
  tabs: PreviewTabsApi;
  // Something is being opened into a tab.
  opening?: boolean;
  files: ReactNode;
  expanded: boolean;
  onExpand: (expanded: boolean) => void;
  onError: (e: unknown) => void;
}) {
  const { state } = tabs;
  const { t: tr } = useI18n();
  const active = state.tabs[state.active];
  const [starting, setStarting] = useState(false);
  // A new terminal: a shell in the session's directory, in a tab of its own.
  const newTerminal = (replace?: number) => {
    if (starting) return;
    setStarting(true);
    api<{ id: string; title: string }>(
      `sessions/${encodeURIComponent(session)}/terminals`,
      "POST",
      undefined,
      tr,
    )
      .then((t) => {
        const tab: PreviewTab = {
          kind: "terminal",
          terminal: t.id,
          title: t.title,
          running: true,
          code: undefined,
          missing: false,
        };
        if (replace === undefined) return tabs.open(tab);
        // In an ended terminal's place, which is forgotten.
        const old = state.tabs[replace]?.terminal;
        if (old)
          void api(`terminals/${encodeURIComponent(old)}`, "DELETE").catch(
            () => {},
          );
        tabs.update(replace, tab);
      })
      .catch(onError)
      .finally(() => setStarting(false));
  };
  return (
    <>
      <div
        className="preview-tabs"
        role="tablist"
        aria-label={tr("preview.tabsLabel")}
      >
        <button
          role="tab"
          aria-selected={state.active === -1}
          className="preview-tab files-tab"
          onClick={() => tabs.show(-1)}
        >
          <Folder size={13} aria-hidden />
          <span>{tr("preview.files")}</span>
        </button>
        {state.tabs.map((t, i) => (
          <div
            key={`${t.kind}:${t.terminal ?? t.path ?? t.command ?? t.target}`}
            className={
              "preview-tab" +
              (i === state.active ? " active" : "") +
              (t.missing ? " missing" : "")
            }
            role="presentation"
          >
            <button
              role="tab"
              aria-selected={i === state.active}
              title={tabLabel(t, tr)}
              onClick={() => tabs.show(i)}
            >
              {t.kind === "terminal" ? (
                <SquareTerminal size={13} aria-hidden />
              ) : t.kind === "file" ? (
                <FileText size={13} aria-hidden />
              ) : (
                <Globe size={13} aria-hidden />
              )}
              <span>{tabTitle(t, tr)}</span>
            </button>
            <button
              className="preview-tab-close"
              aria-label={tr("preview.closeTabNamed", {
                name: tabTitle(t, tr),
              })}
              onClick={() => void closeTab(tabs, i, onError, tr)}
            >
              <X size={12} />
            </button>
          </div>
        ))}
        <button
          className="preview-tab new-terminal"
          aria-label={tr("preview.newTerminal")}
          title={tr("preview.newTerminalTitle")}
          disabled={starting}
          onClick={() => newTerminal()}
        >
          <SquareTerminal size={13} aria-hidden />
        </button>
      </div>
      {opening && (
        <div
          className="preview-progress"
          role="progressbar"
          aria-label={tr("preview.opening")}
        />
      )}
      {active?.kind === "terminal" ? (
        <TerminalView
          key={`${session}:terminal:${active.terminal}`}
          tab={active}
          controls={
            <>
              <Button
                variant="ghost"
                size="icon"
                aria-label={
                  expanded
                    ? tr("preview.backToConversation")
                    : tr("preview.expand")
                }
                title={
                  expanded
                    ? tr("preview.backToConversation")
                    : tr("preview.expandTitle")
                }
                onClick={() => onExpand(!expanded)}
              >
                {expanded ? <Minimize2 size={14} /> : <Maximize2 size={14} />}
              </Button>
              <Button
                variant="ghost"
                size="icon"
                aria-label={tr("preview.closeTerminal")}
                title={tr("preview.closeTerminal")}
                onClick={() =>
                  void closeTab(tabs, state.active, onError, tr)
                }
              >
                <X size={14} />
              </Button>
            </>
          }
          onEnded={(patch) => tabs.update(state.active, patch)}
          onRestart={() => newTerminal(state.active)}
          onClose={() => void closeTab(tabs, state.active, onError, tr)}
        />
      ) : active ? (
        <TabView
          key={`${session}:${active.kind}:${tabLabel(active)}`}
          session={session}
          cwd={cwd}
          tab={active}
          onUpdate={(patch) => tabs.update(state.active, patch)}
          onClose={() => void closeTab(tabs, state.active, onError, tr)}
          expanded={expanded}
          onExpand={onExpand}
          onError={onError}
        />
      ) : (
        files
      )}
    </>
  );
}

// Closing a tab of a service the workbench started asks whether to stop it.
// Closing a terminal ends it (asked first while its shell runs): that is the
// only way a terminal ends from the page.
async function closeTab(
  tabs: PreviewTabsApi,
  i: number,
  onError: (e: unknown) => void,
  tr?: (key: string, vars?: Record<string, string | number>) => string,
) {
  const t = tabs.state.tabs[i];
  if (t?.kind === "terminal") {
    const running = !t.missing && t.code === undefined;
    if (
      running &&
      !confirm(
        tr
          ? tr("preview.closeTerminalConfirm", { name: tabTitle(t, tr) })
          : `Close ${tabTitle(t)}? Its shell and everything running in it stop.`,
      )
    )
      return;
    if (t.terminal)
      await api(`terminals/${encodeURIComponent(t.terminal)}`, "DELETE").catch(
        // Already gone (the workbench restarted): nothing to end.
        () => {},
      );
    tabs.close(i);
    return;
  }
  if (t?.command && t.preview && t.running) {
    const message = tr
      ? tr("preview.stopServiceConfirm", { command: t.command })
      : `Stop ${t.command} too? Cancel keeps it running.`;
    if (confirm(message))
      await api("previews/" + t.preview, "DELETE").catch(onError);
  }
  tabs.close(i);
}

type View =
  | { kind: "loading" }
  | { kind: "page"; preview: Preview; grant: string; mode: PreviewMode }
  | { kind: "stopped" }
  | { kind: "error"; message: string };

function TabView({
  session,
  cwd,
  tab,
  onUpdate,
  onClose,
  expanded,
  onExpand,
  onError,
}: {
  session: string;
  cwd: string;
  tab: PreviewTab;
  onUpdate: (patch: Partial<PreviewTab>) => void;
  onClose: () => void;
  expanded: boolean;
  onExpand: (expanded: boolean) => void;
  onError: (e: unknown) => void;
}) {
  const { t: tr } = useI18n();
  const [view, setView] = useState<View>({ kind: "loading" });
  // The ⋯ menu, open below its button.
  const [more, setMore] = useState<{ x: number; y: number }>();
  // Bumped to load the page again.
  const [load, setLoad] = useState(0);
  // The file as it was when shown, to tell when it changed.
  const [shownStamp, setShownStamp] = useState<string | undefined>();
  const [viewport, setViewport] = useState<ViewportId>(storedViewport);
  const stage = useRef<HTMLDivElement>(null);
  const root = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ w: 0, h: 0 });
  const frameName = `preview-frame-${load}`;
  // The frame is loading its page (shown on the reload button and as a
  // bar), and a stopped service is being started.
  const [frameBusy, setFrameBusy] = useState(true);
  const [starting, setStarting] = useState(false);
  // The file is open in the text editor (in place of its page).
  const [editing, setEditing] = useState(false);

  useEffect(() => {
    let live = true;
    setView({ kind: "loading" });
    const page = (r: { preview: Preview; grant: string }) => {
      if (!live) return;
      setShownStamp(tab.stamp);
      setView({
        kind: "page",
        ...r,
        mode: previewMode(r.preview, location.host),
      });
    };
    const fail = (e: unknown) =>
      live &&
      setView({
        kind: "error",
        message: e instanceof Error ? e.message : String(e),
      });
    type Opened = { preview: Preview; grant: string };
    if (tab.kind === "file") {
      api<Opened>(
        "previews",
        "POST",
        { session, kind: "file", path: tab.path },
        tr,
      )
        .then(page)
        .catch(fail);
    } else {
      // A running preview opens; an attached server is attached again; a
      // service the workbench started waits to be started again.
      const attach = () =>
        tab.command
          ? Promise.reject(new Error("stopped"))
          : api<Opened>(
              "previews",
              "POST",
              {
                session,
                kind: "service",
                target: tab.target,
              },
              tr,
            ).then((r) => {
              onUpdate({ preview: r.preview.id, running: true });
              return r;
            });
      (tab.preview
        ? api<Opened>(
            `previews/${tab.preview}/authorize`,
            "POST",
            {},
            tr,
          ).catch(attach)
        : attach()
      )
        .then(page)
        .catch((e) =>
          tab.command && String(e).includes("stopped")
            ? live && setView({ kind: "stopped" })
            : fail(e),
        );
    }
    return () => {
      live = false;
    };
  }, [session, load]);

  // A text file is shown here, from its text, not as a page.
  const asText =
    view.kind === "page" &&
    tab.kind === "file" &&
    !!tab.path &&
    !!view.preview.text &&
    !/\.(html?|svg|xhtml)$/i.test(tab.path);
  // A page on its preview origin is signed in by posting its grant into
  // the frame.
  useEffect(() => {
    if (view.kind !== "page") return;
    setFrameBusy(view.mode !== "unavailable" && !asText);
    // A page that never says it loaded stops showing as loading.
    const t = window.setTimeout(() => setFrameBusy(false), 20000);
    if (view.mode === "origin" && !asText)
      submitGrant(view.preview, view.grant, frameName);
    return () => clearTimeout(t);
  }, [view]);
  const frameLoaded = (e: React.SyntheticEvent<HTMLIFrameElement>) => {
    // The empty page a frame starts with is not the page.
    try {
      if (e.currentTarget.contentWindow?.location.href === "about:blank")
        return;
    } catch {
      // Another origin: the page itself.
    }
    setFrameBusy(false);
  };

  useLayoutEffect(() => {
    const el = stage.current;
    if (!el) return;
    const measure = () => setSize({ w: el.clientWidth, h: el.clientHeight });
    measure();
    const o = new ResizeObserver(measure);
    o.observe(el);
    return () => o.disconnect();
  }, [view.kind]);

  // Esc leaves the expanded view (full screen handles its own).
  useEffect(() => {
    if (!expanded) return;
    const onKey = (e: KeyboardEvent) => {
      if (
        e.key === "Escape" &&
        !e.defaultPrevented &&
        !document.fullscreenElement &&
        !inTerminal(e.target)
      )
        onExpand(false);
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [expanded]);

  const pickViewport = (v: ViewportId) => {
    setViewport(v);
    try {
      localStorage.setItem(VIEWPORT_KEY, v);
    } catch {
      // For this view only.
    }
  };
  const width = VIEWPORTS.find((v) => v.id === viewport)!.width;
  const scale = asText ? 1 : scaleFor(size.w, width);
  const changed =
    tab.kind === "file" &&
    !!shownStamp &&
    !!tab.stamp &&
    tab.stamp !== shownStamp;
  const page = view.kind === "page" ? view : null;
  const openTab = () => {
    if (!page) return;
    if (page.preview.fileUrl) {
      window.open(page.preview.fileUrl, "_blank", "noopener");
      return;
    }
    // A service on its preview origin: a new tab signed in with a grant of
    // its own (opened first, so the browser lets it open).
    const name = `preview-${page.preview.id}-${Date.now()}`;
    const w = window.open("about:blank", name);
    if (!w) return;
    api<{ preview: Preview; grant: string }>(
      `previews/${page.preview.id}/authorize`,
      "POST",
      {},
      tr,
    )
      .then((r) => submitGrant(r.preview, r.grant, name))
      .catch((e) => {
        w.close();
        onError(e);
      });
  };
  const busy =
    view.kind === "loading" ||
    starting ||
    (view.kind === "page" && view.mode !== "unavailable" && frameBusy);
  const canNewTab =
    !!page &&
    (!!page.preview.fileUrl || page.mode === "origin") &&
    page.mode !== "unavailable";
  const canEdit =
    tab.kind === "file" && !!tab.path && !tab.missing && !!page?.preview.text;
  // Any file tab, whatever it shows, downloads as it is on disk.
  const canDownload = tab.kind === "file" && !!tab.path && !tab.missing;
  const expandButton = (
    <Button
      variant="ghost"
      size="icon"
      aria-label={
        expanded ? tr("preview.backToConversation") : tr("preview.expand")
      }
      title={
        expanded
          ? tr("preview.expandBackTitle")
          : tr("preview.expandTitle")
      }
      onClick={() => onExpand(!expanded)}
    >
      {expanded ? <Minimize2 size={14} /> : <Maximize2 size={14} />}
    </Button>
  );
  const closeButton = (
    <Button
      variant="ghost"
      size="icon"
      aria-label={tr("preview.closeTab")}
      title={tr("preview.closeTab")}
      onClick={onClose}
    >
      <X size={14} />
    </Button>
  );

  // Editing: the editor takes the page's place (the page is unloaded), and
  // closing it loads the page again, as saved.
  if (editing && tab.path)
    return (
      <div className="preview-view" ref={root}>
        <TextEditor
          session={session}
          path={tab.path}
          controls={
            <>
              {expandButton}
              {closeButton}
            </>
          }
          onDone={() => {
            setEditing(false);
            setLoad((n) => n + 1);
          }}
          onSaved={(stamp) => {
            // Not "Updated" for its own save.
            setShownStamp(stamp);
            onUpdate({ stamp });
          }}
          onError={onError}
        />
      </div>
    );

  return (
    <div className="preview-view" ref={root}>
      <div className="preview-toolbar">
        <span title={tabLabel(tab, tr)}>{tabLabel(tab, tr)}</span>
        {changed && (
          <button
            className="preview-updated"
            onClick={() => setLoad((n) => n + 1)}
          >
            {tr("preview.updatedReload")}
          </button>
        )}
        {canEdit && (
          <Button
            variant="ghost"
            size="sm"
            className="preview-edit"
            aria-label={tr("preview.edit")}
            title={tr("preview.editTitle")}
            onClick={() => setEditing(true)}
          >
            <SquarePen size={14} />
            <span>{tr("preview.edit")}</span>
          </Button>
        )}
        {!asText && (
          <select
            aria-label={tr("preview.pageWidth")}
            value={viewport}
            onChange={(e) => pickViewport(e.target.value as ViewportId)}
          >
            {VIEWPORTS.map((v) => (
              <option key={v.id} value={v.id}>
                {(() => {
                  const label = tr(v.labelKey);
                  return v.width
                    ? `${label} ${v.width}${v.id === viewport && scale < 1 ? ` · ${Math.round(scale * 100)}%` : ""}`
                    : label;
                })()}
              </option>
            ))}
          </select>
        )}
        <Button
          variant="ghost"
          size="icon"
          aria-label={tr("preview.reload")}
          title={busy ? tr("preview.loading") : tr("preview.reload")}
          aria-busy={busy}
          onClick={() => setLoad((n) => n + 1)}
        >
          <RefreshCw size={14} className={busy ? "spin" : undefined} />
        </Button>
        {expandButton}
        {(canDownload || canNewTab || document.fullscreenEnabled) && (
          <Button
            variant="ghost"
            size="icon"
            aria-label={tr("preview.moreActions")}
            title={tr("preview.moreActions")}
            aria-haspopup="menu"
            aria-expanded={!!more}
            // A second press closes the menu; the menu's own click-outside
            // would close it first and this click open it again.
            onPointerDown={(e) => more && e.stopPropagation()}
            onClick={(e) => {
              const r = e.currentTarget.getBoundingClientRect();
              setMore(more ? undefined : { x: r.right - 240, y: r.bottom + 4 });
            }}
          >
            <MoreHorizontal size={14} />
          </Button>
        )}
        {more && (
          <PreviewMenu
            x={more.x}
            y={more.y}
            path={canDownload ? absolutePath(tab.path!, cwd) : undefined}
            canNewTab={canNewTab}
            fullScreen={document.fullscreenEnabled}
            onDownload={() =>
              void download(session, tab.path!, undefined, tr).catch(onError)
            }
            onNewTab={openTab}
            onFullScreen={() =>
              void root.current?.requestFullscreen().catch(() => {})
            }
            onClose={() => setMore(undefined)}
          />
        )}
        {closeButton}
      </div>
      <div className="preview-stage" ref={stage} aria-busy={busy}>
        {busy && <div className="preview-progress" aria-hidden />}
        {view.kind === "loading" && (
          <p className="preview-note">{tr("preview.loading")}</p>
        )}
        {view.kind === "error" && (
          <p className="preview-note warn">
            {tab.missing ? tr("preview.fileGone") : view.message}
          </p>
        )}
        {view.kind === "stopped" && (
          <div className="preview-note">
            <p>
              {tr("preview.serviceStopped", { command: tab.command ?? "" })}
            </p>
            <Button
              size="sm"
              disabled={starting}
              onClick={() => {
                setStarting(true);
                api<{ preview: Preview; grant: string }>(
                  "previews",
                  "POST",
                  {
                    session,
                    kind: "service",
                    command: tab.command,
                    port: tab.port,
                  },
                  tr,
                )
                  .then((r) => {
                    onUpdate({ preview: r.preview.id, running: true });
                    setLoad((n) => n + 1);
                  })
                  .catch(onError)
                  .finally(() => setStarting(false));
              }}
            >
              {starting ? tr("preview.starting") : tr("preview.startAgain")}
            </Button>
          </div>
        )}
        {page && page.mode === "unavailable" && !asText && (
          <p className="preview-note">
            {tr("preview.unavailable", {
              address: canonicalAddress(page.preview),
            })}
          </p>
        )}
        {page && asText && tab.path && (
          <TextView
            key={load}
            session={session}
            path={tab.path}
            line={tab.line}
            lineEnd={tab.lineEnd}
            jump={tab.jump}
            onError={(message) => setView({ kind: "error", message })}
          />
        )}
        {page && page.mode !== "unavailable" && !asText && (
          <iframe
            key={`${frameName}`}
            title={tr("preview.frameTitle")}
            name={frameName}
            className={"preview-frame" + (width ? " sized" : "")}
            onLoad={frameLoaded}
            style={
              width
                ? {
                    width,
                    height: scale < 1 ? size.h / scale : size.h,
                    transform: scale < 1 ? `scale(${scale})` : undefined,
                    left: scale < 1 ? 0 : Math.max(0, (size.w - width) / 2),
                  }
                : undefined
            }
            {...(page.mode === "file"
              ? {
                  // A reload asks again (?r=), and a link to a section opens
                  // the page there.
                  src:
                    page.preview.fileUrl +
                    (load ? `?r=${load}` : "") +
                    (tab.anchor ? `#${tab.anchor}` : ""),
                  sandbox: fileFrameSandbox(page.preview.entry),
                  referrerPolicy: "no-referrer" as const,
                }
              : {
                  sandbox:
                    "allow-scripts allow-same-origin allow-forms allow-downloads allow-popups",
                  referrerPolicy: "strict-origin" as const,
                })}
          />
        )}
      </div>
    </div>
  );
}

// Signs a preview origin in for one frame or window, by name.
function submitGrant(p: Preview, grant: string, target: string) {
  const form = document.createElement("form");
  form.method = "POST";
  form.action = p.url + "/__authorize";
  form.target = target;
  const input = document.createElement("input");
  input.name = "grant";
  input.value = grant;
  form.appendChild(input);
  document.body.appendChild(form);
  form.submit();
  form.remove();
}

// The preview's less used actions. path: a file tab's absolute path, to
// copy and download (a service has none).
export function PreviewMenu({
  x,
  y,
  path,
  canNewTab,
  fullScreen,
  onDownload,
  onNewTab,
  onFullScreen,
  onClose,
}: {
  x: number;
  y: number;
  path?: string;
  canNewTab: boolean;
  fullScreen: boolean;
  onDownload: () => void;
  onNewTab: () => void;
  onFullScreen: () => void;
  onClose: () => void;
}) {
  const { t: tr } = useI18n();
  const run = (action: () => void) => () => {
    onClose();
    action();
  };
  return (
    <PopupMenu x={x} y={y} label={tr("preview.moreActions")} onClose={onClose}>
      {({ copy, label }) => (
        <>
          {path && (
            <button
              type="button"
              role="menuitem"
              onClick={() => copy(tr("files.copyPath"), path)}
            >
              <Copy size={14} />
              <span>{label(tr("files.copyPath"))}</span>
            </button>
          )}
          {path && (
            <button type="button" role="menuitem" onClick={run(onDownload)}>
              <Download size={14} />
              <span>{tr("files.download")}</span>
            </button>
          )}
          {canNewTab && (
            <button type="button" role="menuitem" onClick={run(onNewTab)}>
              <ExternalLink size={14} />
              <span>{tr("preview.openNewTab")}</span>
            </button>
          )}
          {fullScreen && (
            <button type="button" role="menuitem" onClick={run(onFullScreen)}>
              <Maximize size={14} />
              <span>{tr("preview.fullScreen")}</span>
            </button>
          )}
        </>
      )}
    </PopupMenu>
  );
}
