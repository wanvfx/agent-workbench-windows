# Adds the i18n entries a translation pass introduced in the source but not yet
# in the message tables, in both languages. Idempotent: an entry already
# present is left as it is, so it can be run again after a partial pass.
#
# Run: py -3 scripts/fill-i18n.py
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
I18N = ROOT / "web" / "src" / "i18n"

# key: (English, Simplified Chinese)
NEW: dict[str, tuple[str, str]] = {
    # App.tsx
    "app.assistantNewSessionEach": ("Assistant · a new session each time", "助手 · 每次请求新建会话"),
    "app.assistantOneConversation": ("Assistant · one ongoing conversation", "助手 · 一个持续的对话"),
    "app.closeSideChatConfirm": (
        "This will close the active side chat and release its resources. Its transcript will remain read-only. Continue?",
        "这将关闭当前的侧聊并释放其资源。它的记录会保留为只读。继续吗？",
    ),
    "app.sessionGone": ("a session that is gone", "一个已不存在的会话"),
    "app.sideChatCleanupFailed": ("Side chat cleanup did not finish", "侧聊清理未完成"),

    # approval/ApprovalCard.tsx, Choices.tsx, ElicitationForm.tsx
    "approval.addNote": ("Add a note (optional)", "添加备注（可选）"),
    "approval.allowTool": ("Allow {tool}?", "允许 {tool}？"),
    "approval.alwaysAllow": ("Yes, and always allow this", "是，并始终允许此操作"),
    "approval.alwaysAllowHint": (
        "adds this exact request to your standing approvals",
        "把这次请求加入你的长期批准",
    ),
    "approval.answerPlaceholder": ("Your answer", "你的回答"),
    "approval.choices": ("Choices", "选项"),
    "approval.codexContinues": ("Codex continues without it", "Codex 会在没有它的情况下继续"),
    "approval.continueWithoutOpening": ("Continue without opening", "不打开，直接继续"),
    "approval.decline": ("Decline", "拒绝"),
    "approval.declinedToAnswer": ("User declined to answer", "用户拒绝回答"),
    "approval.denyFeedback": (
        "Optional: what should the agent do instead? Enter to send",
        "可选：智能体应该改做什么？回车发送",
    ),
    "approval.denyHint": ("tell the agent what to do instead", "告诉智能体改做什么"),
    "approval.done": ("Done", "完成"),
    "approval.dontAskAgain": ("Yes, and don't ask again this session", "是，本次会话不再询问"),
    "approval.elicitationServer": ("An MCP server", "一个 MCP 服务器"),
    "approval.elicitationTitle": ("{server} needs input", "{server} 需要输入"),
    "approval.feedbackLabel": ("Feedback for the agent", "给智能体的反馈"),
    "approval.forThisSession": ("Yes, for this session", "是，本次会话"),
    "approval.forThisTurn": ("Yes, for this turn", "是，本次回合"),
    "approval.fromSubagent": ("From subagent", "来自子代理"),
    "approval.interruptTurn": ("Interrupt turn", "中断回合"),
    "approval.keysHint": (
        "↑↓ select · 1–{count} choose · Enter confirm · Esc deny",
        "↑↓ 选择 · 1–{count} 选中 · Enter 确认 · Esc 拒绝",
    ),
    "approval.moreAccess": ("More access", "更多访问权限"),
    "approval.moreAccessTitle": ("Allow more access?", "允许更多访问权限？"),
    "approval.nativeRequest": ("Native request", "原生请求"),
    "approval.networkAccess": ("Network access", "网络访问"),
    "approval.no": ("No", "否"),
    "approval.noAccessTo": ("No access to {path}", "无权访问 {path}"),
    "approval.noteLabel": ("Note for your answer to {question}", "针对 {question} 的回答备注"),
    "approval.noteNeedsOption": ("Pick an option to add a note", "先选一个选项才能加备注"),
    "approval.openTranscript": ("Open the subagent's transcript", "打开子代理的记录"),
    "approval.otherAnswerLabel": ("Other answer for {question}", "{question} 的其他回答"),
    "approval.otherPlaceholder": ("Other…", "其他…"),
    "approval.planAcceptEdits": ("Yes, auto-accept edits", "是，自动接受编辑"),
    "approval.planAcceptEditsHint": ("edits apply; commands still ask", "编辑直接生效；命令仍会询问"),
    "approval.planAuto": ("Yes, and use auto mode", "是，并使用自动模式"),
    "approval.planAutoHint": ("Claude decides what is safe to run", "由 Claude 判断哪些操作可以安全执行"),
    "approval.planFeedback": (
        "Optional: what should change in the plan? Enter to send",
        "可选：计划应该改什么？回车发送",
    ),
    "approval.planKeep": ("No, keep planning", "否，继续规划"),
    "approval.planKeepHint": ("tell Claude what to change", "告诉 Claude 要改什么"),
    "approval.planManual": ("Yes, manually approve edits", "是，手动批准每次编辑"),
    "approval.planManualHint": ("every edit asks", "每次编辑都会询问"),
    "approval.planTitle": ("Ready to code?", "准备开始编码？"),
    "approval.project": ("the project", "项目目录"),
    "approval.questionsTitle": ("The agent has questions", "智能体有问题"),
    "approval.readFrom": ("Read {path}", "读取 {path}"),
    "approval.responseTitle": ("The agent needs a response", "智能体需要回复"),
    "approval.submit": ("Submit", "提交"),
    "approval.submitAnswers": ("Submit answers", "提交回答"),
    "approval.systemFiles": ("system files", "系统文件"),
    "approval.tempDirectory": ("the temporary directory", "临时目录"),
    "approval.transcript": ("Transcript", "记录"),
    "approval.unsupportedNotice": (
        "This request needs the agent's own app; decline it here, or answer it there.",
        "此请求需要在智能体自己的应用中处理；请在此拒绝，或到那边回答。",
    ),
    "approval.wholeFileSystem": ("the whole file system", "整个文件系统"),
    "approval.writeTo": ("Write {path}", "写入 {path}"),
    "approval.yes": ("Yes", "是"),

    # composer/Composer.tsx, AttachmentStrip.tsx
    "composer.askThrough": ("Ask through this session:", "通过此会话询问："),
    "composer.directWithImages": (
        "Images and files go with a message to this session: send them without %name.",
        "图片和文件会随消息发给此会话：请不带 %name 直接发送。",
    ),
    "composer.hint": ("↵ send · ⇧↵ / Alt↵ new line", "↵ 发送 · ⇧↵ / Alt↵ 换行"),
    "composer.hintRunning": (
        "↵ steer · queue button sends after this turn · esc interrupt",
        "↵ 引导 · 队列按钮在当前回合结束后发送 · esc 中断",
    ),
    "composer.hintSuggestion": (
        "tab use suggestion · ↵ send · ⇧↵ / Alt↵ new line",
        "tab 采用建议 · ↵ 发送 · ⇧↵ / Alt↵ 换行",
    ),
    "composer.imagesInMessage": ("Images in this message", "本消息中的图片"),
    "composer.inputLabel": ("Task", "任务"),
    "composer.interrupt": ("Interrupt turn", "中断回合"),
    "composer.interruptTitle": ("Interrupt (Esc)", "中断（Esc）"),
    "composer.keepCurrent": ("Keep current", "保留当前"),
    "composer.open": ("Open", "打开"),
    "composer.placeholderArchived": ("Archived · unarchive to continue", "已归档 · 取消归档后可继续"),
    "composer.placeholderEmpty": (
        "Describe a task or continue this conversation…",
        "描述一个任务，或继续这段对话…",
    ),
    "composer.placeholderReadOnly": ("Active in another client · read only", "正在另一个客户端中活动 · 只读"),
    "composer.placeholderRecordMissing": (
        "This conversation's record is gone · it cannot continue",
        "此对话的记录已丢失 · 无法继续",
    ),
    "composer.placeholderRunning": ("Steer this turn — Enter sends it now", "引导当前回合 — 回车立即发送"),
    "composer.placeholderSubagent": (
        "Subagent transcript · read only; continue in the parent session",
        "子代理记录 · 只读；请在父会话中继续",
    ),
    "composer.queueLabel": ("Queue message", "排队消息"),
    "composer.queueTitle": ("Queue: send when this turn ends", "排队：本回合结束后发送"),
    "composer.removeTarget": ("Remove {name}", "移除 {name}"),
    "composer.replaceGoal": ("Replace goal", "替换目标"),
    "composer.replaceGoalQuestion": ("Replace the current goal {objective}?", "替换当前目标 {objective}？"),
    "composer.sendLabel": ("Send message", "发送消息"),
    "composer.sendThere": ("Send there, not here:", "发到那边，不是这里："),
    "composer.sendTitle": ("Send (Enter)", "发送（回车）"),
    "composer.steerLabel": ("Steer: send into this turn", "引导：发送到当前回合"),
    "composer.steerTitle": ("Steer: send into this turn now (Enter)", "引导：立即发送到当前回合（回车）"),
    "composer.suggestionHint": ("Suggested next message; Tab fills it in.", "建议的下一条消息；按 Tab 填入。"),
    "composer.useSuggestion": ("Use the suggestion", "采用建议"),
    "composer.useSuggestionTitle": ("Use this suggestion (Tab)", "采用这条建议（Tab）"),

    # components/settings/AboutTab.tsx, SettingsDialog.tsx
    "settings.address": ("Address", "地址"),
    "settings.agentFeatures": ("{name} features", "{name} 功能"),
    "settings.agentHome": ("Home: {path}{source}", "家目录：{path}{source}"),
    "settings.checkUpdates": ("Check for updates", "检查更新"),
    "settings.close": ("Close settings", "关闭设置"),
    "settings.copied": ("Copied", "已复制"),
    "settings.copy": ("Copy", "复制"),
    "settings.dataDirectory": ("Data directory", "数据目录"),
    "settings.devBuild": ("A development build; the latest release is {version}.", "这是开发版本；最新发布是 {version}。"),
    "settings.discardConfirm": ("Discard the settings you haven't saved?", "放弃尚未保存的设置？"),
    "settings.engines": ("Engines", "引擎"),
    "settings.featureHookEvents": ("Hook events", "钩子事件"),
    "settings.featurePromptSuggestions": ("Prompt suggestions", "提示建议"),
    "settings.homeChosenInSettings": (" (chosen in Settings)", "（在设置中选择）"),
    "settings.homeFromEnvironment": (" (from the environment)", "（来自环境变量）"),
    "settings.installAndRestart": ("Install and restart", "安装并重启"),
    "settings.instance": ("Instance", "实例"),
    "settings.latestRelease": ("You have the latest release.", "你已经在使用最新版本。"),
    "settings.loading": ("Loading…", "加载中…"),
    "settings.needsNewer": ("needs a newer {name}", "需要更新的 {name}"),
    "settings.notFound": ("Not found", "未找到"),
    "settings.notSaved": ("Not saved", "未保存"),
    "settings.notSavedAria": ("(not saved)", "（未保存）"),
    "settings.platform": ("Platform", "平台"),
    "settings.programChosen": ("Program chosen in Settings.", "在设置中选择的程序。"),
    "settings.releaseNotes": ("Release notes", "发布说明"),
    "settings.runningFor": ("Running for", "运行时长"),
    "settings.startAtLogin": ("Start at login", "登录时启动"),
    "settings.updateAvailable": ("{version} is available", "{version} 已发布"),
    "settings.updateBlocked": ("Not from here: {reason}.", "无法从此处更新：{reason}。"),
    "settings.versionUnknown": ("version unknown", "版本未知"),
    "settings.webBuild": ("Web build", "Web 构建"),
}


def main() -> int:
    en_path = I18N / "en.json"
    zh_path = I18N / "zh-Hans.json"
    en = json.loads(en_path.read_text(encoding="utf-8"))
    zh = json.loads(zh_path.read_text(encoding="utf-8"))
    added = 0
    for key, (eng, chs) in NEW.items():
        if key not in en:
            en[key] = eng
            added += 1
        if key not in zh:
            zh[key] = chs
    for path, data in ((en_path, en), (zh_path, zh)):
        path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(f"added {added} English entries; en={len(en)} zh={len(zh)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
