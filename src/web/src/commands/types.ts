// The web view of the command system, mirroring Core's CommandCatalog JSON. The host injects the catalog +
// resolved keybindings before navigation and publishes commands.catalog on a keybindings.json edit.
// Commands are declared in Core; the web binds handlers and resolves keydowns. See docs/specs/commands.md.

export type CommandLocation = "web" | "core";
export type CommandOwner = "backend" | "client";

/** One command in the catalog. */
export interface CommandInfo {
  id: string;
  title: string;
  runsIn: CommandLocation;
  /** The connected host that owns execution, metadata, and keybindings. */
  owner?: CommandOwner;
  /** FIFO lane for commands that mutate the same state. */
  executionLane: string;
  /** Message-bus endpoint that owns backend Core execution. */
  scope: "session" | "host";
  category?: string;
  description: string;
  aliases: string[];
  showInPalette: boolean;
  when?: string;
  /** JSON-Schema properties map for the command's args (informational). */
  argsSchema?: Record<string, unknown>;
  /** The keys this command is currently bound to (raw, e.g. "$mod+1"; the UI formats them). */
  keys: string[];
}

/**
 * The outcome of running a command, returned by the message-bus request (or synthesized locally for a
 * web-run command). `data` is an optional command-specific payload. Mirrors Core's
 * `CommandResult`. See docs/specs/command-responses.md.
 */
export interface CommandResult {
  ok: boolean;
  message?: string;
  error?: string;
  data?: unknown;
  /** A persistent error toast owned by the addressed operation. */
  errorToastKey?: string;
  /** The user declined a confirmation the command needed; nothing failed. */
  cancelled?: boolean;
}

/** One effective key binding after merging defaults with the user file. */
export interface ResolvedKeybinding {
  key: string;
  command: string;
  args?: unknown;
  when?: string;
  /** This binding belongs to the active modal rather than the obscured session. */
  activeInModal?: boolean;
  /**
   * An OS-level global hotkey: the host registers it (so it fires even when unfocused) and the web keydown
   * resolver skips it. See keybindings.ts.
   */
  global?: boolean;
}

/** Built-in command ids (kept in sync with CoreCommands.cs) so call sites avoid magic strings. */
export const CommandIds = {
  focusPaneByIndex: "weavie.pane.focusByIndex",
  toggleFullscreenPane: "weavie.pane.toggleFullscreen",
  toggleFileBrowser: "weavie.view.toggleFileBrowser",
  filterFileBrowser: "weavie.files.filter",
  reloadFileList: "weavie.files.reloadList",
  dockFileBrowser: "weavie.view.dockFileBrowser",
  dockSearch: "weavie.view.dockSearch",
  closeFloatingPanel: "weavie.view.closeFloatingPanel",
  closeToolPanel: "weavie.view.closeToolPanel",
  focusOmnibarFiles: "weavie.omnibar.focusFiles",
  focusOmnibarCommands: "weavie.omnibar.focusCommands",
  openFileByPath: "weavie.omnibar.openPath",
  goToSymbol: "weavie.omnibar.goToSymbol",
  goToWorkspaceSymbol: "weavie.omnibar.goToWorkspaceSymbol",
  findInFiles: "weavie.search.findInFiles",
  searchToggleMatchCase: "weavie.search.toggleMatchCase",
  searchToggleWholeWord: "weavie.search.toggleWholeWord",
  searchToggleRegex: "weavie.search.toggleRegex",
  searchToggleGitignore: "weavie.search.toggleGitignore",
  searchNextResult: "weavie.search.nextResult",
  searchPrevResult: "weavie.search.prevResult",
  reopenTerminal: "weavie.terminal.reopen",
  newTerminal: "weavie.terminal.new",
  closeTerminal: "weavie.terminal.close",
  closeTerminalPrompt: "weavie.terminal.closePrompt",
  nextTerminalTab: "weavie.terminal.nextTab",
  prevTerminalTab: "weavie.terminal.prevTab",
  restartAgent: "weavie.agent.restart",
  clearAgentConversation: "weavie.agent.clearConversation",
  askAgentFreshAside: "weavie.agent.askFreshAside",
  askAgentAside: "weavie.agent.askAside",
  rewindAgentConversation: "weavie.agent.rewind",
  reloadAgentHistory: "weavie.agent.reloadHistory",
  manageAcpAgents: "weavie.agent.manageAcp",
  reloadAcpAgents: "weavie.agent.reloadAcp",
  gettingStarted: "weavie.gettingStarted.open",
  terminalCopy: "weavie.terminal.copy",
  terminalPaste: "weavie.terminal.paste",
  agentPaste: "weavie.agent.paste",
  agentSubmit: "weavie.agent.submit",
  agentInterrupt: "weavie.agent.interrupt",
  agentJumpToTurn: "weavie.agent.jumpToTurn",
  agentJumpToLatest: "weavie.agent.jumpToLatest",
  agentJumpToWorking: "weavie.agent.jumpToWorking",
  toggleAgentAside: "weavie.agent.toggleAside",
  toggleWalkthroughDetails: "weavie.walkthrough.toggleDetails",
  retryWalkthrough: "weavie.walkthrough.retry",
  stopAgentAside: "weavie.agent.stopAside",
  nextWalkthroughStop: "weavie.walkthrough.nextStop",
  previousWalkthroughStop: "weavie.walkthrough.previousStop",
  stopBackgroundTask: "weavie.agent.stopBackgroundTask",
  toggleTurnWork: "weavie.agent.toggleTurnWork",
  toggleBackgroundWork: "weavie.agent.toggleBackgroundWork",
  focusAgentStrip: "weavie.agent.focusStrip",
  openAgentCard: "weavie.agent.openCard",
  openBackgroundItem: "weavie.agent.openBackgroundItem",
  stopScript: "weavie.script.stop",
  showScripts: "weavie.script.show",
  openScript: "weavie.script.open",
  showScriptLibrary: "weavie.script.library",
  previousAgentFinding: "weavie.agent.previousFinding",
  nextAgentFinding: "weavie.agent.nextFinding",
  focusAgentFinding: "weavie.agent.focusFinding",
  playAgentFinding: "weavie.agent.playFinding",
  playAgentResults: "weavie.agent.playResults",
  notePlayWithoutPlainLanguage: "weavie.agent.notePlayWithoutPlainLanguage",
  enablePlainLanguageFindings: "weavie.agent.enablePlainLanguageFindings",
  openFindingActivity: "weavie.agent.findingActivity",
  peekAgentFinding: "weavie.agent.peekFinding",
  resizeFindingPeek: "weavie.agent.resizeFindingPeek",
  showAgentFinding: "weavie.agent.showFinding",
  revealWorkflowStage: "weavie.workflow.revealStage",
  toggleAgentToolOutput: "weavie.agent.toggleToolOutput",
  viewAgentImage: "weavie.agent.viewImage",
  toggleAgentMermaidPreview: "weavie.agent.toggleMermaidPreview",
  askAgentAboutLine: "weavie.agent.askAboutLine",
  commentAgentSelection: "weavie.agent.commentSelection",
  attachAgentSelection: "weavie.agent.attachSelection",
  sendAgentSelectionComment: "weavie.agent.sendSelectionComment",
  addAgentSelectionComment: "weavie.agent.addSelectionComment",
  dismissInlineReplies: "weavie.agent.dismissInlineReplies",
  dismissInlineReply: "weavie.agent.dismissInlineReply",
  toggleInlineReply: "weavie.agent.toggleInlineReply",
  resizeInlineReply: "weavie.agent.resizeInlineReply",
  replyToInlineReply: "weavie.agent.replyToInlineReply",
  readAgentTable: "weavie.agent.readTable",
  showAgentTableSheet: "weavie.agent.showTableSheet",
  inspectAgentTable: "weavie.agent.inspectTable",
  clearAgentTableFilters: "weavie.agent.clearTableFilters",
  showAgentTableRow: "weavie.agent.showTableRow",
  attachAgentBlock: "weavie.agent.attachBlock",
  commentAgentFinding: "weavie.agent.commentFinding",
  copyAgentCodeBlock: "weavie.agent.copyCodeBlock",
  openAgentPlan: "weavie.agent.openPlan",
  togglePlanMode: "weavie.agent.togglePlanMode",
  selectModel: "weavie.agent.selectModel",
  selectRole: "weavie.agent.selectRole",
  saveRole: "weavie.agent.saveRole",
  resetToRole: "weavie.agent.resetToRole",
  makeDefaultRole: "weavie.agent.makeDefault",
  applyDefault: "weavie.agent.applyDefault",
  setDefaultPermissions: "weavie.agent.setDefaultPermissions",
  selectApprovalPolicy: "weavie.agent.selectApprovalPolicy",
  selectSandbox: "weavie.agent.selectSandbox",
  selectEffort: "weavie.agent.selectEffort",
  toggleFastMode: "weavie.agent.toggleFastMode",
  agentApprove: "weavie.agent.approve",
  agentApproveForSession: "weavie.agent.approveForSession",
  agentDecline: "weavie.agent.decline",
  agentDeclineInput: "weavie.agent.declineInput",
  agentCancelInput: "weavie.agent.cancelInput",
  agentAcceptInput: "weavie.agent.acceptInput",
  agentAnswerByIndex: "weavie.agent.answerByIndex",
  agentAuthenticate: "weavie.agent.authenticate",
  terminalClear: "weavie.terminal.clear",
  editorCopy: "weavie.editor.copy",
  editorCut: "weavie.editor.cut",
  editorPaste: "weavie.editor.paste",
  editorGoToDefinition: "weavie.editor.goToDefinition",
  editorPeekDefinition: "weavie.editor.peekDefinition",
  editorGoToReferences: "weavie.editor.goToReferences",
  editorRename: "weavie.editor.rename",
  toggleWindow: "weavie.window.toggle",
  nextChange: "weavie.diff.nextChange",
  prevChange: "weavie.diff.prevChange",
  spellCorrect: "weavie.spell.correct",
  spellAddUser: "weavie.spell.addUser",
  spellAddProject: "weavie.spell.addProject",
  reviseSelection: "weavie.revise.selection",
  acceptChange: "weavie.diff.accept",
  rejectChange: "weavie.diff.reject",
  undoChange: "weavie.diff.undo",
  diffAgainst: "weavie.diff.against",
  diffAgainstParent: "weavie.diff.againstParent",
  diffAgainstBranchBase: "weavie.diff.againstBranchBase",
  diffAgainstHead: "weavie.diff.againstHead",
  toggleBlame: "weavie.git.toggleBlame",
  showBlame: "weavie.git.showBlame",
  reviewOpen: "weavie.review.open",
  reviewSwitchView: "weavie.review.switchView",
  reviewOverview: "weavie.review.overview",
  reviewShowFiles: "weavie.review.showFiles",
  reviewShowChapters: "weavie.review.showChapters",
  reviewShowChapter: "weavie.review.showChapter",
  reviewKeepChapter: "weavie.review.keepChapter",
  reviewNextChapter: "weavie.review.nextChapter",
  reviewPrevChapter: "weavie.review.prevChapter",
  reviewRebuildChapters: "weavie.review.rebuildChapters",
  reviewStopChapters: "weavie.review.stopChapters",
  reviewWalkThroughConcept: "weavie.review.walkThroughConcept",
  reviewClose: "weavie.review.close",
  reviewCheckUpdates: "weavie.review.checkUpdates",
  reviewToggleFile: "weavie.review.toggleFile",
  reviewToggleContext: "weavie.review.toggleContext",
  reviewToggleTests: "weavie.review.toggleTests",
  reviewNextFile: "weavie.review.nextFile",
  reviewPrevFile: "weavie.review.prevFile",
  reviewGoToFile: "weavie.review.goToFile",
  keepFile: "weavie.review.keepFile",
  revertFile: "weavie.review.revertFile",
  keepAll: "weavie.review.keepAll",
  undoKeep: "weavie.review.undoKeep",
  undoRevert: "weavie.review.undoRevert",
  redoReview: "weavie.review.redo",
  prComment: "weavie.pullRequest.comment",
  prSubmitComment: "weavie.pullRequest.submitComment",
  prPostCommentNow: "weavie.pullRequest.postCommentNow",
  prFinishReview: "weavie.pullRequest.finishReview",
  prDiscardReview: "weavie.pullRequest.discardReview",
  prCancelComment: "weavie.pullRequest.cancelComment",
  prToggleComments: "weavie.pullRequest.toggleComments",
  reviewNextItem: "weavie.review.nextItem",
  reviewPreviousItem: "weavie.review.previousItem",
  reviewToggleSettledItems: "weavie.review.toggleSettledItems",
  reviewHintsToggle: "weavie.reviewHints.toggle",
  reviewHintsDismiss: "weavie.reviewHints.dismiss",
  reviewHintsFix: "weavie.reviewHints.fix",
  reviewHintsFixWith: "weavie.reviewHints.fixWith",
  reviewHintsComment: "weavie.reviewHints.comment",
  reviewHintsReply: "weavie.reviewHints.reply",
  reviewHintsClose: "weavie.reviewHints.close",
  reviewHintsClear: "weavie.reviewHints.clear",
  agentFixLine: "weavie.agent.fixLine",
  closeTab: "weavie.editor.closeTab",
  nextTab: "weavie.editor.nextTab",
  prevTab: "weavie.editor.prevTab",
  closeAllTabs: "weavie.editor.closeAll",
  closeOtherTabs: "weavie.editor.closeOthers",
  closeTabsToLeft: "weavie.editor.closeToLeft",
  closeTabsToRight: "weavie.editor.closeToRight",
  togglePinTab: "weavie.editor.togglePin",
  reopenClosed: "weavie.editor.reopenClosed",
  navBack: "weavie.navigation.back",
  navForward: "weavie.navigation.forward",
  copyTabName: "weavie.editor.copyName",
  copyTabRelativePath: "weavie.editor.copyRelativePath",
  copyTabPath: "weavie.editor.copyPath",
  newFile: "weavie.editor.newFile",
  saveFile: "weavie.editor.save",
  openRecentFiles: "weavie.editor.recentFiles",
  toggleEditorPreview: "weavie.editor.togglePreview",
  previewEditBlock: "weavie.editor.previewEditBlock",
  previewFinishBlock: "weavie.editor.previewFinishBlock",
  previewShowOriginal: "weavie.editor.previewShowOriginal",
  previewHideChange: "weavie.editor.previewHideChange",
  previewChangesOnly: "weavie.editor.previewChangesOnly",
  zoomEmbed: "weavie.editor.zoomEmbed",
  rotateMedia: "weavie.editor.rotateMedia",
  toggleMediaFullscreen: "weavie.editor.toggleMediaFullscreen",
  zoomIn: "weavie.window.zoomIn",
  zoomOut: "weavie.window.zoomOut",
  resetZoom: "weavie.window.resetZoom",
  increaseFontSize: "weavie.font.increase",
  decreaseFontSize: "weavie.font.decrease",
  resetFontSize: "weavie.font.reset",
  selectTheme: "weavie.theme.select",
  selectEditorTheme: "weavie.theme.selectEditor",
  configureSuggestions: "weavie.inference.configure",
  cycleThemeMode: "weavie.theme.cycleMode",
  viewLogs: "weavie.view.logs",
  runTests: "weavie.tests.run",
  runTestsInFile: "weavie.tests.runFile",
  runTestAtCursor: "weavie.tests.runAtCursor",
  openFolder: "weavie.workspace.openFolder",
  openRemoteFolder: "weavie.workspace.openRemoteFolder",
  openRecentWorkspace: "weavie.workspace.openRecent",
  closeWindow: "weavie.window.close",
  exit: "weavie.window.exit",
  openUrl: "weavie.workspace.openUrl",
  openUrlExternal: "weavie.workspace.openUrlExternal",
  showSessions: "weavie.session.show",
  toggleSessionPanel: "weavie.session.panel",
  pinSessionPanel: "weavie.session.panelPin",
  toggleParkedSessions: "weavie.session.toggleParked",
  pasteNewSession: "weavie.session.pasteNew",
  resuggestWorkflow: "weavie.session.resuggestWorkflow",
  resuggestBranch: "weavie.session.resuggestBranch",
  submitNewSession: "weavie.session.submitNew",
  openPr: "weavie.pr.open",
  openCurrentPr: "weavie.pr.openCurrent",
  pullPullRequest: "weavie.pr.pull",
  nextSession: "weavie.session.next",
  prevSession: "weavie.session.prev",
  focusSession: "weavie.session.focus",
  selectSessionByIndex: "weavie.session.selectByIndex",
  newSession: "weavie.session.new",
  loadSession: "weavie.session.load",
  recreateSession: "weavie.session.recreate",
  reloadSession: "weavie.session.reload",
  reloadSessionPrompt: "weavie.session.reloadPrompt",
  recreateSessionPrompt: "weavie.session.recreatePrompt",
  renameSession: "weavie.session.rename",
  renameSessionPrompt: "weavie.session.renamePrompt",
  stopSetup: "weavie.session.stopSetup",
  runSetup: "weavie.session.runSetup",
  unloadSession: "weavie.session.unload",
  deleteSession: "weavie.session.delete",
  deleteSessionPrompt: "weavie.session.deletePrompt",
  connectRemoteAgent: "weavie.session.connectRemote",
  disconnectRemoteAgent: "weavie.session.disconnectRemote",
  restartForUpdate: "weavie.update.restartNow",
  checkDesktopUpdate: "weavie.desktop.checkForUpdate",
  downloadDesktopUpdate: "weavie.desktop.downloadUpdate",
  restartDesktopUpdate: "weavie.desktop.restartToUpdate",
  installDesktopUpdateOnQuit: "weavie.desktop.installUpdateOnQuit",
  openDesktopReleasePage: "weavie.desktop.openReleasePage",
  sourceOpenInBrowser: "weavie.source.openInBrowser",
  sourceEditBlock: "weavie.source.editBlock",
  sourceCommitEdit: "weavie.source.commitEdit",
  sourceCancelEdit: "weavie.source.cancelEdit",
} as const;

export const windowZoomCommands: ReadonlySet<string> = new Set([
  CommandIds.zoomIn,
  CommandIds.zoomOut,
  CommandIds.resetZoom,
]);

export const desktopUpdateCommands: ReadonlySet<string> = new Set([
  CommandIds.checkDesktopUpdate,
  CommandIds.downloadDesktopUpdate,
  CommandIds.restartDesktopUpdate,
  CommandIds.installDesktopUpdateOnQuit,
  CommandIds.openDesktopReleasePage,
]);

declare global {
  interface Window {
    /** Command catalog injected by the host before navigation; absent in plain-browser dev. */
    __WEAVIE_COMMANDS__?: CommandInfo[];
    /** Resolved keybindings injected by the host before navigation; absent in plain-browser dev. */
    __WEAVIE_KEYBINDINGS__?: ResolvedKeybinding[];
  }
}
