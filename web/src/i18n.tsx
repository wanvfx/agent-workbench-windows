import { createContext, useContext, useEffect, useState } from "react";
import { settingsPart } from "./i18n/parts/settings";
import { appPart } from "./i18n/parts/app";
import { sidebarPart } from "./i18n/parts/sidebar";
import { composerPart } from "./i18n/parts/composer";
import { transcriptPart } from "./i18n/parts/transcript";
import { approvalPart } from "./i18n/parts/approval";
import { assistantsPart } from "./i18n/parts/assistants";
import { routinesPart } from "./i18n/parts/routines";
import { previewPart } from "./i18n/parts/preview";
import { mediaPart } from "./i18n/parts/media";
import { libPart } from "./i18n/parts/lib";
import { themesPart } from "./i18n/parts/themes";
import { wikiPart } from "./i18n/parts/wiki";
import { workPart } from "./i18n/parts/work";

// The language the interface is shown in, remembered per browser
// (separate from the language assistants write in).
export type UiLanguage = "en" | "zh";
export const UI_LANGUAGES: [UiLanguage, string][] = [
  ["en", "English"],
  ["zh", "中文"],
];

const KEY = "workbench-ui-language";

// Base strings: the namespaces every screen shares. Module dictionaries live
// in ./i18n/parts/<module>.ts so an upstream update can be replayed per module.
const BASE_STRINGS = {
  en: {
    "appearance.mode": "Mode",
    "appearance.theme": "Theme",
    "appearance.language": "Language",
    "mode.system": "System",
    "mode.light": "Light",
    "mode.dark": "Dark",
    "side.title": "Side chat",
    "side.new": "New side chat",
    "side.newBlocked": "Close the live side chat to start another",
    "side.refresh": "Refresh history",
    "side.close": "Close side chat",
    "side.closeTitle": "Close side chat and release it…",
    "side.hide": "Hide side chat",
    "side.hideTitle": "Hide side chat (Esc) — it keeps going",
    "side.history": "Side chat history",
    "side.none": "No side chats yet",
    "side.readOnly": "Read-only",
    "side.live": "Live",
    "side.empty": "Ask alongside the main task without interrupting it.",
    "files.up": "Up one folder",
    "files.workdir": "Working directory",
    "files.refresh": "Refresh files",
    "files.emptyDir": "No files in this directory",
    "files.noSession": "Select a session to browse outputs",
    "files.actions": "actions",
    "files.download": "Download",
    "files.copyPath": "Copy path",
    "files.copied": "Copied",
    "files.reveal": "Open in system file manager",
    "side.status.idle": "Idle",
    "side.status.running": "Running",
    "side.status.closing": "Closing",
    "side.status.closed": "Closed",
    "side.status.interrupted": "Interrupted",
    "side.status.cleanup_failed": "Cleanup failed",
    "side.readOnlyRecord": "Read-only record",
    "side.question": "Side question",
    "side.stop": "Stop side answer",
    "side.stopTitle": "Stop the answer and ask again",
    "side.closeAsk": "Close side chat?",
    "side.draftDiscarded": "The unsent draft will be discarded.",
    "side.connInterrupted": "Side chat connection interrupted. Reconnecting…",
    "side.placeholderSteer": "Steer Codex's answer…",
    "side.placeholderAsk": "Ask a side question…",
    "side.placeholderWait": "Write your next question; stop the answer or wait for it…",
    "side.ariaSteer": "Steer side answer",
    "side.ariaSend": "Send side question",
    "side.titleSteer": "Steer (Enter)",
    "side.titleSend": "Send (Enter)",
    "side.titleWait": "Stop the answer or wait for it",
    "side.hintRunning": "↵ send · ⇧↵ / Alt↵ new line · esc stops",
    "side.hintIdle": "↵ send · ⇧↵ / Alt↵ new line · esc hides",
    "side.retryCleanup": "Retry cleanup",
    "side.closeBody": "Stop this side chat and release its resources? Its transcript stays here as a read-only record. To keep it going, hide the panel instead. The main chat is not affected.",
    "side.closeRelease": "Close and release resources",
    "side.hintReleasing": "releasing its resources",
    "side.hintEscStops": "esc stops",
    "notFound.session": "Session not found",
    "notFound.assistant": "Assistant not found",
    "notFound.page": "Page not found",
    "notFound.hint": "It may have been deleted, or the link is wrong.",
    "notFound.home": "Back to home",
    "dir.choose": "Choose a folder",
    "dir.parent": "Parent folder",
    "dir.path": "Folder path",
    "dir.showHidden": "Show hidden folders",
    "dir.hideHidden": "Hide hidden folders",
    "dir.folders": "Folders",
    "dir.git": "Git repository",
    "dir.empty": "No folders here",
    "dir.back": "Back",
    "dir.use": "Use this folder",
    "copy.title": "Copy manually",
    "copy.hint": "Automatic copying is unavailable. Select the text and copy it manually.",
    "copy.field": "Text to copy",
    "common.close": "Close",
    "common.cancel": "Cancel",
    "folder.titleArchive": "Archive all sessions in {name}?",
    "folder.titleDelete": "Delete all sessions in {name}?",
    "folder.scope": "{path} and every folder under it. Related sessions started elsewhere are not included.",
    "folder.counting": "Counting sessions…",
    "folder.nothingArchive": "There is nothing to archive here.",
    "folder.nothingDelete": "There is nothing to delete here.",
    "folder.automated": " ({n} of them codex exec runs, listed under Other)",
    "folder.codexDelete": "{count}{auto} will be deleted from Codex, including the Codex app and CLI. This cannot be undone.",
    "folder.codexArchive": "{count}{auto} will be archived (Archived at the bottom of the sidebar brings them back).",
    "folder.agy": "{count} will be deleted from Antigravity. This cannot be undone.",
    "folder.opencodeDelete": "{count} will be deleted from OpenCode. This cannot be undone.",
    "folder.opencodeArchive": "{count} cannot be archived: OpenCode has no archive; delete them instead.",
    "folder.dshDelete": "{count} will be deleted from DeepSeek Harness. This cannot be undone.",
    "folder.dshArchive": "{count} cannot be archived: DeepSeek Harness has no archive; delete them instead.",
    "folder.claude": "{count} will be hidden from the sidebar: Claude Code cannot archive or delete them, and their records stay as they are.",
    "folder.skipped": "{count} at work or open in another client will be skipped.",
    "folder.doneAutomated": " ({n} codex exec runs)",
    "folder.doneDeleted": "Deleted {count}{auto}. ",
    "folder.doneArchived": "Archived {count}{auto}. ",
    "folder.doneAgy": "Deleted {count}. ",
    "folder.doneOpenCode": "Deleted {count} from OpenCode. ",
    "folder.doneDsh": "Deleted {count} from DeepSeek Harness. ",
    "folder.doneHid": "Hid {count}. ",
    "folder.doneSkipped": "Skipped {count} at work or in another client.",
    "folder.nothingChanged": "Nothing changed.",
    "folder.failedDelete": "{count} could not be deleted:",
    "folder.failedArchive": "{count} could not be archived:",
    "folder.more": "and {n} more",
    "folder.archive": "Archive",
    "folder.delete": "Delete",
    "folder.archiving": "Archiving…",
    "folder.deleting": "Deleting…",
    "unit.codex": "Codex session",
    "unit.agy": "Antigravity session",
    "unit.opencode": "OpenCode session",
    "unit.dsh": "DeepSeek session",
    "unit.claude": "Claude session",
    "unit.session": "session",
    "settings.title": "Settings",
    "settings.close": "Close settings",
    "settings.discardConfirm": "Discard the settings you haven't saved?",
    "settings.notSaved": "Not saved",
    "settings.notSavedAria": "(not saved)",
    "settings.tab.general": "General",
    "settings.tab.agents": "Agents",
    "settings.tab.assistants": "Assistants",
    "settings.tab.routines": "Routines",
    "settings.tab.usage": "Usage",
    "settings.tab.access": "Access & security",
    "settings.tab.about": "About",
    "general.appearance": "Appearance",
    "general.remembered": "Remembered in this browser.",
    "general.notifications": "Notifications and suggestions",
    "general.computer": "This computer",
    "general.computerHint": "The computer Agent Workbench runs on, while it runs. Off by default.",
  },
  zh: {
    "appearance.mode": "模式",
    "appearance.theme": "主题",
    "appearance.language": "界面语言",
    "mode.system": "跟随系统",
    "mode.light": "浅色",
    "mode.dark": "深色",
    "side.title": "侧边对话",
    "side.new": "新建侧边对话",
    "side.newBlocked": "请先关闭进行中的侧边对话，再新建",
    "side.refresh": "刷新历史",
    "side.close": "关闭侧边对话",
    "side.closeTitle": "关闭侧边对话并释放…",
    "side.hide": "隐藏侧边对话",
    "side.hideTitle": "隐藏侧边对话（Esc），它会继续运行",
    "side.history": "侧边对话历史",
    "side.none": "暂无侧边对话",
    "side.readOnly": "只读",
    "side.live": "进行中",
    "side.empty": "在不打断主任务的情况下随时提问。",
    "files.up": "上一级文件夹",
    "files.workdir": "工作目录",
    "files.refresh": "刷新文件",
    "files.emptyDir": "此目录中没有文件",
    "files.noSession": "选择一个会话以浏览输出",
    "files.actions": "操作",
    "files.download": "下载",
    "files.copyPath": "复制路径",
    "files.copied": "已复制",
    "files.reveal": "在系统文件管理器中打开",
    "side.status.idle": "空闲",
    "side.status.running": "运行中",
    "side.status.closing": "正在关闭",
    "side.status.closed": "已关闭",
    "side.status.interrupted": "已中断",
    "side.status.cleanup_failed": "清理失败",
    "side.readOnlyRecord": "只读记录",
    "side.question": "侧边提问",
    "side.stop": "停止侧边回答",
    "side.stopTitle": "停止回答并重新提问",
    "side.closeAsk": "关闭侧边对话？",
    "side.draftDiscarded": "未发送的草稿将被丢弃。",
    "side.connInterrupted": "侧边对话连接中断，正在重连…",
    "side.placeholderSteer": "引导 Codex 的回答…",
    "side.placeholderAsk": "提一个侧边问题…",
    "side.placeholderWait": "写下你的下一个问题；停止回答或等待它完成…",
    "side.ariaSteer": "引导侧边回答",
    "side.ariaSend": "发送侧边问题",
    "side.titleSteer": "引导（Enter）",
    "side.titleSend": "发送（Enter）",
    "side.titleWait": "停止回答或等待它完成",
    "side.hintRunning": "↵ 发送 · ⇧↵ / Alt↵ 换行 · esc 停止",
    "side.hintIdle": "↵ 发送 · ⇧↵ / Alt↵ 换行 · esc 隐藏",
    "side.retryCleanup": "重试清理",
    "side.closeBody": "停止这个侧边对话并释放其资源？对话记录会作为只读记录保留在这里。若想让它继续运行，请改为隐藏面板。主对话不受影响。",
    "side.closeRelease": "关闭并释放资源",
    "side.hintReleasing": "正在释放资源",
    "side.hintEscStops": "esc 停止",
    "notFound.session": "未找到会话",
    "notFound.assistant": "未找到助手",
    "notFound.page": "未找到页面",
    "notFound.hint": "它可能已被删除，或链接有误。",
    "notFound.home": "返回首页",
    "dir.choose": "选择文件夹",
    "dir.parent": "上一级文件夹",
    "dir.path": "文件夹路径",
    "dir.showHidden": "显示隐藏文件夹",
    "dir.hideHidden": "隐藏隐藏文件夹",
    "dir.folders": "文件夹",
    "dir.git": "Git 仓库",
    "dir.empty": "这里没有文件夹",
    "dir.back": "返回",
    "dir.use": "使用此文件夹",
    "copy.title": "手动复制",
    "copy.hint": "无法自动复制。请选中文本后手动复制。",
    "copy.field": "待复制的文本",
    "common.close": "关闭",
    "common.cancel": "取消",
    "folder.titleArchive": "归档 {name} 中的所有会话？",
    "folder.titleDelete": "删除 {name} 中的所有会话？",
    "folder.scope": "{path} 及其下所有文件夹。在其他位置启动的相关会话不包括在内。",
    "folder.counting": "正在统计会话…",
    "folder.nothingArchive": "这里没有可归档的内容。",
    "folder.nothingDelete": "这里没有可删除的内容。",
    "folder.automated": "（其中 {n} 个是 codex exec 运行，列在“其他”下）",
    "folder.codexDelete": "{count}{auto}将从 Codex 中删除，包括 Codex 应用和 CLI。此操作无法撤销。",
    "folder.codexArchive": "{count}{auto}将被归档（可在侧边栏底部的“已归档”中恢复）。",
    "folder.agy": "{count}将从 Antigravity 中删除。此操作无法撤销。",
    "folder.opencodeDelete": "{count}将从 OpenCode 中删除。此操作无法撤销。",
    "folder.opencodeArchive": "{count}无法归档：OpenCode 没有归档功能，请改用删除。",
    "folder.dshDelete": "{count}将从 DeepSeek Harness 中删除。此操作无法撤销。",
    "folder.dshArchive": "{count}无法归档：DeepSeek Harness 没有归档功能，请改用删除。",
    "folder.claude": "{count}将从侧边栏隐藏：Claude Code 无法归档或删除它们，其记录保持不变。",
    "folder.skipped": "将跳过 {count}（正在运行或在其他客户端中打开）。",
    "folder.doneAutomated": "（{n} 个 codex exec 运行）",
    "folder.doneDeleted": "已删除 {count}{auto}。",
    "folder.doneArchived": "已归档 {count}{auto}。",
    "folder.doneAgy": "已删除 {count}。",
    "folder.doneOpenCode": "已从 OpenCode 删除 {count}。",
    "folder.doneDsh": "已从 DeepSeek Harness 删除 {count}。",
    "folder.doneHid": "已隐藏 {count}。",
    "folder.doneSkipped": "已跳过 {count}（正在运行或在其他客户端中）。",
    "folder.nothingChanged": "没有任何更改。",
    "folder.failedDelete": "{count}无法删除：",
    "folder.failedArchive": "{count}无法归档：",
    "folder.more": "以及另外 {n} 个",
    "folder.archive": "归档",
    "folder.delete": "删除",
    "folder.archiving": "正在归档…",
    "folder.deleting": "正在删除…",
    "unit.codex": "个 Codex 会话",
    "unit.agy": "个 Antigravity 会话",
    "unit.opencode": "个 OpenCode 会话",
    "unit.dsh": "个 DeepSeek 会话",
    "unit.claude": "个 Claude 会话",
    "unit.session": "个会话",
    "settings.title": "设置",
    "settings.close": "关闭设置",
    "settings.discardConfirm": "放弃尚未保存的设置？",
    "settings.notSaved": "未保存",
    "settings.notSavedAria": "（未保存）",
    "settings.tab.general": "通用",
    "settings.tab.agents": "代理",
    "settings.tab.assistants": "助手",
    "settings.tab.routines": "例行任务",
    "settings.tab.usage": "用量",
    "settings.tab.access": "访问与安全",
    "settings.tab.about": "关于",
    "general.appearance": "外观",
    "general.remembered": "保存在当前浏览器中。",
    "general.notifications": "通知与建议",
    "general.computer": "此电脑",
    "general.computerHint": "Agent Workbench 运行时所在的电脑。默认关闭。",
  },
} as const;

const PARTS = [
  settingsPart,
  appPart,
  sidebarPart,
  composerPart,
  transcriptPart,
  approvalPart,
  assistantsPart,
  routinesPart,
  previewPart,
  mediaPart,
  libPart,
  themesPart,
  wikiPart,
  workPart,
];

export const STRINGS = {
  en: Object.assign({}, BASE_STRINGS.en, ...PARTS.map((p) => p.en)),
  zh: Object.assign({}, BASE_STRINGS.zh, ...PARTS.map((p) => p.zh)),
} as Record<UiLanguage, Record<string, string>>;

export type StringKey = keyof (typeof BASE_STRINGS)["en"] | string;
export type Vars = Record<string, string | number>;

// Replaces {name} placeholders; unknown ones are left as they are.
const fill = (s: string, v?: Vars) =>
  v ? s.replace(/\{(\w+)\}/g, (m, k) => (k in v ? String(v[k]) : m)) : s;

function initial(): UiLanguage {
  const v = localStorage.getItem(KEY);
  if (v === "en" || v === "zh") return v;
  // Default to Simplified Chinese unless the browser has a saved choice.
  return "zh";
}

// Without a provider (tests, static renders) English is used, so assertions
// written against the upstream strings keep working.
const Context = createContext({
  uiLanguage: "en" as UiLanguage,
  setUiLanguage: (_v: UiLanguage) => {},
  t: (k: StringKey, v?: Vars) => fill(String(STRINGS.en[k] ?? k), v),
});

export function I18nProvider({ children }: { children: React.ReactNode }) {
  const [uiLanguage, set] = useState<UiLanguage>(initial);
  useEffect(() => {
    document.documentElement.lang = uiLanguage === "zh" ? "zh-CN" : "en";
  }, [uiLanguage]);
  return (
    <Context.Provider
      value={{
        uiLanguage,
        setUiLanguage: (v) => {
          localStorage.setItem(KEY, v);
          set(v);
        },
        t: (k, v) => fill(String(STRINGS[uiLanguage][k] ?? STRINGS.en[k] ?? k), v),
      }}
    >
      {children}
    </Context.Provider>
  );
}

export const useI18n = () => useContext(Context);
