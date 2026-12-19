// i18n keys for the approval module (en/zh). Added by the localization work.
export const approvalPart = {
  en: {
    "approval.choices": "Choices",

    // Claude plan choices (ApprovalCard.planChoices)
    "approval.plan.auto": "Yes, and use auto mode",
    "approval.plan.autoHint": "Claude decides what is safe to run",
    "approval.plan.acceptEdits": "Yes, auto-accept edits",
    "approval.plan.acceptEditsHint": "edits apply; commands still ask",
    "approval.plan.manual": "Yes, manually approve edits",
    "approval.plan.manualHint": "every edit asks",
    "approval.plan.no": "No, keep planning",
    "approval.plan.noHint": "tell Claude what to change",

    // Codex permission items (ApprovalCard.permissionItems)
    "approval.permissions.network": "Network access",
    "approval.permissions.root": "the whole file system",
    "approval.permissions.minimal": "system files",
    "approval.permissions.projectRoots": "the project",
    "approval.permissions.tmpdir": "the temporary directory",
    "approval.permissions.writeWhere": "Write {where}",
    "approval.permissions.readWhere": "Read {where}",
    "approval.permissions.noAccessWhere": "No access to {where}",
    "approval.permissions.more": "More access",

    // Subagent source
    "approval.subagent.from": "From subagent",

    // Question form
    "approval.question.otherAria": "Other answer for {question}",
    "approval.question.other": "Other…",
    "approval.question.yourAnswer": "Your answer",
    "approval.question.noteFor": "Note for your answer to {question}",
    "approval.question.addNote": "Add a note (optional)",
    "approval.question.pickToNote": "Pick an option to add a note",
    "approval.question.submit": "Submit answers",

    // Approval options
    "approval.option.yes": "Yes",
    "approval.option.yesThisTurn": "Yes, for this turn",
    "approval.option.yesThisSession": "Yes, for this session",
    "approval.option.yesSession": "Yes, and don't ask again this session",
    "approval.option.alwaysAllow": "Yes, and always allow this",
    "approval.option.alwaysAllowHint":
      "adds this exact request to your standing approvals",
    "approval.option.no": "No",
    "approval.option.noHint": "tell the agent what to do instead",
    "approval.option.noPermissionsHint": "Codex continues without it",
    "approval.option.interruptTurn": "Interrupt turn",
    "approval.option.decline": "Decline",
    "approval.option.deny": "Deny",

    // Card titles
    "approval.title.questions": "The agent has questions",
    "approval.title.plan": "Ready to code?",
    "approval.title.allowTool": "Allow {tool}?",
    "approval.title.permissions": "Allow more access?",
    "approval.title.elicitation": "{server} needs input",
    "approval.mcpServer": "An MCP server",
    "approval.title.unknown": "The agent needs a response",

    // Feedback and keyboard hints
    "approval.feedback.aria": "Feedback for the agent",
    "approval.feedback.planPlaceholder":
      "Optional: what should change in the plan? Enter to send",
    "approval.feedback.placeholder":
      "Optional: what should the agent do instead? Enter to send",
    "approval.keys":
      "↑↓ select · 1–{count} choose · Enter confirm · Esc deny",
    "approval.nativeRequest": "Native request",
    "approval.answers.note": "Note: {note}",
    "approval.declineMessage": "User declined to answer",

    // Elicitation form
    "approval.elicitation.done": "Done",
    "approval.elicitation.continueWithoutOpening": "Continue without opening",
    "approval.elicitation.submit": "Submit",
    "approval.elicitation.unsupported":
      "This request needs the agent's own app; decline it here, or answer it there.",
    "approval.elicitation.otherLabel": "Your own answer to {title}",
    "approval.elicitation.otherPlaceholderMulti": "Add your own answer…",
    "approval.elicitation.otherPlaceholder": "Or type your own answer…",
    "approval.elicitation.answersLeftOne": "1 answer left",
    "approval.elicitation.answersLeft": "{count} answers left",
    "approval.preview.has": "Has a preview",
    "approval.preview.title": "Preview",
    "approval.preview.header": "Preview · {label}",
  },
  zh: {
    "approval.choices": "选项",

    // Claude plan choices
    "approval.plan.auto": "是，使用自动模式",
    "approval.plan.autoHint": "由 Claude 判断哪些操作可以安全运行",
    "approval.plan.acceptEdits": "是，自动接受编辑",
    "approval.plan.acceptEditsHint": "编辑会直接应用；命令仍需询问",
    "approval.plan.manual": "是，手动批准编辑",
    "approval.plan.manualHint": "每次编辑都需要询问",
    "approval.plan.no": "否，继续规划",
    "approval.plan.noHint": "告诉 Claude 要改什么",

    // Codex permission items
    "approval.permissions.network": "网络访问",
    "approval.permissions.root": "整个文件系统",
    "approval.permissions.minimal": "系统文件",
    "approval.permissions.projectRoots": "项目",
    "approval.permissions.tmpdir": "临时目录",
    "approval.permissions.writeWhere": "写入 {where}",
    "approval.permissions.readWhere": "读取 {where}",
    "approval.permissions.noAccessWhere": "无权访问 {where}",
    "approval.permissions.more": "更多访问权限",

    // Subagent source
    "approval.subagent.from": "来自子代理",

    // Question form
    "approval.question.otherAria": "{question} 的其他回答",
    "approval.question.other": "其他…",
    "approval.question.yourAnswer": "你的回答",
    "approval.question.noteFor": "对 {question} 回答的备注",
    "approval.question.addNote": "添加备注（可选）",
    "approval.question.pickToNote": "选择一项以添加备注",
    "approval.question.submit": "提交回答",

    // Approval options
    "approval.option.yes": "是",
    "approval.option.yesThisTurn": "是，仅本轮",
    "approval.option.yesThisSession": "是，本会话内",
    "approval.option.yesSession": "是，本会话内不再询问",
    "approval.option.alwaysAllow": "是，并始终允许此操作",
    "approval.option.alwaysAllowHint": "将此确切请求加入长期批准",
    "approval.option.no": "否",
    "approval.option.noHint": "告诉代理改为做什么",
    "approval.option.noPermissionsHint": "Codex 将在没有该权限的情况下继续",
    "approval.option.interruptTurn": "中断本轮",
    "approval.option.decline": "拒绝",
    "approval.option.deny": "拒绝",

    // Card titles
    "approval.title.questions": "代理有问题",
    "approval.title.plan": "准备开始编码？",
    "approval.title.allowTool": "允许 {tool}？",
    "approval.title.permissions": "允许更多访问权限？",
    "approval.title.elicitation": "{server} 需要输入",
    "approval.mcpServer": "一个 MCP 服务器",
    "approval.title.unknown": "代理需要回应",

    // Feedback and keyboard hints
    "approval.feedback.aria": "给代理的反馈",
    "approval.feedback.planPlaceholder":
      "可选：计划中应修改什么？按 Enter 发送",
    "approval.feedback.placeholder":
      "可选：代理应该改做什么？按 Enter 发送",
    "approval.keys": "↑↓ 选择 · 1–{count} 确认选项 · Enter 确认 · Esc 拒绝",
    "approval.nativeRequest": "原始请求",
    "approval.answers.note": "备注：{note}",
    "approval.declineMessage": "用户拒绝回答",

    // Elicitation form
    "approval.elicitation.done": "完成",
    "approval.elicitation.continueWithoutOpening": "不打开，继续",
    "approval.elicitation.submit": "提交",
    "approval.elicitation.unsupported":
      "此请求需要代理自己的应用；你可以在这里拒绝，或在那边回答。",
    "approval.elicitation.otherLabel": "你对 {title} 的补充回答",
    "approval.elicitation.otherPlaceholderMulti": "添加你自己的回答…",
    "approval.elicitation.otherPlaceholder": "或输入你自己的回答…",
    "approval.elicitation.answersLeftOne": "还差 1 个回答",
    "approval.elicitation.answersLeft": "还差 {count} 个回答",
    "approval.preview.has": "有预览",
    "approval.preview.title": "预览",
    "approval.preview.header": "预览 · {label}",
  },
} as const;
