using System.Globalization;
using Weavie.Core.Credentials;
using Weavie.Core.Inference;

namespace Weavie.Core.Commands;

/// <summary>
/// Registers Weavie's built-in commands across both worlds and all three triggers (keybinding, palette, MCP).
/// The web binds handlers to the <see cref="CommandLocation.Web"/> ids, the host the <see cref="CommandLocation.Core"/>
/// ones. See <c>docs/specs/commands.md</c>.
/// </summary>
public static partial class CoreCommands {
	/// <summary>Downloads and selects the backend spelling dictionary.</summary>
	public const string SpellSetLocale = "weavie.spell.setLocale";
	/// <summary>Opens spelling suggestions or applies a chosen correction.</summary>
	public const string SpellCorrect = "weavie.spell.correct";
	/// <summary>Adds the current word to the user dictionary.</summary>
	public const string SpellAddUser = "weavie.spell.addUser";
	/// <summary>Adds the word at the editor cursor to the project dictionary.</summary>
	public const string SpellAddProject = "weavie.spell.addProject";
	/// <summary>Clears workspace command-picker learning.</summary>
	public const string ResetCommandLearning = "weavie.commands.resetLearning";
	private const string AgentInputExecutionLane = "weavie.agent.input";
	private const string FontExecutionLane = "weavie.font";
	private const string TestExecutionLane = "weavie.tests.execution";
	private const string ThemeExecutionLane = "weavie.theme";

	/// <summary>The pane-focus command id; bound to <c>ctrl+1..9</c> and dispatched with <c>{ "index": N }</c>.</summary>
	public const string FocusPaneByIndex = "weavie.pane.focusByIndex";

	/// <summary>Toggles fullscreen for the active pane: it fills the pane area while the session rail stays.</summary>
	public const string ToggleFullscreenPane = "weavie.pane.toggleFullscreen";

	/// <summary>Shows/hides the workspace file browser.</summary>
	public const string ToggleFileBrowser = "weavie.view.toggleFileBrowser";

	/// <summary>Opens the file browser's filename and path filter.</summary>
	public const string FilterFileBrowser = "weavie.files.filter";

	/// <summary>Downloads the session's file list again.</summary>
	public const string ReloadFileList = "weavie.files.reloadList";

	/// <summary>Toggles whether File Browser stays docked.</summary>
	public const string DockFileBrowser = "weavie.view.dockFileBrowser";
	/// <summary>Toggles whether Find in Files stays docked.</summary>
	public const string DockSearch = "weavie.view.dockSearch";
	/// <summary>Closes the foremost floating panel after local cancellation.</summary>
	public const string CloseFloatingPanel = "weavie.view.closeFloatingPanel";
	/// <summary>Hides the focused tool panel while retaining its docking preference.</summary>
	public const string CloseToolPanel = "weavie.view.closeToolPanel";

	/// <summary>Focuses the omnibar in file-search ("Go to File") mode.</summary>
	public const string FocusOmnibarFiles = "weavie.omnibar.focusFiles";

	/// <summary>Focuses the omnibar seeded with the worktree path, to open a file by typing its path.</summary>
	public const string OpenFileByPath = "weavie.omnibar.openPath";

	/// <summary>Focuses the omnibar in command-palette mode.</summary>
	public const string FocusOmnibarCommands = "weavie.omnibar.focusCommands";

	/// <summary>Focuses the omnibar in document-symbol ("Go to Symbol in File", @) mode.</summary>
	public const string GoToSymbol = "weavie.omnibar.goToSymbol";

	/// <summary>Focuses the omnibar in workspace-symbol ("Go to Symbol in Workspace", #) mode.</summary>
	public const string GoToWorkspaceSymbol = "weavie.omnibar.goToWorkspaceSymbol";

	/// <summary>Opens the project-wide content-search ("find in files") panel, seeded from the highlighted text.</summary>
	public const string FindInFiles = "weavie.search.findInFiles";

	/// <summary>Toggles the search panel's Match Case option; bound to <c>alt+c</c> while the panel is focused.</summary>
	public const string SearchToggleMatchCase = "weavie.search.toggleMatchCase";

	/// <summary>Toggles the search panel's Whole Word option; bound to <c>alt+w</c> while the panel is focused.</summary>
	public const string SearchToggleWholeWord = "weavie.search.toggleWholeWord";

	/// <summary>Toggles the search panel's Regular Expression option; bound to <c>alt+r</c> while the panel is focused.</summary>
	public const string SearchToggleRegex = "weavie.search.toggleRegex";

	/// <summary>Toggles whether the search excludes gitignored files; bound to <c>alt+g</c> while the panel is focused.</summary>
	public const string SearchToggleGitignore = "weavie.search.toggleGitignore";

	/// <summary>Jumps to the next find-in-files result (opens it in the editor); bound to <c>F4</c>.</summary>
	public const string SearchNextResult = "weavie.search.nextResult";

	/// <summary>Jumps to the previous find-in-files result (opens it in the editor); bound to <c>Shift+F4</c>.</summary>
	public const string SearchPrevResult = "weavie.search.prevResult";

	/// <summary>Reopens (restarts) an exact or primary shell terminal tab.</summary>
	public const string ReopenTerminal = "weavie.terminal.reopen";

	/// <summary>Creates a shell terminal tab in the invoking session.</summary>
	public const string NewTerminal = "weavie.terminal.new";

	/// <summary>Closes an exact shell terminal tab, optionally forcing a foreground job to stop.</summary>
	public const string CloseTerminal = "weavie.terminal.close";

	/// <summary>Interactively closes the focused shell terminal tab, confirming a foreground job.</summary>
	public const string CloseTerminalPrompt = "weavie.terminal.closePrompt";

	/// <summary>Activates the next shell terminal tab while the shell pane is focused.</summary>
	public const string NextTerminalTab = "weavie.terminal.nextTab";

	/// <summary>Activates the previous shell terminal tab while the shell pane is focused.</summary>
	public const string PrevTerminalTab = "weavie.terminal.prevTab";

	/// <summary>Restarts the Claude pane in place (recovers a crashed / crash-looped Claude).</summary>
	public const string RestartAgent = "weavie.agent.restart";

	/// <summary>Starts a fresh conversation for the active structured agent.</summary>
	public const string ClearAgentConversation = "weavie.agent.clearConversation";

	/// <summary>Reloads this page's agent history without restarting the provider.</summary>
	public const string ReloadAgentHistory = "weavie.agent.reloadHistory";

	/// <summary>Asks a context-preserving question outside the primary structured-agent transcript.</summary>
	public const string AskAgentAside = "weavie.agent.askAside";

	/// <summary>Asks an unrelated question in a fresh side conversation.</summary>
	public const string AskAgentFreshAside = "weavie.agent.askFreshAside";

	/// <summary>Rewinds the structured agent's conversation to just before a prompt.</summary>
	public const string RewindAgentConversation = "weavie.agent.rewind";

	/// <summary>Opens the ACP Registry manager.</summary>
	public const string ManageAcpAgents = "weavie.agent.manageAcp";

	/// <summary>Opens the Getting Started setup (theme, default agent, inference).</summary>
	public const string GettingStarted = "weavie.gettingStarted.open";

	/// <summary>Reloads installed and custom ACP agent definitions while the registry manager is open.</summary>
	public const string ReloadAcpAgents = "weavie.agent.reloadAcp";

	/// <summary>Applies a pending update now instead of waiting for the drain gate; ending running work needs consent.</summary>
	public const string RestartForUpdate = "weavie.update.restartNow";

	/// <summary>Looks for an update of the desktop app on the user's device.</summary>
	public const string CheckDesktopUpdate = "weavie.desktop.checkForUpdate";

	/// <summary>Downloads the update found for the desktop app on the user's device.</summary>
	public const string DownloadDesktopUpdate = "weavie.desktop.downloadUpdate";

	/// <summary>Restarts the desktop app on the user's device into its downloaded update.</summary>
	public const string RestartDesktopUpdate = "weavie.desktop.restartToUpdate";

	/// <summary>Chooses whether the desktop app on the user's device installs its update at the next quit.</summary>
	public const string InstallDesktopUpdateOnQuit = "weavie.desktop.installUpdateOnQuit";

	/// <summary>Opens the release page of the desktop app on the user's device in their browser.</summary>
	public const string OpenDesktopReleasePage = "weavie.desktop.openReleasePage";

	/// <summary>Copies the focused terminal's selection to the OS clipboard; bound to <c>Ctrl+Shift+C</c> / <c>⌘C</c>.</summary>
	public const string TerminalCopy = "weavie.terminal.copy";

	/// <summary>Pastes the OS clipboard into the focused terminal; bound to <c>Ctrl+V</c> / <c>⌘V</c>.</summary>
	public const string TerminalPaste = "weavie.terminal.paste";

	/// <summary>Pastes the local clipboard into the focused structured-agent composer.</summary>
	public const string AgentPaste = "weavie.agent.paste";

	/// <summary>Submits the structured-agent composer's draft.</summary>
	public const string AgentSubmit = "weavie.agent.submit";

	/// <summary>Interrupts the active structured-agent turn.</summary>
	public const string AgentInterrupt = "weavie.agent.interrupt";

	/// <summary>Jumps to the start of the latest structured-agent turn.</summary>
	public const string AgentJumpToTurn = "weavie.agent.jumpToTurn";

	/// <summary>Jumps to the latest structured-agent activity and resumes following it.</summary>
	public const string AgentJumpToLatest = "weavie.agent.jumpToLatest";

	/// <summary>Reveals the named card, the walkthrough request focused in the strip, or the current working card.</summary>
	public const string AgentJumpToWorking = "weavie.agent.jumpToWorking";

	/// <summary>Collapses or expands one card of the agent pane: a named one, or the one last pressed or focused.</summary>
	public const string ToggleAgentAside = "weavie.agent.toggleAside";

	/// <summary>Stops one background task of the focused agent, or its most recently started stoppable one.</summary>
	public const string StopBackgroundTask = "weavie.agent.stopBackgroundTask";

	/// <summary>Opens one card of the agent pane in an editor tab: a named one, or the one last pressed or focused.</summary>
	public const string OpenAgentCard = "weavie.agent.openCard";

	/// <summary>Opens one background item of the focused agent in its own editor tab.</summary>
	public const string OpenBackgroundItem = "weavie.agent.openBackgroundItem";

	/// <summary>Opens the session's findings in an editor tab.</summary>
	public const string OpenFindingActivity = "weavie.agent.findingActivity";

	/// <summary>Reads the focused citation beside its result.</summary>
	public const string PeekAgentFinding = "weavie.agent.peekFinding";

	/// <summary>Focuses the open Quick peek's drag edge, whose left and right arrows change its width.</summary>
	public const string ResizeFindingPeek = "weavie.agent.resizeFindingPeek";

	/// <summary>Shows a pinned finding's card in the agent pane, opened.</summary>
	public const string ShowAgentFinding = "weavie.agent.showFinding";

	/// <summary>Moves keyboard focus into the current findings card.</summary>
	public const string FocusAgentFinding = "weavie.agent.focusFinding";

	/// <summary>Plays the focused findings card one word at a time.</summary>
	public const string PlayAgentFinding = "weavie.agent.playFinding";

	/// <summary>Records that a finding was played without plain sentences, which makes the plain-language tip relevant; the page runs it.</summary>
	public const string NotePlayWithoutPlainLanguage = "weavie.agent.notePlayWithoutPlainLanguage";

	/// <summary>Turns on <c>agent.findings.plainLanguage</c>, so agents give each finding in plain spoken sentences.</summary>
	public const string EnablePlainLanguageFindings = "weavie.agent.enablePlainLanguageFindings";

	/// <summary>Shows the next finding of the current findings card.</summary>
	public const string NextAgentFinding = "weavie.agent.nextFinding";

	/// <summary>Shows the previous finding of the current findings card.</summary>
	public const string PreviousAgentFinding = "weavie.agent.previousFinding";

	/// <summary>Plays the latest reply of the focused side conversation, or else the main conversation's latest Results reply, one word at a time.</summary>
	public const string PlayAgentResults = "weavie.agent.playResults";

	/// <summary>Expand or collapse activity in a turn.</summary>
	public const string ToggleTurnWork = "weavie.agent.toggleTurnWork";

	/// <summary>Expand or collapse the session's background tasks and scripts.</summary>
	public const string ToggleBackgroundWork = "weavie.agent.toggleBackgroundWork";

	/// <summary>Moves focus to the strip of expanded cards above the focused agent's composer.</summary>
	public const string FocusAgentStrip = "weavie.agent.focusStrip";

	/// <summary>Toggles output for the focused or newest tool call in expanded structured-agent history.</summary>
	public const string ToggleAgentToolOutput = "weavie.agent.toggleToolOutput";

	/// <summary>Views an agent-pane image in the full-window lightbox.</summary>
	public const string ViewAgentImage = "weavie.agent.viewImage";

	/// <summary>Toggles the focused or newest Mermaid block in structured-agent output; bound to <c>Alt+M</c>.</summary>
	public const string ToggleAgentMermaidPreview = "weavie.agent.toggleMermaidPreview";

	/// <summary>Ask the session agent about the cursor line in a pull request file.</summary>
	public const string AskAgentAboutLine = "weavie.agent.askAboutLine";

	/// <summary>Comment on highlighted reply or editor text.</summary>
	public const string CommentAgentSelection = "weavie.agent.commentSelection";

	/// <summary>Attaches highlighted reply or editor text to the next prompt.</summary>
	public const string AttachAgentSelection = "weavie.agent.attachSelection";

	/// <summary>Sends the focused selection comment with its excerpt as its own prompt; bound to <c>Enter</c>.</summary>
	public const string SendAgentSelectionComment = "weavie.agent.sendSelectionComment";

	/// <summary>Attaches the focused selection comment with its excerpt to the next prompt; bound to <c>$mod+Enter</c>.</summary>
	public const string AddAgentSelectionComment = "weavie.agent.addSelectionComment";

	/// <summary>Removes every inline reply from the session's editors (web-handled).</summary>
	public const string DismissInlineReplies = "weavie.agent.dismissInlineReplies";

	/// <summary>Removes the inline reply named by <c>id</c>, else the card last pressed, else the one in view nearest the cursor (web-handled).</summary>
	public const string DismissInlineReply = "weavie.agent.dismissInlineReply";

	/// <summary>Collapses or expands the inline reply named by <c>id</c>, else the card last pressed, else the one in view nearest the cursor (web-handled).</summary>
	public const string ToggleInlineReply = "weavie.agent.toggleInlineReply";

	/// <summary>Focuses the height control for an inline reply in an editor or walkthrough.</summary>
	public const string ResizeInlineReply = "weavie.agent.resizeInlineReply";

	/// <summary>Opens the follow-up box of the inline reply named by <c>id</c>, else the card last pressed, else the one in view nearest the cursor (web-handled).</summary>
	public const string ReplyToInlineReply = "weavie.agent.replyToInlineReply";

	/// <summary>Attaches all of the focused agent chart or table to that session's next prompt.</summary>
	public const string AttachAgentBlock = "weavie.agent.attachBlock";

	/// <summary>Shows the focused table with wrapped cells.</summary>
	public const string ReadAgentTable = "weavie.agent.readTable";

	/// <summary>Shows the focused table as a compact grid.</summary>
	public const string ShowAgentTableSheet = "weavie.agent.showTableSheet";

	/// <summary>Shows the focused table one record at a time.</summary>
	public const string InspectAgentTable = "weavie.agent.inspectTable";

	/// <summary>Clears the filters of the focused agent table.</summary>
	public const string ClearAgentTableFilters = "weavie.agent.clearTableFilters";

	/// <summary>Opens the focused table row's fields, or collapses its inline details.</summary>
	public const string ShowAgentTableRow = "weavie.agent.showTableRow";

	/// <summary>Opens a comment on the focused finding, to send or add to that session's next prompt.</summary>
	public const string CommentAgentFinding = "weavie.agent.commentFinding";

	/// <summary>Stops the turn the focused or named side conversation is working on.</summary>
	public const string StopAgentAside = "weavie.agent.stopAside";

	/// <summary>Shows or hides generation details on the focused walkthrough request.</summary>
	public const string ToggleWalkthroughDetails = "weavie.walkthrough.toggleDetails";

	/// <summary>Retries the focused or named walkthrough request.</summary>
	public const string RetryWalkthrough = "weavie.walkthrough.retry";

	/// <summary>Moves the focused walkthrough to its next stop.</summary>
	public const string NextWalkthroughStop = "weavie.walkthrough.nextStop";

	/// <summary>Moves the focused walkthrough to its previous stop.</summary>
	public const string PreviousWalkthroughStop = "weavie.walkthrough.previousStop";

	/// <summary>Copies the pointed-at inline code, or the focused or newest code block, in structured-agent output.</summary>
	public const string CopyAgentCodeBlock = "weavie.agent.copyCodeBlock";

	/// <summary>Toggles the active structured agent between its Plan and default collaboration modes.</summary>
	public const string TogglePlanMode = "weavie.agent.togglePlanMode";

	/// <summary>Opens the newest completed plan for the focused agent.</summary>
	public const string OpenAgentPlan = "weavie.agent.openPlan";

	/// <summary>Opens the agent composer's model picker, or applies a <c>value</c> arg directly.</summary>
	public const string SelectModel = "weavie.agent.selectModel";

	/// <summary>Command ID: put the active agent session on a saved role, or open the model and role menu.</summary>
	public const string SelectRole = "weavie.agent.selectRole";

	/// <summary>Command ID: save the active agent session's model and options as a role.</summary>
	public const string SaveRole = "weavie.agent.saveRole";

	/// <summary>Command ID: return the active agent session to its role's values.</summary>
	public const string ResetToRole = "weavie.agent.resetToRole";

	/// <summary>Command ID: make new sessions start as the active agent session stands.</summary>
	public const string MakeDefaultRole = "weavie.agent.makeDefault";

	/// <summary>Apply the independent default model and options to this session.</summary>
	public const string ApplyDefault = "weavie.agent.applyDefault";

	/// <summary>Review the access settings to save for new sessions.</summary>
	public const string SetDefaultPermissions = "weavie.agent.setDefaultPermissions";

	/// <summary>Opens the agent composer's approval-policy picker, or applies a <c>value</c> arg directly.</summary>
	public const string SelectApprovalPolicy = "weavie.agent.selectApprovalPolicy";

	/// <summary>Opens the agent composer's sandbox picker, or applies a <c>value</c> arg directly.</summary>
	public const string SelectSandbox = "weavie.agent.selectSandbox";

	/// <summary>Opens the agent composer's reasoning-effort picker, or applies a <c>value</c> arg directly.</summary>
	public const string SelectEffort = "weavie.agent.selectEffort";

	/// <summary>Toggles the active agent's Fast Mode (service tier) on or off.</summary>
	public const string ToggleFastMode = "weavie.agent.toggleFastMode";

	/// <summary>Accepts the agent's newest pending approval request.</summary>
	public const string AgentApprove = "weavie.agent.approve";

	/// <summary>Accepts the agent's newest pending approval request for the rest of the session.</summary>
	public const string AgentApproveForSession = "weavie.agent.approveForSession";

	/// <summary>Declines the agent's newest pending approval request.</summary>
	public const string AgentDecline = "weavie.agent.decline";

	/// <summary>Declines the agent's newest pending input request.</summary>
	public const string AgentDeclineInput = "weavie.agent.declineInput";

	/// <summary>Cancels the agent's newest pending input request.</summary>
	public const string AgentCancelInput = "weavie.agent.cancelInput";

	/// <summary>Accepts the agent's newest pending input request with its current answers.</summary>
	public const string AgentAcceptInput = "weavie.agent.acceptInput";

	/// <summary>Answers the agent's newest pending choice question with the option at an index.</summary>
	public const string AgentAnswerByIndex = "weavie.agent.answerByIndex";

	/// <summary>Starts the first advertised authentication method on the newest authentication request.</summary>
	public const string AgentAuthenticate = "weavie.agent.authenticate";

	/// <summary>Clears the focused terminal's scrollback (the right-click "Clear" action).</summary>
	public const string TerminalClear = "weavie.terminal.clear";

	/// <summary>Copies the editor selection to the clipboard (the editor right-click "Copy" action).</summary>
	public const string EditorCopy = "weavie.editor.copy";

	/// <summary>Cuts the editor selection to the clipboard (the editor right-click "Cut" action).</summary>
	public const string EditorCut = "weavie.editor.cut";

	/// <summary>Pastes the clipboard into the editor at the cursor (the editor right-click "Paste" action).</summary>
	public const string EditorPaste = "weavie.editor.paste";

	/// <summary>Jumps to the definition of the symbol at the editor cursor (the editor right-click "Go to Definition"); bound to <c>F12</c>.</summary>
	public const string EditorGoToDefinition = "weavie.editor.goToDefinition";

	/// <summary>Peeks the definition of the symbol at the editor cursor in an inline view (the editor right-click "Peek Definition"); bound to <c>Alt+F12</c> and Alt+Click.</summary>
	public const string EditorPeekDefinition = "weavie.editor.peekDefinition";

	/// <summary>Lists every reference to the symbol at the editor cursor (the editor right-click "Find All References"); bound to <c>Shift+F12</c>.</summary>
	public const string EditorGoToReferences = "weavie.editor.goToReferences";

	/// <summary>Renames the symbol at the editor cursor across the workspace (the editor right-click "Rename Symbol"); bound to <c>F2</c>.</summary>
	public const string EditorRename = "weavie.editor.rename";

	/// <summary>Restarts the invoking session's language servers, picking up their configured commands.</summary>
	public const string RestartLanguageServers = "weavie.lsp.restart";

	/// <summary>Toggles Weavie's window (focus it / minimize it); bound by default to the global hotkey <c>ctrl+`</c>.</summary>
	public const string ToggleWindow = "weavie.window.toggle";

	/// <summary>Jumps to the next change hunk in the inline diff.</summary>
	public const string NextChange = "weavie.diff.nextChange";

	/// <summary>Jumps to the previous change hunk in the inline diff.</summary>
	public const string PrevChange = "weavie.diff.prevChange";

	/// <summary>Revises the selected lines in place against an instruction the user types.</summary>
	public const string ReviseSelection = "weavie.revise.selection";

	/// <summary>Keeps the current change: a proposed edit (default-mode openDiff) or, in post-turn review, the current hunk (mark reviewed + advance).</summary>
	public const string AcceptChange = "weavie.diff.accept";

	/// <summary>Rejects the current change: a proposed edit (default-mode openDiff) or, in post-turn review, the current hunk (revert it on disk + advance).</summary>
	public const string RejectChange = "weavie.diff.reject";

	/// <summary>Undoes the whole accumulated review set (acceptEdits/bypass mode).</summary>
	public const string UndoChange = "weavie.diff.undo";

	/// <summary>Reviews the working tree's diff against a ref (arg <c>ref</c>, or a prompt); bound to <c>$mod+Shift+d</c>.</summary>
	public const string DiffAgainst = "weavie.diff.against";

	/// <summary>Reviews the whole branch against the repository's default branch; palette-only, unbound.</summary>
	public const string DiffAgainstBranchBase = "weavie.diff.againstBranchBase";

	/// <summary>Reviews the working tree's diff against HEAD's parent — the last commit plus anything uncommitted.</summary>
	public const string DiffAgainstParent = "weavie.diff.againstParent";

	/// <summary>Reviews the working tree's uncommitted changes — its diff against HEAD.</summary>
	public const string DiffAgainstHead = "weavie.diff.againstHead";

	/// <summary>Shows or hides the faded per-line blame annotations by flipping <c>editor.gitBlame</c>.</summary>
	public const string ToggleBlame = "weavie.git.toggleBlame";

	/// <summary>Opens the blame popover for the editor cursor's line; palette-only, no default keybinding.</summary>
	public const string ShowBlame = "weavie.git.showBlame";

	/// <summary>Opens the unified review; bound to <c>$mod+Shift+u</c>.</summary>
	public const string ReviewOpen = "weavie.review.open";

	/// <summary>Switches a showing review between unified and file review; bound to <c>$mod+Shift+u</c> too.</summary>
	public const string ReviewSwitchView = "weavie.review.switchView";

	/// <summary>Opens the session overview at the top of the review tab, for any session.</summary>
	public const string ReviewOverview = "weavie.review.overview";

	/// <summary>Accepts the remaining changes and finishes the diff review.</summary>
	public const string ReviewClose = "weavie.review.close";

	/// <summary>Expands or collapses the current file in unified review; bound to <c>alt+[</c>.</summary>
	public const string ReviewToggleFile = "weavie.review.toggleFile";

	/// <summary>Shows or re-collapses the current unified-review file's unchanged lines; bound to <c>alt+]</c>.</summary>
	public const string ReviewToggleContext = "weavie.review.toggleContext";

	/// <summary>Opens every test of the current unified-review file, or collapses them all; bound to <c>alt+\</c>.</summary>
	public const string ReviewToggleTests = "weavie.review.toggleTests";

	/// <summary>Walks to the next changed file in the review set; bound to <c>ctrl+$mod+Right</c>.</summary>
	public const string ReviewNextFile = "weavie.review.nextFile";

	/// <summary>Walks to the previous changed file in the review set; bound to <c>ctrl+$mod+Left</c>.</summary>
	public const string ReviewPrevFile = "weavie.review.prevFile";

	/// <summary>Jumps the unified review to a changed file, or opens its file picker; bound to <c>$mod+alt+p</c>.</summary>
	public const string ReviewGoToFile = "weavie.review.goToFile";

	/// <summary>Keeps every hunk in the active review file (mark reviewed + advance); palette/Claude only, scope also reachable via the toolbar picker.</summary>
	public const string KeepFile = "weavie.review.keepFile";

	/// <summary>Reverts every change in the active review file on disk (confirms first); palette/Claude only, scope also reachable via the toolbar picker.</summary>
	public const string RevertFile = "weavie.review.revertFile";

	/// <summary>Accepts the whole accumulated review set and closes it; palette/Claude only.</summary>
	public const string KeepAll = "weavie.review.keepAll";

	/// <summary>Undoes the most recent keep — re-pending its change(s); bound to <c>$mod+Shift+Enter</c>.</summary>
	public const string UndoKeep = "weavie.review.undoKeep";

	/// <summary>Undoes the most recent revert — restoring its change on disk; bound to <c>$mod+Shift+Backspace</c>.</summary>
	public const string UndoRevert = "weavie.review.undoRevert";

	/// <summary>Redoes the most recently undone review action; palette/toolbar only, no default keybinding.</summary>
	public const string RedoReview = "weavie.review.redo";

	/// <summary>Opens a comment box on the cursor's line of a file the session's PR changes; bound to <c>$mod+alt+c</c>.</summary>
	public const string PullRequestComment = "weavie.pullRequest.comment";

	/// <summary>Adds the focused PR comment box to the pending review (or saves an edit); bound to <c>$mod+Enter</c> while it has focus.</summary>
	public const string PullRequestSubmitComment = "weavie.pullRequest.submitComment";

	/// <summary>Posts the focused PR comment box immediately, outside any review; unbound by default.</summary>
	public const string PullRequestPostCommentNow = "weavie.pullRequest.postCommentNow";

	/// <summary>Opens the panel that submits the session's PR review as Comment, Approve, or Request changes.</summary>
	public const string PullRequestFinishReview = "weavie.pullRequest.finishReview";

	/// <summary>Deletes the viewer's pending PR review and its drafts, after confirming.</summary>
	public const string PullRequestDiscardReview = "weavie.pullRequest.discardReview";

	/// <summary>Closes the focused PR comment box, keeping its draft; bound to <c>Escape</c> while it has focus.</summary>
	public const string PullRequestCancelComment = "weavie.pullRequest.cancelComment";

	/// <summary>Shows or hides PR review comments in every editor.</summary>
	public const string PullRequestToggleComments = "weavie.pullRequest.toggleComments";

	/// <summary>Closes an editor tab (the active tab, or the one named in <c>path</c>); bound to <c>$mod+w</c>.</summary>
	public const string CloseTab = "weavie.editor.closeTab";

	/// <summary>Activates the next editor tab in visual order, wrapping; bound to <c>ctrl+Tab</c> (editor focus).</summary>
	public const string NextTab = "weavie.editor.nextTab";

	/// <summary>Activates the previous editor tab in visual order, wrapping; bound to <c>ctrl+Shift+Tab</c> (editor focus).</summary>
	public const string PrevTab = "weavie.editor.prevTab";

	/// <summary>Closes all non-pinned editor tabs.</summary>
	public const string CloseAllTabs = "weavie.editor.closeAll";

	/// <summary>Closes every non-pinned editor tab except the target (the active tab, or <c>path</c>).</summary>
	public const string CloseOtherTabs = "weavie.editor.closeOthers";

	/// <summary>Closes non-pinned editor tabs to the left of the target (the active tab, or <c>path</c>).</summary>
	public const string CloseTabsToLeft = "weavie.editor.closeToLeft";

	/// <summary>Closes non-pinned editor tabs to the right of the target (the active tab, or <c>path</c>).</summary>
	public const string CloseTabsToRight = "weavie.editor.closeToRight";

	/// <summary>Pins or unpins an editor tab (the active tab, or <c>path</c>).</summary>
	public const string TogglePinTab = "weavie.editor.togglePin";

	/// <summary>Reopens the most recently closed editor tab; bound to <c>Ctrl+Shift+T</c>.</summary>
	public const string ReopenClosed = "weavie.editor.reopenClosed";

	/// <summary>Goes back to the previous editor location or fullscreen pane in the navigation history; bound to <c>Alt+Left</c> and the back mouse button.</summary>
	public const string NavigateBack = "weavie.navigation.back";

	/// <summary>Goes forward to the next editor location or fullscreen pane in the navigation history; bound to <c>Alt+Right</c> and the forward mouse button.</summary>
	public const string NavigateForward = "weavie.navigation.forward";

	/// <summary>Copies an editor tab's file name to the clipboard (the active tab, or <c>path</c>).</summary>
	public const string CopyTabName = "weavie.editor.copyName";

	/// <summary>Copies an editor tab's repo-relative path to the clipboard (the active tab, or <c>path</c>).</summary>
	public const string CopyTabRelativePath = "weavie.editor.copyRelativePath";

	/// <summary>Copies an editor tab's absolute path to the clipboard (the active tab, or <c>path</c>).</summary>
	public const string CopyTabPath = "weavie.editor.copyPath";

	/// <summary>Opens a new scratch (untitled) editor buffer; bound to <c>$mod+n</c>.</summary>
	public const string NewFile = "weavie.editor.newFile";

	/// <summary>Saves the active editor; a scratch buffer prompts for a name. Bound to <c>$mod+s</c>.</summary>
	public const string SaveFile = "weavie.editor.save";

	/// <summary>Opens the recent-files dropdown in the editor tab bar; bound to <c>$mod+e</c>.</summary>
	public const string OpenRecentFiles = "weavie.editor.recentFiles";

	/// <summary>Toggles the active file between Source (Monaco) and rendered Preview; no-op for types without a preview. Bound to <c>$mod+Shift+v</c>.</summary>
	public const string ToggleEditorPreview = "weavie.editor.togglePreview";

	/// <summary>Opens the focused block of a Markdown preview for in-place editing (web-handled, block-editor.ts); bound to <c>Enter</c>.</summary>
	public const string PreviewEditBlock = "weavie.editor.previewEditBlock";

	/// <summary>Finishes the open Markdown preview block, returning the keyboard to it (web-handled, block-editor.ts); bound to <c>Escape</c>.</summary>
	public const string PreviewFinishBlock = "weavie.editor.previewFinishBlock";

	/// <summary>Shows or hides the agent's original inside the open Markdown preview block (web-handled, block-editor.ts); unbound.</summary>
	public const string PreviewShowOriginal = "weavie.editor.previewShowOriginal";

	/// <summary>Returns the shown change in a rendered Markdown file to a plain margin bar (web-handled, preview-review.ts); bound to <c>Escape</c>.</summary>
	public const string PreviewHideChange = "weavie.editor.previewHideChange";

	/// <summary>Folds the blocks a rendered Markdown file's pending changes don't touch, or shows them again (web-handled); unbound.</summary>
	public const string PreviewChangesOnly = "weavie.editor.previewChangesOnly";

	/// <summary>Opens the active preview's first image/diagram in a full-window lightbox (or advances an open one); bound to <c>$mod+Shift+z</c>.</summary>
	public const string ZoomEmbed = "weavie.editor.zoomEmbed";

	/// <summary>Rotates the active image/video tab a quarter turn, filling the screen on a phone; unbound.</summary>
	public const string RotateMedia = "weavie.editor.rotateMedia";

	/// <summary>Toggles the active image/video tab filling the screen, keeping its rotation; unbound.</summary>
	public const string ToggleMediaFullscreen = "weavie.editor.toggleMediaFullscreen";

	/// <summary>Zooms the native window in by one step.</summary>
	public const string ZoomIn = "weavie.window.zoomIn";
	/// <summary>Zooms the native window out by one step.</summary>
	public const string ZoomOut = "weavie.window.zoomOut";
	/// <summary>Restores the native window to 100% zoom.</summary>
	public const string ResetZoom = "weavie.window.resetZoom";

	/// <summary>Increases the editor and terminal font sizes.</summary>
	public const string IncreaseFontSize = "weavie.font.increase";

	/// <summary>Decreases the editor and terminal font sizes (global plus any set per-surface override).</summary>
	public const string DecreaseFontSize = "weavie.font.decrease";

	/// <summary>Resets the editor and terminal font sizes to the default, clearing per-surface overrides.</summary>
	public const string ResetFontSize = "weavie.font.reset";

	/// <summary>Installs a color theme from the Open VSX registry (args <c>namespace</c>/<c>name</c>/<c>version</c>).</summary>
	public const string InstallTheme = "weavie.theme.install";

	/// <summary>Installs a color theme from a local <c>.vsix</c> file (arg <c>path</c>, or a native picker if omitted).</summary>
	public const string InstallThemeFromFile = "weavie.theme.installFromFile";

	/// <summary>Opens the color theme picker, or selects a theme directly with an <c>id</c>.</summary>
	public const string SelectTheme = "weavie.theme.select";

	/// <summary>Cycles the appearance mode system → light → dark → system.</summary>
	public const string CycleThemeMode = "weavie.theme.cycleMode";

	/// <summary>Pops the most recent color override on the active theme.</summary>
	public const string UndoThemeOverride = "weavie.theme.undoOverride";

	/// <summary>Opens the theme picker for the code-editor theme, or selects the given <c>id</c> as it.</summary>
	public const string SelectEditorTheme = "weavie.theme.selectEditor";

	/// <summary>Clears all color overrides on the active theme.</summary>
	public const string ResetTheme = "weavie.theme.reset";

	/// <summary>Open a different workspace folder via the native folder picker.</summary>
	public const string OpenFolder = "weavie.workspace.openFolder";

	/// <summary>Open a folder of a remote machine as a workspace, with no copy on this computer.</summary>
	public const string OpenRemoteFolder = "weavie.workspace.openRemoteFolder";

	/// <summary>Open a recent workspace from its <c>key</c>.</summary>
	public const string OpenRecentWorkspace = "weavie.workspace.openRecent";

	/// <summary>Close the current workspace window.</summary>
	public const string CloseWindow = "weavie.window.close";

	/// <summary>Quit Weavie.</summary>
	public const string Exit = "weavie.window.exit";

	/// <summary>Open an http(s) URL in a web (iframe) tab; with a `url` arg opens it directly, else prompts.</summary>
	public const string OpenUrl = "weavie.workspace.openUrl";

	/// <summary>Open an http(s) URL (its `url` arg) in the system's default browser.</summary>
	public const string OpenUrlExternal = "weavie.workspace.openUrlExternal";

	/// <summary>Has Claude inspect the repo and configure the workspace's knowledge-shaped settings (worktree setup command + test profile) on the user's confirmation; backs the workspace-setup suggestion. Palette-visible, no default keybinding.</summary>
	public const string SetupWorkspace = "weavie.workspace.setup";

	/// <summary>Prefill an analysis of the workspace's recorded corrections into the invoking session's agent.</summary>
	public const string LearnFromCorrections = "weavie.learn.fromCorrections";

	/// <summary>Allows isolated automatic model queries for small product suggestions.</summary>
	public const string EnableAutomaticInference = "weavie.inference.enableAutomatic";

	/// <summary>Sets <c>inference.decisionProvider</c> (arg <c>provider</c>, or a picker), connecting a vendor first when needed; unbound.</summary>
	public const string ChooseDecisionProvider = "weavie.inference.chooseDecisionProvider";

	/// <summary>Opens the suggestion settings: whether suggestions run, and the agent, model, effort, and Fast Mode they use.</summary>
	public const string ConfigureSuggestions = "weavie.inference.configure";

	/// <summary>Runs tests for a file via the workspace test profile (args <c>file</c>, optional <c>name</c> for a single test); writes the composed command into the shell pane. The one executor behind the lenses and MCP.</summary>
	public const string RunTests = "weavie.tests.run";

	/// <summary>Runs every test in a file (arg <c>file</c>, or the active editor file); bound to <c>$mod+alt+t</c>.</summary>
	public const string RunTestsInFile = "weavie.tests.runFile";

	/// <summary>Runs the test at the editor cursor (web-resolved to the innermost matched symbol, then dispatched to <see cref="RunTests"/>); bound to <c>$mod+alt+r</c>.</summary>
	public const string RunTestAtCursor = "weavie.tests.runAtCursor";

	/// <summary>Connects a declared service (arg <c>service</c>, or a picker) by validating the key the user pastes; unbound.</summary>
	public const string ConnectService = "weavie.credentials.connect";

	/// <summary>Deletes a connected service's key (arg <c>service</c>, or a picker of connected services); unbound.</summary>
	public const string DisconnectService = "weavie.credentials.disconnect";

	/// <summary>Opens the active Notion tab's page in the system browser (web-handled, tab-command-bindings.ts).</summary>
	public const string SourceOpenInBrowser = "weavie.source.openInBrowser";

	/// <summary>Opens the focused block of a Notion source tab for in-place editing (web-handled, source-edit.ts).</summary>
	public const string SourceEditBlock = "weavie.source.editBlock";

	/// <summary>Saves the in-progress Notion block edit back to the page (web-handled, source-edit.ts).</summary>
	public const string SourceCommitEdit = "weavie.source.commitEdit";

	/// <summary>Cancels the in-progress Notion block edit, restoring the rendered block (web-handled, source-edit.ts).</summary>
	public const string SourceCancelEdit = "weavie.source.cancelEdit";

	/// <summary>Opens Weavie's captured console output (host stdout/stderr) in a read-only tab, and returns the recent tail to Claude. Diagnostic; palette + Claude, no default keybinding.</summary>
	public const string ViewLogs = "weavie.view.logs";

	/// <summary>Builds a registry pre-loaded with the built-in commands.</summary>
	public static CommandRegistry CreateRegistry() {
		var registry = new CommandRegistry();
		Register(registry);
		return registry;
	}

	/// <summary>Registers the built-in commands into <paramref name="registry"/>.</summary>
	public static void Register(CommandRegistry registry) {
		ArgumentNullException.ThrowIfNull(registry);
		foreach (var (id, scope) in new[] { (SpellAddUser, "User"), (SpellAddProject, "Project") }) {
			registry.Register(new CommandDefinition {
				Id = id,
				Title = $"Add Word to {scope} Dictionary",
				RunsIn = CommandLocation.Web,
				Category = "Editor",
				Description = $"Remember the misspelled word at the cursor in the {scope.ToLowerInvariant()} dictionary.",
				When = "editorFocused",
			});
		}

		registry.Register(new CommandDefinition {
			Id = SpellSetLocale,
			Title = "Set Spelling Locale",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "Editor",
			Description = "Select this device's spelling dictionary (the 'editor.spellCheckLocale' setting). Defaults to mixed US/Canadian/British English (en) with technical vocabulary. Mixed English is bundled; regional dictionaries and other languages download on selection, and on first use on each machine that checks spelling. Omit locale to list available locale codes; ask the agent to select one.",
			ArgsSchemaJson = """{"locale":{"type":"string","description":"Dictionary locale code: en accepts US/Canadian/British English; en-US, en-CA, en-GB download a regional dictionary; fr, de and others download another language. Omit to list available codes."}}""",
		});
		registry.Register(new CommandDefinition {
			Id = SpellCorrect,
			Title = "Correct Spelling",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Show spelling suggestions for the underlined word at the cursor.",
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+alt+s" }],
			When = "editorFocused",
		});

		foreach (var (id, title, keys, when) in new (string, string, string[], string)[] {
			(DockFileBrowser, "Toggle File Browser Stay Open", [], ""),
			(FilterFileBrowser, "Filter Files", ["$mod+shift+b"], ""),
			(ReloadFileList, "Reload File List", [], ""),
			(DockSearch, "Toggle Find in Files Stay Open", [], ""),
			(CloseFloatingPanel, "Close Floating Panel", ["Escape"], "floatingPanelOpen"),
			(CloseToolPanel, "Close Tool Panel", ["$mod+shift+w"], "focusedTool"),
		}) {
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				Description = title + ".",
				RunsIn = CommandLocation.Web,
				Category = "View",
				When = when,
				DefaultKeybindings = [.. keys.Select(key => new CommandKeybinding { Key = key })],
			});
		}
		registry.Register(new CommandDefinition {
			Id = FocusPaneByIndex,
			Title = "Focus Pane by Number",
			RunsIn = CommandLocation.Web,
			Category = "View",
			Description = "Move keyboard focus to the Nth pane (1-based, in layout order).",
			Aliases = ["focus pane", "switch pane", "go to pane"],
			// Literal ctrl (not $mod) to stay Ctrl on macOS, where Cmd+1..9 collides with app/window shortcuts.
			DefaultKeybindings = IndexedKeybindings("ctrl"),
			ShowInPalette = false,
			ArgsSchemaJson = "{\"index\":{\"type\":\"integer\",\"minimum\":1,\"description\":\"1-based pane number in layout order\"}}",
		});

		// Fullscreen the active pane in a centered, draggable column (the session rail stays). Switching panes keeps
		// fullscreen; toggling again restores the saved layout. Web-handled (pure layout-view state).
		registry.Register(new CommandDefinition {
			Id = ToggleFullscreenPane,
			Title = "Toggle Fullscreen Pane",
			RunsIn = CommandLocation.Web,
			Category = "View",
			Description = "Expand the active pane into a centered reading column, hiding the other panes (the session "
				+ "rail stays). Drag the column's edges to resize it; dragged to the window's width it fills it. "
				+ "Switching panes keeps fullscreen; run again to restore the previous layout.",
			Aliases = ["fullscreen", "fullscreen pane", "maximize pane", "toggle fullscreen", "expand pane", "zen mode",
				"reading mode", "center pane", "focus mode"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+shift+x" }],
		});

		registry.Register(new CommandDefinition {
			Id = ToggleFileBrowser,
			Title = "Toggle File Browser",
			RunsIn = CommandLocation.Web,
			Category = "View",
			Description = "Show or hide the workspace file browser.",
			Aliases = ["file browser", "files panel", "explorer", "toggle files"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+b" }],
		});

		registry.Register(new CommandDefinition {
			Id = FocusOmnibarFiles,
			Title = "Go to File",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Focus the omnibar to quickly open a file by name.",
			Aliases = ["go to file", "open file", "quick open", "find file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+p" }],
		});

		// Open-by-path is reachable by typing a path shape (/, ~/, ../, C:\) into the omnibar; registered as a
		// command for palette discovery + Claude. No default chord — the shape entry already covers the keyboard
		// path, and this only seeds the input with the worktree root so Backspace walks to a sibling.
		registry.Register(new CommandDefinition {
			Id = OpenFileByPath,
			Title = "Open File by Path…",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Focus the omnibar to open a file by typing its path, including outside this worktree.",
			Aliases = ["open path", "open by path", "open absolute path", "open external file", "open file outside repo"],
		});

		registry.Register(new CommandDefinition {
			Id = FocusOmnibarCommands,
			Title = "Show All Commands",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Open the command palette in the omnibar.",
			Aliases = ["command palette", "show commands", "run command"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+p" }],
		});

		// Symbol navigation reachable by typing @ / # in the omnibar (or double-shift then the prefix); registered
		// as commands for palette discovery + Claude. No default chord — @ would collide with Open Folder
		// ($mod+Shift+o), and the prefix entry already covers the keyboard path.
		registry.Register(new CommandDefinition {
			Id = GoToSymbol,
			Title = "Go to Symbol in File",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Focus the omnibar to jump to a symbol (function, type, method…) in the current file.",
			Aliases = ["go to symbol", "document symbols", "symbols in file", "outline"],
		});

		registry.Register(new CommandDefinition {
			Id = GoToWorkspaceSymbol,
			Title = "Go to Symbol in Workspace",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Focus the omnibar to fuzzy-search symbols across the whole workspace by name.",
			Aliases = ["go to symbol in workspace", "workspace symbols", "find symbol", "symbol search"],
		});

		registry.Register(new CommandDefinition {
			Id = FindInFiles,
			Title = "Find in Files",
			RunsIn = CommandLocation.Web,
			Category = "Search",
			Description = "Search the active session's workspace for text in file contents, seeded from the text "
				+ "highlighted anywhere (editor, agent transcript, or terminal). Supports match case / whole "
				+ "word / regex and include/exclude file globs; "
				+ "arrows preview each result, Enter jumps to it.",
			Aliases = ["find in files", "search files", "search in files", "grep", "search project", "find text"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+f" }],
		});

		// The search panel's option toggles. Web-handled and searchPanelFocused-gated, so the alt chords are
		// free everywhere else; each button in the panel advertises its binding via the catalog (keyHint).
		registry.Register(new CommandDefinition {
			Id = SearchToggleMatchCase,
			Title = "Search: Match Case",
			RunsIn = CommandLocation.Web,
			Category = "Search",
			Description = "Toggle case-sensitive matching for Find in Files.",
			Aliases = ["match case", "case sensitive search", "toggle case"],
			When = "searchPanelFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+c" }],
		});

		registry.Register(new CommandDefinition {
			Id = SearchToggleWholeWord,
			Title = "Search: Whole Word",
			RunsIn = CommandLocation.Web,
			Category = "Search",
			Description = "Toggle whole-word matching for Find in Files.",
			Aliases = ["whole word", "match whole word", "word search"],
			When = "searchPanelFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+w" }],
		});

		registry.Register(new CommandDefinition {
			Id = SearchToggleRegex,
			Title = "Search: Use Regular Expression",
			RunsIn = CommandLocation.Web,
			Category = "Search",
			Description = "Toggle regular-expression matching for Find in Files.",
			Aliases = ["regex", "regular expression", "toggle regex"],
			When = "searchPanelFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+r" }],
		});

		registry.Register(new CommandDefinition {
			Id = SearchToggleGitignore,
			Title = "Search: Exclude Gitignored Files",
			RunsIn = CommandLocation.Web,
			Category = "Search",
			Description = "Toggle whether Find in Files skips gitignored files (on by default).",
			Aliases = ["exclude gitignored", "gitignore", "search ignored files", "include ignored"],
			When = "searchPanelFocused",
		});

		// Result stepping works from anywhere (no When): the handlers decline when there are no results, so the
		// chords fall through — and from the editor they walk the last search without refocusing the panel.
		registry.Register(new CommandDefinition {
			Id = SearchNextResult,
			Title = "Search: Next Result",
			RunsIn = CommandLocation.Web,
			Category = "Search",
			Description = "Jump to the next Find in Files result, opening it in the editor.",
			Aliases = ["next search result", "next match", "next result"],
			DefaultKeybindings = [new CommandKeybinding { Key = "f4" }],
		});

		registry.Register(new CommandDefinition {
			Id = SearchPrevResult,
			Title = "Search: Previous Result",
			RunsIn = CommandLocation.Web,
			Category = "Search",
			Description = "Jump to the previous Find in Files result, opening it in the editor.",
			Aliases = ["previous search result", "previous match", "previous result"],
			DefaultKeybindings = [new CommandKeybinding { Key = "shift+f4" }],
		});

		// Both web-handled: Open Folder asks the desktop host for its native picker, and lists the machine's folders in a
		// page served by a runner; Open URL opens a web (iframe) tab.
		registry.Register(new CommandDefinition {
			Id = OpenFolder,
			Title = "Open Folder…",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "File",
			Description = "Open another folder of this machine as a workspace.",
			Aliases = ["open folder", "open workspace", "change folder", "pick folder"],
			When = "opensFolders",
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+o" }],
		});

		registry.Register(new CommandDefinition {
			Id = OpenRemoteFolder,
			Title = "Open Remote Folder…",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "File",
			Description = "Pick a remote machine and one of its folders, and open it as a workspace in its own window. Nothing is copied to this computer.",
			Aliases = ["open remote folder", "remote workspace", "open folder on remote"],
			When = "nativeShell",
		});

		registry.Register(new CommandDefinition {
			Id = OpenRecentWorkspace,
			Title = "Open Recent Workspace",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "File",
			Description = "Open a workspace from the recent list.",
			Aliases = ["open recent workspace", "recent folder"],
			When = "opensFolders",
			ShowInPalette = false,
			ArgsSchemaJson = "{\"key\":{\"type\":\"string\",\"description\":\"Absolute workspace folder path, or the key of a remote one\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = CloseWindow,
			Title = "Close Window",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "File",
			Description = "Close the current workspace window.",
			Aliases = ["close window", "close workspace"],
			When = "nativeShell",
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+w" }],
		});

		registry.Register(new CommandDefinition {
			Id = Exit,
			Title = "Exit Weavie",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "File",
			Description = "Quit Weavie.",
			Aliases = ["exit", "quit", "quit weavie"],
			When = "nativeShell",
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+q" }],
		});

		string openUrlArgs = "{\"url\":{\"type\":\"string\",\"description\":\"An http(s) URL to open; required\"}}";
		registry.Register(new CommandDefinition {
			Id = OpenUrl,
			Title = "Open URL…",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "File",
			Description = "Open an http(s) URL in a web (iframe) tab — e.g. a local dev server to preview your app. "
				+ "From the palette it asks for the URL.",
			Aliases = ["open url", "open web page", "web tab", "preview url", "open browser tab", "open in weavie"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+o" }],
			ArgsSchemaJson = openUrlArgs,
		});

		// The terminal's right-click "Open in Browser" (the click default): open a URL in the OS browser. Only a
		// menu / Claude surface — needs a `url` arg, so it's not palette-visible.
		registry.Register(new CommandDefinition {
			Id = OpenUrlExternal,
			Title = "Open in Browser",
			RunsIn = CommandLocation.Web,
			Category = "File",
			Description = "Open an http(s) URL in the system's default browser.",
			Aliases = ["open in browser", "open url in browser", "open external", "open in default browser"],
			ShowInPalette = false,
			ArgsSchemaJson = openUrlArgs,
		});

		registry.Register(new CommandDefinition {
			Id = ReopenTerminal,
			SharedExecutionLane = "weavie.terminal.lifecycle",
			Title = "Reopen Terminal",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Terminal",
			Description = "Restart a shell terminal tab (the exact 'id', or the session's primary terminal). Kills any running command.",
			Aliases = ["reopen terminal", "restart shell", "reopen shell", "restart terminal"],
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Exact terminal id; omit for the primary terminal\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = NewTerminal,
			SharedExecutionLane = "weavie.terminal.lifecycle",
			Title = "New Terminal",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Terminal",
			Description = "Create and activate a new shell terminal tab in this session.",
			Aliases = ["new terminal", "new shell", "add terminal", "open terminal tab"],
			DefaultKeybindings = [new CommandKeybinding {
				Key = "$mod+Shift+t",
				When = "focusedPane == 'terminal:shell'",
			}],
		});

		registry.Register(new CommandDefinition {
			Id = CloseTerminal,
			SharedExecutionLane = "weavie.terminal.lifecycle",
			Title = "Close Terminal",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Terminal",
			Description = "Close an exact shell terminal tab. A foreground job requires 'force': true.",
			Aliases = ["close terminal", "close shell", "close terminal tab"],
			ShowInPalette = false,
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Exact terminal id; omit for the primary terminal\"},"
				+ "\"force\":{\"type\":\"boolean\",\"description\":\"Stop a foreground job and close the terminal\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = CloseTerminalPrompt,
			Title = "Close Terminal…",
			RunsIn = CommandLocation.Web,
			Category = "Terminal",
			Description = "Close the focused shell terminal tab, confirming before stopping a foreground job.",
			Aliases = ["close terminal", "close shell", "close terminal tab"],
			When = "focusedPane == 'terminal:shell'",
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+w" }],
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Exact terminal id; omit for the active terminal\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = NextTerminalTab,
			Title = "Next Terminal",
			RunsIn = CommandLocation.Web,
			Category = "Terminal",
			Description = "Activate the next shell terminal tab (wraps around).",
			Aliases = ["next terminal", "next terminal tab", "next shell"],
			When = "focusedPane == 'terminal:shell'",
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+Tab" }],
		});

		registry.Register(new CommandDefinition {
			Id = PrevTerminalTab,
			Title = "Previous Terminal",
			RunsIn = CommandLocation.Web,
			Category = "Terminal",
			Description = "Activate the previous shell terminal tab (wraps around).",
			Aliases = ["previous terminal", "previous terminal tab", "previous shell"],
			When = "focusedPane == 'terminal:shell'",
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+Shift+Tab" }],
		});

		// No default keybinding: a deliberate recovery action, not a hot path. Recovers an agent pane the
		// crash-loop breaker gave up on — Restart() clears the breaker and respawns.
		registry.Register(new CommandDefinition {
			Id = RestartAgent,
			Title = "Restart Agent",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Restart this session's agent in place — recovers it after a crash or once it has crashed repeatedly and stopped.",
			Aliases = ["restart agent", "reopen agent", "relaunch agent", "agent crashed"],
			ArgsSchemaJson = "{" + SessionCommands.StopBackgroundWorkArg + "}",
		});

		registry.Register(new CommandDefinition {
			Id = RestartLanguageServers,
			Title = "Restart Language Servers",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Editor",
			Description = "Restart this session's language servers, applying a changed lsp.<language>.command setting.",
			Aliases = ["restart lsp", "restart language server", "reload language server", "restart typescript server"],
		});

		registry.Register(new CommandDefinition {
			Id = ClearAgentConversation,
			Title = "Start Fresh Agent Conversation",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Clear the transcript and start a new empty agent conversation in this workspace.",
			Aliases = ["new conversation", "clear conversation", "clear agent", "agent clear"],
			When = "agentFocused",
			ArgsSchemaJson = "{" + SessionCommands.StopBackgroundWorkArg + "}",
		});

		registry.Register(new CommandDefinition {
			Id = ReloadAgentHistory,
			Title = "Reload Agent History",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Reload this session's conversation history without restarting its agent.",
			When = "agentFocused",
		});

		// The slash command is the compose surface; a no-argument palette row cannot collect the question.
		var aside = new CommandDefinition {
			Id = AskAgentAside,
			Title = "Ask Agent Aside",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Fork the current agent context and ask a question without adding it to the primary conversation.",
			Aliases = ["btw", "ask aside", "side question"],
			ShowInPalette = false,
			ArgsSchemaJson = "{\"question\":{\"type\":\"string\",\"description\":\"Question to ask in the side conversation; may be empty with an image\"},\"submissionId\":{\"type\":\"string\",\"description\":\"Submission identity for a composer request\"},\"kind\":{\"type\":\"string\",\"enum\":[\"prompt\",\"providerCommand\",\"mcpPrompt\"],\"description\":\"Submission type; ordinary prompt when omitted\"},\"commandName\":{\"type\":\"string\",\"description\":\"Exact catalog name for a command invocation\"},\"attachmentIds\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"Staged image ids owned by this session\"},"
				+ "\"selections\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"id\":{\"type\":\"string\"},\"label\":{\"type\":\"string\"},\"text\":{\"type\":\"string\"}},\"required\":[\"id\",\"label\",\"text\"]},\"description\":\"Selected values attached as text\"}}",
		};
		registry.Register(aside);
		registry.Register(aside with {
			Id = AskAgentFreshAside,
			Title = "Ask Agent in Fresh Context",
			Description = "Ask an unrelated question in a new side conversation with no main conversation history.",
			Aliases = ["aside", "unrelated question", "fresh context"],
		});

		registry.Register(new CommandDefinition {
			Id = RewindAgentConversation,
			Title = "Rewind Agent Conversation",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Continue the agent conversation from just before a prompt, with that prompt back in the composer. "
				+ "Files are not changed.",
			Aliases = ["rewind", "undo prompt", "edit last prompt"],
			When = "agentFocused && agentRewindable",
			ArgsSchemaJson = "{\"turnId\":{\"type\":\"string\",\"description\":\"Prompt turn to rewind before; omit for the latest prompt\"},"
				+ SessionCommands.StopBackgroundWorkArg + "}",
		});

		registry.Register(new CommandDefinition {
			Id = ManageAcpAgents,
			Title = "Manage ACP Agents…",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Install, update, or remove native agents from the official ACP Registry.",
			Aliases = ["ACP registry", "install agent", "manage agents", "add ACP agent"],
			KeybindingsActiveInModal = true,
		});

		// No default keybinding: a rarely-run setup flow, reachable from the palette, the welcome screen, and Claude.
		registry.Register(new CommandDefinition {
			Id = GettingStarted,
			Title = "Getting Started",
			RunsIn = CommandLocation.Web,
			Category = "Help",
			Description = "Open the Getting Started setup: pick a color theme, choose or install the default agent, "
				+ "and configure AI inference.",
			Aliases = ["setup", "onboarding", "first run", "tutorial", "welcome"],
		});

		// No default keybinding: only meaningful while an update is pending (the update indicator's
		// button is the primary affordance; the handler fails cleanly otherwise).
		registry.Register(new CommandDefinition {
			Id = RestartForUpdate,
			Title = "Restart Server Now for Update",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Update",
			Description = "Apply the pending update immediately instead of waiting for sessions to go idle. Refuses, naming "
				+ "the sessions whose work the restart would end, unless interrupt is true.",
			ArgsSchemaJson = "{\"interrupt\":{\"type\":\"boolean\",\"description\":\"Restart even though it ends running turns, scheduled wake-ups, background tasks and shell jobs\"}}",
			Aliases = ["restart for update", "apply update", "update now", "restart now"],
		});

		RegisterDesktopUpdate(CheckDesktopUpdate, "Check for Desktop Update",
			"Look for an update of the Weavie desktop app on the user's own device, and download it unless updates.mode is off.",
			null, ["check for updates", "weavie version"]);
		RegisterDesktopUpdate(DownloadDesktopUpdate, "Download Desktop Update",
			"Download the update found for the Weavie desktop app on the user's own device.", null, ["download update"]);
		RegisterDesktopUpdate(RestartDesktopUpdate, "Restart Desktop to Update",
			"Restart the Weavie desktop app on the user's own device into its downloaded update. The user confirms on screen "
			+ "when that would end work on the device; remote sessions keep running.", null, ["update weavie", "update desktop"]);
		RegisterDesktopUpdate(InstallDesktopUpdateOnQuit, "Install Desktop Update on Next Restart",
			"Install the Weavie desktop app's downloaded update once, the next time the user quits or restarts it; omit 'on' to toggle.",
			"{\"on\":{\"type\":\"boolean\",\"description\":\"Whether the next restart installs it\"}}", ["update on quit", "update on restart", "update later"]);
		RegisterDesktopUpdate(OpenDesktopReleasePage, "See What's New in Weavie Desktop",
			"Open the release page of the Weavie desktop app in the user's browser: the changes in, and downloads of, the "
			+ "update on offer, or the newest release when there is none.", null, ["release notes", "changelog", "download page"]);

		void RegisterDesktopUpdate(string id, string title, string description, string? args, string[] aliases) =>
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				Description = description,
				RunsIn = CommandLocation.Web,
				Owner = CommandOwner.Client,
				Category = "Update",
				When = "desktopUpdates",
				ArgsSchemaJson = args,
				Aliases = aliases,
			});

		registry.Register(new CommandDefinition {
			Id = RunTests,
			SharedExecutionLane = TestExecutionLane,
			Title = "Run Test",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Tests",
			Description = "Run tests for a file using this workspace's test profile — writes the command into the "
				+ "shell pane. Pass 'name' to run a single test, omit it to run the whole file.",
			Aliases = ["run test", "run tests", "run this test", "execute test"],
			ArgsSchemaJson = "{\"file\":{\"type\":\"string\",\"description\":\"Absolute path of the test file\"},"
				+ "\"name\":{\"type\":\"string\",\"description\":\"Composed test name to run a single test; omit to run the whole file\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = RunTestsInFile,
			SharedExecutionLane = TestExecutionLane,
			Title = "Run Tests in File",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Tests",
			Description = "Run every test in a file (the given 'file', or the active editor file) via the workspace test profile.",
			Aliases = ["run tests in file", "run file tests", "test this file", "run all tests in file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+alt+t" }],
			ArgsSchemaJson = "{\"file\":{\"type\":\"string\",\"description\":\"Absolute path of the test file; omit to use the active editor file\"}}",
		});

		// Web-handled: resolves the innermost matched test symbol at the cursor from the lens cache, then dispatches
		// RunTests {file, name}. editorFocused-gated so the chord is free elsewhere.
		registry.Register(new CommandDefinition {
			Id = RunTestAtCursor,
			Title = "Run Test at Cursor",
			RunsIn = CommandLocation.Web,
			Category = "Tests",
			Description = "Run the test at the editor cursor (the innermost test block containing it).",
			Aliases = ["run test at cursor", "run this test", "run current test"],
			When = "editorFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+alt+r" }],
		});

		// Terminal copy/paste are web-handled (they act on the live xterm selection) but write/read the OS
		// clipboard through the host. Gated terminalFocused so the chords are the editor's elsewhere; the copy
		// handler additionally declines (key falls through) when there's no selection. Copy can't use Ctrl+C
		// (SIGINT), so it takes Ctrl+Shift+C (+ ⌘C); paste has no such conflict and takes the plain $mod+v
		// (Ctrl+V / ⌘V). The off-platform copy chord (Ctrl+Shift+C on mac) is harmless — rare and terminal-gated.
		registry.Register(new CommandDefinition {
			Id = TerminalCopy,
			Title = "Copy",
			RunsIn = CommandLocation.Web,
			Category = "Terminal",
			Description = "Copy the focused terminal's selection to the clipboard. Does nothing when nothing is selected.",
			Aliases = ["copy", "copy selection", "terminal copy", "copy from terminal"],
			DefaultKeybindings = [
				new CommandKeybinding { Key = "ctrl+shift+c" },
				new CommandKeybinding { Key = "cmd+c" },
			],
			When = "terminalFocused",
		});

		registry.Register(new CommandDefinition {
			Id = TerminalPaste,
			Title = "Paste",
			RunsIn = CommandLocation.Web,
			Category = "Terminal",
			Description = "Paste the clipboard's text into the focused terminal.",
			Aliases = ["paste", "paste clipboard", "terminal paste", "paste into terminal"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+v" }],
			// Not on a browser shell: it can't read the clipboard programmatically, so this command (and its
			// palette row) would be a dead end there — Ctrl+V falls through to xterm's native paste instead.
			When = "terminalFocused && !browserShell",
		});

		registry.Register(new CommandDefinition {
			Id = AgentPaste,
			SharedExecutionLane = AgentInputExecutionLane,
			Title = "Paste",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Paste the local clipboard into the focused agent composer, including images.",
			Aliases = ["paste", "paste clipboard", "agent paste", "paste image"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+v" }],
			When = "agentPasteTargetFocused && !browserShell",
		});

		registry.Register(new CommandDefinition {
			Id = AgentSubmit,
			SharedExecutionLane = AgentInputExecutionLane,
			Title = "Submit Agent Prompt",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Submit the agent composer's draft.",
			Aliases = ["submit prompt", "run prompt", "send prompt", "agent submit"],
			DefaultKeybindings = [new CommandKeybinding { Key = "enter" }],
			// While a composer overlay (slash menu or control picker) is open, Enter drives it, not submission.
			When = "agentComposerFocused && !compact && !agentSlashMenuOpen && !agentControlPickerOpen",
		});

		registry.Register(new CommandDefinition {
			Id = AgentInterrupt,
			Title = "Interrupt Agent Turn",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Interrupt the active agent turn.",
			Aliases = ["interrupt", "stop agent", "cancel turn"],
			DefaultKeybindings = [new CommandKeybinding { Key = "escape" }],
			// While a composer overlay (slash menu or control picker) is open, Escape closes it, not the turn.
			When = "agentFocused && !agentSlashMenuOpen && !agentControlPickerOpen",
		});

		registry.Register(new CommandDefinition {
			Id = AgentJumpToTurn,
			Title = "Jump to Agent Turn",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Jump to the first agent output in the latest completed turn.",
			Aliases = ["jump to turn", "turn start", "start of response", "scroll up to turn"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+up" }],
			When = "agentFocused && agentTurnNavigable",
		});

		registry.Register(new CommandDefinition {
			Id = AgentJumpToLatest,
			Title = "Jump to Latest Agent Activity",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Jump to the latest agent activity and resume following new output.",
			Aliases = ["jump to latest", "latest activity", "scroll to bottom", "follow agent"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+down" }],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = AgentJumpToWorking,
			Title = "Jump to Working Card",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Jump to the walkthrough request focused in the card strip, or to the working card while the main conversation is idle.",
			ArgsSchemaJson = """{"rowId":{"type":"string","description":"The transcript card to focus explicitly."}}""",
			Aliases = ["working card", "running step", "workflow step", "what is running"],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = ToggleAgentAside,
			Title = "Collapse or Expand Card",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Collapse or expand the side conversation, subagent, or dashboard card last pressed or focused in the agent pane.",
			Aliases = ["collapse btw", "expand btw", "toggle side conversation", "collapse dashboard", "expand dashboard"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+b" }],
			// Only while the keyboard is in the agent pane, so Alt+B reaches a shell or the editor once it has moved there.
			When = "agentFocused && agentCardFocused",
			ArgsSchemaJson = "{\"kind\":{\"type\":\"string\",\"enum\":[\"aside\",\"dashboard\"]},"
				+ "\"conversationId\":{\"type\":[\"string\",\"null\"],\"description\":\"The card's conversation; null for the main one\"},"
				+ "\"dashboardId\":{\"type\":\"string\"},"
				+ "\"collapsed\":{\"type\":\"boolean\",\"description\":\"Collapse (true) or expand (false) the named card; name no card to toggle the focused one\"}}",
		});

		// Neither has a default keybinding: background work is occasional, and the roster already offers both.
		registry.Register(new CommandDefinition {
			Id = StopBackgroundTask,
			Title = "Stop Background Task",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Stop one of the agent's background tasks, or the most recently started one that can be stopped.",
			Aliases = ["stop task", "kill background", "stop workflow", "stop background shell"],
			When = "agentBackgroundActive",
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Background item id; omit for the most recently started stoppable task\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = OpenAgentCard,
			Title = "Open Card in Tab",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Open a dashboard, side conversation, subagent, chart or walkthrough of the agent pane as an editor tab that follows it live. From the keyboard it opens the one last pressed or focused.",
			Aliases = ["open dashboard", "open btw", "open aside", "open subagent", "open chart in tab"],
			When = "agentCardFocused",
			ArgsSchemaJson = "{\"kind\":{\"type\":\"string\",\"enum\":[\"subagent\",\"aside\",\"dashboard\",\"block\",\"walkthrough\"]},"
				+ "\"conversationId\":{\"type\":[\"string\",\"null\"],\"description\":\"The card's conversation; null for the main one\"},"
				+ "\"dashboardId\":{\"type\":\"string\"},\"blockId\":{\"type\":\"string\"},"
				+ "\"background\":{\"type\":\"boolean\",\"description\":\"Open without taking focus\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = OpenBackgroundItem,
			Title = "Open Background Work",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Open a subagent's transcript or a background task's state and result in an editor tab.",
			ShowInPalette = false,
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"Background item id\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = OpenFindingActivity,
			Title = "Open Finding Activity",
			Description = "Browse this session's findings and their revisions in an editor tab.",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			When = "agentFindingsAvailable",
			ArgsSchemaJson = """{"id":{"type":"string","description":"Finding to read, or omit to browse"}}""",
		});
		registry.Register(new CommandDefinition {
			Id = PeekAgentFinding,
			Title = "Quick Peek at Finding",
			Description = "Read the focused finding citation beside the result.",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			When = "agentFindingsAvailable",
		});
		registry.Register(new CommandDefinition {
			Id = ResizeFindingPeek,
			Title = "Resize Quick Peek",
			Description = "Focus the open Quick peek's drag edge to change its width with the left and right arrows.",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			When = "agentFindingPeekResizable",
		});
		registry.Register(new CommandDefinition {
			Id = ShowAgentFinding,
			Title = "Show Finding",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Show a finding the agent pinned in the agent pane, opened to its evidence.",
			ShowInPalette = false,
			ArgsSchemaJson = """{"id":{"type":"string","description":"The finding's id"},"conversationId":{"type":"string","description":"Owning side conversation, when applicable"}}""",
		});

		// Steps within the current card; bare arrows step only while a findings card has focus.
		foreach (var (id, title, description, key) in new[] {
			(PreviousAgentFinding, "Previous Finding", "Show the previous finding of the current findings card.", "left"),
			(NextAgentFinding, "Next Finding", "Show the next finding of the current findings card.", "right"),
		}) {
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				Description = description,
				RunsIn = CommandLocation.Web,
				Category = "Agent",
				DefaultKeybindings = [new CommandKeybinding { Key = key, When = "agentFindingCardFocused" }],
				When = "agentFocused",
			});
		}

		registry.Register(new CommandDefinition {
			Id = FocusAgentFinding,
			Title = "Focus Finding",
			Description = "Move keyboard focus into the current findings card, where the arrow keys step its findings and Space plays it.",
			Aliases = ["findings card", "read findings"],
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+f" }],
			When = "agentFocused && agentFindingsAvailable",
		});

		registry.Register(new CommandDefinition {
			Id = NotePlayWithoutPlainLanguage,
			Title = "Note Play Without Plain Language",
			Description = "Records that a finding was played without plain sentences, so Weavie can offer the plain-language setting.",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = EnablePlainLanguageFindings,
			Title = "Give Findings in Plain Language",
			Description = "Have agents give each finding in a few plain spoken sentences, so Play reads it without code names or symbols. "
				+ "Applies to sessions started after it.",
			Aliases = ["plain language findings", "spoken findings", "play findings"],
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
		});

		registry.Register(new CommandDefinition {
			Id = PlayAgentFinding,
			Title = "Play Finding",
			Description = "Play the shown finding one word at a time in its card; Space pauses and any other key stops.",
			Aliases = ["word stream", "speed read", "read aloud"],
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			// On a button inside the card, Space presses the button.
			DefaultKeybindings = [new CommandKeybinding { Key = "space", When = "agentFindingCardFocused && !agentFindingControlFocused" }],
			When = "agentFocused && agentFindingsAvailable",
		});

		registry.Register(new CommandDefinition {
			Id = PlayAgentResults,
			Title = "Play Results",
			Description = "Play the agent's latest Results reply one word at a time, its prose only; in a focused side conversation, play that conversation's latest reply. Space pauses and any other key stops.",
			Aliases = ["word stream", "speed read results", "read the reply", "play btw"],
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = ToggleTurnWork,
			Title = "Expand or Collapse Turn Activity",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Toggle the given turn activity row, or the latest one, including its subagents.",
			Aliases = ["subagents", "working", "turn steps"],
			When = "agentTurnWorkAvailable",
			ArgsSchemaJson = """{"rowId":{"type":"string","description":"Turn activity row to toggle; omit for the latest turn."}}""",
		});

		registry.Register(new CommandDefinition {
			Id = ToggleBackgroundWork,
			Title = "Expand or Collapse Background Work",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Show or hide the session’s background tasks and armed scripts.",
			Aliases = ["background tasks", "running work", "show background work"],
			When = "agentBackgroundRosterAvailable",
		});

		registry.Register(new CommandDefinition {
			Id = FocusAgentStrip,
			Title = "Focus Agent Strip",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Focus the strip above the agent composer: expanded dashboards and side conversations.",
			Aliases = ["dashboards", "btw", "cards"],
			When = "agentStripActive",
		});

		registry.Register(new CommandDefinition {
			Id = ToggleAgentToolOutput,
			Title = "Toggle Agent Tool Output",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Show or hide output for the focused tool call in expanded agent history, or the newest "
				+ "visible tool call when none is focused.",
			Aliases = ["show tool output", "hide tool output", "toggle tool output", "command output", "history output"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+o" }],
			When = "agentFocused && agentToolOutputAvailable",
			ArgsSchemaJson = "{\"outputId\":{\"type\":\"string\",\"description\":\"Visible tool output disclosure to toggle; omit to use the focused or newest one\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ViewAgentImage,
			Title = "View Agent Image",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Open the focused image or the latest displayed agent-pane image in the full-window viewer.",
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = ToggleAgentMermaidPreview,
			Title = "Toggle Mermaid Preview",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Toggle the focused Mermaid block between diagram and source, or the newest previewable "
				+ "Mermaid block when none is focused.",
			Aliases = ["toggle mermaid", "mermaid preview", "show mermaid source", "show mermaid diagram"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+m" }],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = AttachAgentSelection,
			Title = "Attach Selection to Prompt",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Attach highlighted reply or editor text to the next prompt.",
			Aliases = ["attach selection", "quote selection", "attach highlighted text"],
			When = "agentSelectionAttachable",
		});

		registry.Register(new CommandDefinition {
			Id = AskAgentAboutLine,
			Title = "Ask Agent About Line",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Ask the session agent a question with the cursor line of a pull request file as context.",
			When = "prCommentable && structuredAgent && !commentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = CommentAgentSelection,
			Title = "Comment on Selection",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Comment on highlighted reply or editor text, then send it or add it to the next prompt.",
			Aliases = ["comment selection", "annotate selection"],
			When = "agentSelectionAttachable",
		});

		registry.Register(new CommandDefinition {
			Id = SendAgentSelectionComment,
			Title = "Send Selection Comment",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Send the focused selection comment and its excerpt to the agent as its own prompt.",
			Aliases = ["ask about selection"],
			// Like the composer, a touch keyboard's Enter types a newline.
			DefaultKeybindings = [new CommandKeybinding { Key = "Enter", When = "agentSelectionCommentFocused && !compact" }],
			When = "agentSelectionCommentFocused",
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = AddAgentSelectionComment,
			Title = "Add Selection Comment to Context",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Attach the focused selection comment and its excerpt to the next prompt without sending.",
			Aliases = ["add comment to context", "attach comment"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Enter" }],
			When = "agentSelectionCommentFocused",
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = DismissInlineReplies,
			Title = "Dismiss Inline Replies",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Remove every agent reply shown under an editor selection in this session; the replies stay in the agent pane.",
			Aliases = ["clear inline replies", "close inline replies", "hide inline replies"],
			When = "agentInlineReplies",
		});

		registry.Register(new CommandDefinition {
			Id = ResizeInlineReply,
			Title = "Resize Inline Reply",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Focus the last selected inline reply’s bottom handle to change its height with the up and down arrows.",
			When = "agentResizableReplyOwned",
		});

		foreach (var (id, title, description, aliases) in new (string, string, string, string[])[] {
			(DismissInlineReply, "Dismiss Inline Reply", "Remove", ["close inline reply", "hide inline reply"]),
			(ToggleInlineReply, "Toggle Inline Reply", "Collapse or expand", ["collapse inline reply", "expand inline reply", "fold inline reply"]),
			(ReplyToInlineReply, "Reply to Inline Reply", "Ask a follow-up in", ["follow up inline", "ask again inline", "reply inline"]),
		}) {
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				RunsIn = CommandLocation.Web,
				Category = "Agent",
				Description = $"{description} the agent reply shown under an editor selection: the card you last pressed, else the one in view nearest the cursor, or the one named by id.",
				ArgsSchemaJson = "{\"id\":{\"type\":\"string\",\"description\":\"The inline reply's id; the card last pressed, else the one in view nearest the cursor, when omitted\"}}",
				Aliases = aliases,
				When = "agentInlineReplies",
			});
		}

		registry.Register(new CommandDefinition {
			Id = AttachAgentBlock,
			Title = "Attach Block to Prompt",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Attach all of the focused agent chart or table to the next prompt.",
			Aliases = ["attach chart", "attach table", "attach block"],
			When = "agentBlockFocused",
		});

		foreach (var (id, title, description) in new[] {
			(ReadAgentTable, "Table: Reading View", "Read the focused table with wrapped cells."),
			(ShowAgentTableSheet, "Table: Sheet View", "Scan the focused table in a compact grid."),
			(InspectAgentTable, "Table: Inspector View", "Browse the focused table one record at a time."),
			(ClearAgentTableFilters, "Clear Table Filters", "Show all rows in the focused agent table."),
			(ShowAgentTableRow, "Show Table Row Details", "Show the fields of the last focused row, or the first visible result. In a grid, repeat to collapse the row."),
		}) {
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				Description = description,
				RunsIn = CommandLocation.Web,
				Category = "Agent",
				When = "agentTableFocused",
			});
		}

		registry.Register(new CommandDefinition {
			Id = CommentAgentFinding,
			Title = "Comment on Finding",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Comment on the focused finding, then send it or add it to the next prompt.",
			Aliases = ["comment finding", "reply to finding", "steer from finding"],
			When = "agentFindingFocused",
		});

		registry.Register(new CommandDefinition {
			Id = StopAgentAside,
			Title = "Stop Side Conversation",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Stop the current turn in the focused side conversation or the one 'conversationId' names. The main conversation keeps working.",
			Aliases = ["stop btw", "stop aside", "stop question"],
			ArgsSchemaJson = """{"conversationId":{"type":"string","description":"The side conversation; omit for the focused side conversation"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = ToggleWalkthroughDetails,
			Title = "Toggle Walkthrough Details",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Show or hide the generated prompt and the link to the walkthrough's conversation on the focused request card.",
			When = "walkthroughRequestFocused",
		});

		registry.Register(new CommandDefinition {
			Id = RetryWalkthrough,
			Title = "Retry Walkthrough",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Generate the focused or named walkthrough again after it stopped or finished without publishing.",
			ArgsSchemaJson = """{"conversationId":{"type":"string","description":"The walkthrough request; omit for the focused card"}}""",
		});

		registry.Register(new CommandDefinition {
			Id = NextWalkthroughStop,
			Title = "Next Walkthrough Stop",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Scroll the focused walkthrough to its next stop.",
			Aliases = ["next stop", "walkthrough next"],
			When = "walkthroughFocused",
		});

		registry.Register(new CommandDefinition {
			Id = PreviousWalkthroughStop,
			Title = "Previous Walkthrough Stop",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Scroll the focused walkthrough to its previous stop.",
			Aliases = ["previous stop", "walkthrough back"],
			When = "walkthroughFocused",
		});

		registry.Register(new CommandDefinition {
			Id = CopyAgentCodeBlock,
			Title = "Copy Code",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Copy code in agent output to the clipboard: the inline code under the pointer, else the code "
				+ "in or around the focused link, else the focused code block, else the newest one.",
			Aliases = ["copy code", "copy command", "copy snippet", "copy code block"],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = TogglePlanMode,
			Title = "Toggle Agent Plan Mode",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Toggle Plan mode for the active agent conversation; the selected mode applies from the next turn.",
			Aliases = ["plan mode", "toggle plan", "agent plan", "plan"],
			DefaultKeybindings = [new CommandKeybinding { Key = "shift+tab" }],
			When = "agentFocused && !agentSlashMenuOpen && !agentControlPickerOpen",
		});

		registry.Register(new CommandDefinition {
			Id = OpenAgentPlan,
			Title = "Open Agent Plan",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Agent",
			Description = "Open the newest completed plan for the active agent in the editor.",
			Aliases = ["open plan", "show plan", "agent plan"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+p" }],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = SelectModel,
			Title = "Select Agent Model",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Choose the model for the active agent session. Opens a picker, or pass 'value' to set it "
				+ "directly; the change applies live from the next turn.",
			Aliases = ["select model", "change model", "switch model", "agent model", "model"],
			When = "agentFocused",
			ArgsSchemaJson = "{\"value\":{\"type\":\"string\",\"description\":\"Model id to select; omit to open the picker\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SelectRole,
			Title = "Select Agent Role",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Put the active agent session on a saved role: its model and options, for this session only. Opens the "
				+ "model and role menu, or pass 'value' to apply a role directly. Roles are listed by listWorkflows.",
			Aliases = ["select role", "change role", "switch role", "agent role", "preset", "agent preset", "role"],
			When = "agentFocused",
			ArgsSchemaJson = "{\"value\":{\"type\":\"string\",\"description\":\"Role name to apply; omit to open the menu\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SaveRole,
			Title = "Save Agent Role",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Save this session’s model and options as a named role for its provider and select it. Excludes permissions and plan mode. "
				+ "Omit 'name' for a prompt. Replacing an existing role requires 'replace' set to true.",
			Aliases = ["save role", "save preset", "save as role", "new role", "save model"],
			When = "agentFocused",
			ArgsSchemaJson = "{\"name\":{\"type\":\"string\",\"description\":\"Role name: lowercase words joined by hyphens; omit to be asked\"},"
				+ "\"replace\":{\"type\":\"boolean\",\"description\":\"Replace a role that already has this name\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ResetToRole,
			Title = "Reset Agent to Its Role",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Return the active agent session's model and options to what its role set, undoing changes made since.",
			Aliases = ["reset role", "reset model", "undo model change", "back to role"],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = MakeDefaultRole,
			Title = "Make Agent Default",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Use this session's model and options for new sessions with this provider. Follow a matching unchanged "
				+ "role when it preserves access. Otherwise save an independent default. Permissions and existing sessions stay as they are.",
			Aliases = ["make default", "set default model", "default role", "default model", "new sessions start like this"],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = ApplyDefault,
			Title = "Apply Default Agent Model",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Apply the provider's independently saved model and options to this session.",
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = SetDefaultPermissions,
			Title = "Set Default Agent Permissions…",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Review and confirm this session's access settings for new sessions with this provider. Never saves plan mode.",
			Aliases = ["set default permissions", "default approvals", "default sandbox"],
			When = "agentFocused",
		});

		registry.Register(new CommandDefinition {
			Id = SelectApprovalPolicy,
			Title = "Select Agent Approvals",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Choose when the active agent asks for approval. Opens a picker, or pass 'value' to set it "
				+ "directly; the change applies live from the next turn.",
			Aliases = ["select approvals", "approval policy", "change approvals", "permission mode"],
			When = "agentFocused",
			ArgsSchemaJson = "{\"value\":{\"type\":\"string\",\"description\":\"Approval policy to select; omit to open the picker\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SelectSandbox,
			Title = "Select Agent Sandbox",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Choose what the active agent is allowed to touch. Opens a picker, or pass 'value' to set it "
				+ "directly; the change applies live from the next turn.",
			Aliases = ["select sandbox", "sandbox mode", "change sandbox", "agent permissions"],
			When = "agentFocused",
			ArgsSchemaJson = "{\"value\":{\"type\":\"string\",\"description\":\"Sandbox mode to select; omit to open the picker\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SelectEffort,
			Title = "Select Agent Effort",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Choose how hard the active agent reasons. Opens a picker, or pass 'value' to set it "
				+ "directly; the change applies live from the next turn.",
			Aliases = ["select effort", "reasoning effort", "change effort", "agent effort", "effort"],
			When = "agentFocused",
			ArgsSchemaJson = "{\"value\":{\"type\":\"string\",\"description\":\"Effort id to select; omit to open the picker\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ToggleFastMode,
			Title = "Toggle Agent Fast Mode",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Turn Fast Mode on or off for the active agent session, where the model supports it; the "
				+ "change applies live from the next turn.",
			Aliases = ["toggle fast mode", "fast mode", "agent fast", "priority tier", "fast"],
			When = "agentFocused",
		});

		// Approval decisions answer the newest pending request, so the keyboard path mirrors clicking the newest
		// card's buttons. Alt-chords: the composer keeps plain typing (steering stays available mid-approval).
		registry.Register(new CommandDefinition {
			Id = AgentApprove,
			Title = "Approve Agent Request",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Accept the agent's pending approval request.",
			Aliases = ["approve", "accept request", "allow tool", "yes"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+y" }, PlanReviewBinding("alt+y")],
			When = "agentFocused && agentApprovalPending",
		});

		registry.Register(new CommandDefinition {
			Id = AgentApproveForSession,
			Title = "Approve Agent Request For Session",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Accept the agent's pending approval request for the rest of the session.",
			Aliases = ["approve for session", "always allow", "accept for session"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+shift+y" }, PlanReviewBinding("alt+shift+y")],
			When = "agentFocused && agentApprovalPending",
		});

		registry.Register(new CommandDefinition {
			Id = AgentDecline,
			Title = "Decline Agent Request",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Decline the agent's pending approval request.",
			Aliases = ["decline", "deny request", "reject tool", "no"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+n" }, PlanReviewBinding("alt+n")],
			When = "agentFocused && agentApprovalPending",
		});

		registry.Register(new CommandDefinition {
			Id = AgentDeclineInput,
			Title = "Decline Agent Input Request",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Decline the agent's pending input or browser request.",
			Aliases = ["decline input", "deny question", "decline browser request", "no"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+n" }],
			When = "agentFocused && agentInputPending",
		});

		registry.Register(new CommandDefinition {
			Id = AgentCancelInput,
			Title = "Cancel Agent Input Request",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Dismiss the agent's pending input or browser request as cancelled.",
			Aliases = ["cancel input", "dismiss question", "cancel browser request"],
			When = "agentFocused && agentInputPending",
		});

		registry.Register(new CommandDefinition {
			Id = AgentAcceptInput,
			Title = "Submit Agent Input",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Submit the current answers to the agent's pending input request.",
			Aliases = ["submit agent input", "answer question", "accept input"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+enter" }],
			When = "agentFocused && agentInputPending",
		});

		registry.Register(new CommandDefinition {
			Id = AgentAnswerByIndex,
			Title = "Answer Agent Question by Number",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Answer the agent's pending choice question with its Nth option (1-based).",
			Aliases = ["answer question", "choose option", "pick answer"],
			DefaultKeybindings = IndexedKeybindings("alt"),
			When = "agentFocused && agentChoicePending",
			ShowInPalette = false,
			ArgsSchemaJson = "{\"index\":{\"type\":\"integer\",\"minimum\":1,\"description\":\"1-based option number\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = AgentAuthenticate,
			Title = "Authenticate Agent",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Start the first advertised method for the agent's pending authentication request.",
			Aliases = ["authenticate agent", "sign in agent", "log in agent"],
			When = "agentFocused && agentAuthenticationPending",
		});

		registry.Register(new CommandDefinition {
			Id = ReloadAcpAgents,
			Title = "Reload ACP Agents",
			RunsIn = CommandLocation.Web,
			Category = "Agent",
			Description = "Reload and validate installed and custom ACP launch definitions from disk.",
			Aliases = ["reload acp agents", "refresh custom agents"],
			When = "acpRegistryOpen",
		});

		// Clear the focused terminal's scrollback. Right-click surface only (no chord — many shells own Ctrl+L);
		// palette-visible under terminal focus for discovery.
		registry.Register(new CommandDefinition {
			Id = TerminalClear,
			Title = "Clear",
			RunsIn = CommandLocation.Web,
			Category = "Terminal",
			Description = "Clear the focused terminal's scrollback.",
			Aliases = ["clear", "clear terminal", "clear scrollback", "cls"],
			When = "terminalFocused",
		});

		// Editor clipboard actions: web-handled, they trigger Monaco's own copy/cut/paste so the chords stay
		// Monaco's (no Weavie keybinding to double-handle Ctrl+C/X/V). Right-click surface + palette discovery,
		// gated to editor focus.
		registry.Register(new CommandDefinition {
			Id = EditorCopy,
			Title = "Copy",
			RunsIn = CommandLocation.Web,
			Category = "Edit",
			Description = "Copy the editor selection to the clipboard.",
			Aliases = ["copy", "copy selection", "editor copy"],
			When = "editorFocused",
		});

		registry.Register(new CommandDefinition {
			Id = EditorCut,
			Title = "Cut",
			RunsIn = CommandLocation.Web,
			Category = "Edit",
			Description = "Cut the editor selection to the clipboard.",
			Aliases = ["cut", "cut selection", "editor cut"],
			When = "editorFocused",
		});

		registry.Register(new CommandDefinition {
			Id = EditorPaste,
			Title = "Paste",
			RunsIn = CommandLocation.Web,
			Category = "Edit",
			Description = "Paste the clipboard into the editor at the cursor.",
			Aliases = ["paste", "paste clipboard", "editor paste"],
			When = "editorFocused",
		});

		// Code-intelligence actions (right-click surface + palette + Claude): web-handled, they trigger the
		// matching Monaco action, whose LSP provider does the work. Monaco's own chords are re-declared as Weavie
		// keybindings so the menu advertises them; the capture-phase resolver runs the action once, before Monaco.
		registry.Register(new CommandDefinition {
			Id = EditorGoToDefinition,
			Title = "Go to Definition",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Jump to the definition of the symbol at the editor cursor. Does nothing when no "
				+ "definition is known (e.g. no language server for the file).",
			Aliases = ["go to definition", "goto definition", "jump to definition", "definition"],
			When = "editorFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "F12" }],
		});

		registry.Register(new CommandDefinition {
			Id = EditorPeekDefinition,
			Title = "Peek Definition",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Show the definition of the symbol at the editor cursor in an inline peek view without "
				+ "leaving the file; Alt+Click a symbol does the same. Does nothing when no definition is known "
				+ "(e.g. no language server for the file).",
			Aliases = ["peek definition", "peek", "preview definition", "show definition inline"],
			When = "editorFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "Alt+F12" }],
		});

		registry.Register(new CommandDefinition {
			Id = EditorGoToReferences,
			Title = "Find All References",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "List every reference to the symbol at the editor cursor in a peek view. Does nothing "
				+ "when no references are known (e.g. no language server for the file).",
			Aliases = ["find all references", "find references", "references", "go to references", "usages"],
			When = "editorFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "Shift+F12" }],
		});

		registry.Register(new CommandDefinition {
			Id = EditorRename,
			Title = "Rename Symbol",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Rename the symbol at the editor cursor across the workspace. Does nothing when the "
				+ "symbol can't be renamed (e.g. no language server for the file).",
			Aliases = ["rename symbol", "rename", "refactor rename"],
			When = "editorFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "F2" }],
		});

		// Toggle Weavie in/out of the foreground via the GLOBAL hotkey ctrl+` so it fires even when another app
		// is focused (an in-app keydown can't reach an unfocused window). Literal ctrl (not $mod): Cmd+` is the
		// macOS "cycle windows" shortcut. Not in the palette but reachable by Claude over runCommand.
		registry.Register(new CommandDefinition {
			Id = ToggleWindow,
			Title = "Toggle Weavie Window",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "View",
			Description = "Toggle the Weavie window: bring it to the foreground when another app is in front, "
				+ "or hand focus back to the previously focused window (dropping Weavie behind) when it's already focused.",
			Aliases = ["toggle weavie", "show or hide weavie", "focus weavie", "hide weavie", "bring to front", "raise window"],
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+`", Global = true }],
			ShowInPalette = false,
		});

		// Inline-diff navigation + actions (the floating diff toolbar), all web-handled. The handlers DECLINE
		// (let the key fall through to the editor) when no diff is active, so these safely reuse familiar editor
		// chords. Each chord carries a per-binding `!terminalFocused` guard so it never fires while a terminal
		// holds focus — Ctrl+Backspace in Claude must delete a word, not revert a hunk. A command-level
		// `diffActive` guard keeps them out of the palette unless a diff/review is actually in play, so an empty
		// workspace doesn't lead with commands that silently no-op (#137).
		registry.Register(new CommandDefinition {
			Id = NextChange,
			Title = "Next Change",
			RunsIn = CommandLocation.Web,
			Category = "Diff",
			When = "diffActive",
			Description = "Jump to the next change in the inline diff.",
			Aliases = ["next change", "next diff", "next hunk", "go to next change"],
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+$mod+Down", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = ReviseSelection,
			Title = "Revise Selection",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Rewrite the selected lines in place against an instruction you type. The selection is "
				+ "tinted while the model works, and the edit is one undo step.",
			Aliases = ["revise", "rewrite selection", "shorten comment", "reword"],
			When = "editorFocused",
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+shift+e" }],
		});

		registry.Register(new CommandDefinition {
			Id = PrevChange,
			Title = "Previous Change",
			RunsIn = CommandLocation.Web,
			Category = "Diff",
			When = "diffActive",
			Description = "Jump to the previous change in the inline diff.",
			Aliases = ["previous change", "prev change", "previous diff", "previous hunk"],
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+$mod+Up", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = AcceptChange,
			Title = "Keep Change",
			RunsIn = CommandLocation.Web,
			Category = "Diff",
			When = "diffActive",
			Description = "Keep the proposed edit under review (default-mode openDiff), or — in post-turn review "
				+ "(acceptEdits/bypass) — keep at the toolbar's current scope (this change, file, or all) and advance.",
			Aliases = ["accept change", "keep change", "keep edit", "keep hunk", "accept edit"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Enter", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = RejectChange,
			Title = "Revert Change",
			RunsIn = CommandLocation.Web,
			Category = "Diff",
			When = "diffActive",
			Description = "Reject the proposed edit under review (default-mode openDiff), or — in post-turn review "
				+ "(acceptEdits/bypass) — revert at the toolbar's current scope (this change, file, or all) and advance.",
			Aliases = ["reject change", "revert hunk", "reject edit", "discard proposal"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Backspace", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = UndoChange,
			Title = "Undo All Changes",
			RunsIn = CommandLocation.Web,
			Category = "Diff",
			When = "diffActive",
			Description = "Revert the whole accumulated review set on disk (acceptEdits/bypass mode).",
			Aliases = ["undo change", "undo turn", "revert changes", "revert turn", "undo all"],
		});

		// Diff Against: arm the read-only review navigator (the PR-review surface) with the working tree diffed
		// against any ref, from its merge-base with HEAD. Run without a 'ref', the page asks for one first.
		registry.Register(new CommandDefinition {
			Id = DiffAgainst,
			Title = "Diff Against…",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Diff",
			Description = "Review the working tree's diff against a branch, tag, or commit in the inline-diff "
				+ "navigator. Diffs from the ref's merge-base with HEAD, so against a branch it shows only this "
				+ "side's changes. From the palette it asks for the ref.",
			Aliases = ["diff against", "diff against branch", "compare against", "diff vs", "review diff against", "compare with branch"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+d" }],
			ArgsSchemaJson = "{\"ref\":{\"type\":\"string\",\"description\":\"Branch, tag, or commit to diff against; required\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = DiffAgainstBranchBase,
			Title = "Review Branch",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Diff",
			Description = "Review everything this branch changes: the working tree against the repository's default "
				+ "branch from their merge-base, opening on the session overview with the branch's commits.",
			Aliases = ["review branch", "branch diff", "diff branch", "diff against main", "diff against base",
				"review whole branch", "branch changes"],
		});

		registry.Register(new CommandDefinition {
			Id = DiffAgainstParent,
			Title = "Diff Against Parent",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Diff",
			Description = "Review the working tree's diff against HEAD's parent commit — the last commit's changes "
				+ "plus anything uncommitted.",
			Aliases = ["diff against parent", "diff last commit", "review last commit", "show last commit"],
		});

		registry.Register(new CommandDefinition {
			Id = DiffAgainstHead,
			Title = "Diff Against HEAD",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Diff",
			Description = "Review the working tree's uncommitted changes (its diff against HEAD) in the inline-diff navigator.",
			Aliases = ["diff against head", "uncommitted changes", "review uncommitted changes", "working tree diff", "diff working tree"],
		});

		// Blame: the faded per-line annotation and the popover behind it. The toggle flips the `editor.gitBlame`
		// setting (Core, so it persists); showing the popover needs the editor's cursor, so that half is web-run.
		registry.Register(new CommandDefinition {
			Id = ToggleBlame,
			Title = "Toggle Git Blame Annotations",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "Git",
			Description = "Show or hide the faded blame annotations (the 'editor.gitBlame' setting). Turning them "
				+ "back on restores the default, the cursor's line only; set 'editor.gitBlame' to 'all' to annotate "
				+ "every line that starts a commit's run.",
			Aliases = ["toggle blame", "toggle git blame", "show blame", "hide blame", "blame annotations",
				"toggle gitlens", "line authorship"],
		});

		registry.Register(new CommandDefinition {
			Id = ShowBlame,
			Title = "Show Blame for This Line",
			RunsIn = CommandLocation.Web,
			Category = "Git",
			When = "editorFocused",
			Description = "Open the blame popover for the cursor's line: the commit that wrote it, the change it "
				+ "came from, its pull request, and the other commits that touched the line or the file.",
			Aliases = ["show blame", "blame this line", "who wrote this", "line history", "commit for this line",
				"open blame", "blame popover"],
		});

		// Post-turn review (acceptEdits/bypass): inline in the editor via the diff toolbar, a 2D navigator
		// (Up/Down = hunks, Left/Right = files) on ctrl+$mod — plain Ctrl on Win/Linux, ⌃⌘ on Mac so ⌘+arrows
		// keep their macOS line/document meaning. Web-handled; the handlers DECLINE when no review diff is
		// active, so Ctrl+Left/Right keep their Win/Linux word-nav meaning outside a review.
		registry.Register(new CommandDefinition {
			Id = ReviewOpen,
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+u", When = "!terminalFocused" }],
			Title = "Review Changes",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Review",
			Description = "Open the unified overview of every pending review file and its diff, where it was left. "
				+ "Pass path and line to open it at that change.",
			Aliases = ["review changes", "review turn", "turn review", "review", "changed files", "unified review"],
			When = "reviewAvailable",
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to open at\"},\"line\":{\"type\":\"integer\",\"description\":\"1-based line to reveal with path\"}}",
		});

		// Registered after ReviewOpen, so it has their shared key while a review is showing.
		registry.Register(new CommandDefinition {
			Id = ReviewSwitchView,
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+u", When = "reviewShowing && !terminalFocused" }],
			Title = "Switch Review View",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "While a review is showing, switch between the unified and file-focused review, keeping the "
				+ "current file and change. Pass path and line to switch to that line in the file-focused review.",
			Aliases = ["switch review view", "file review", "open line in file"],
			When = "reviewShowing",
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to show\"},\"line\":{\"type\":\"integer\",\"description\":\"1-based line to reveal with path\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ReviewOverview,
			Title = "Show Session Overview",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Review",
			Description = "Open the session overview at the top of the review tab: the branch or pull request, its "
				+ "description, checks, reviewers, and conversation, the commits under review, and the changed files.",
			Aliases = ["session overview", "pr overview", "pull request overview", "branch overview", "front door",
				"show overview", "pr description", "pr checks"],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewClose,
			Title = "Close Diff",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			When = "reviewClosable",
			Description = "Close the diff and discard its review state; opening it again starts over.",
			Aliases = ["close review", "finish review"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+alt+w", When = "!terminalFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewToggleFile,
			Title = "Toggle Review File",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			When = "unifiedReviewActive && editorFocused",
			Description = "Expand or collapse the current file's diff in unified review.",
			Aliases = ["toggle review file", "collapse review file", "expand review file", "fold review file"],
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to toggle; omit for the current file\"}}",
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+[" }],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewToggleContext,
			Title = "Toggle Full File (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			When = "unifiedReviewActive && editorFocused",
			Description = "Show every unchanged line of the current unified-review file, or collapse them back around its changes.",
			Aliases = ["show full file", "expand diff", "expand context", "show unchanged lines", "collapse context"],
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to expand; omit for the current file\"}}",
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+]" }],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewToggleTests,
			Title = "Toggle All Tests (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			When = "unifiedReviewActive && editorFocused",
			Description = "Open every collapsed test of the current unified-review test file, or collapse them all when none is collapsed.",
			Aliases = ["toggle tests", "collapse tests", "expand tests", "fold tests", "show tests"],
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to toggle; omit for the current file\"}}",
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+\\" }],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewNextFile,
			Title = "Next File (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Walk to the next changed file in the post-turn review set, landed on its first change.",
			Aliases = ["next file in review", "next changed file", "next review file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+$mod+Right", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewPrevFile,
			Title = "Previous File (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Walk to the previous changed file in the post-turn review set, landed on its first change.",
			Aliases = ["previous file in review", "previous changed file", "prev review file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+$mod+Left", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = ReviewGoToFile,
			Title = "Go to File (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			When = "unifiedReviewActive",
			Description = "Jump the unified review to a changed file. Without a path, open a filterable list of the review's files.",
			Aliases = ["switch review file", "pick review file", "review file list", "changed files list"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+alt+p", When = "!terminalFocused && !commentFocused" }],
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to jump to; omit to open the file list\"}}",
		});

		// File-scoped review actions. Scope now rides the toolbar's sticky picker (Keep/Revert at file scope =
		// Ctrl+Enter/Ctrl+Backspace with the picker on "File"), so these carry no chord of their own — they stay
		// palette + Claude entries. The Shift+Enter/Shift+Backspace chords they used to own are now Undo Keep/Revert.
		registry.Register(new CommandDefinition {
			Id = KeepFile,
			Title = "Keep File (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Keep every change in the target review file (mark them reviewed); file review advances to the next file.",
			Aliases = ["keep file", "keep this file", "accept file", "keep whole file"],
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to keep; omit for the active file\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = RevertFile,
			Title = "Revert File (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Revert every change in the target review file back to its turn baseline on disk (confirms first).",
			Aliases = ["revert file", "revert this file", "discard file", "undo file"],
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Review file to revert; omit for the active file\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = KeepAll,
			Title = "Keep All Changes (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Keep all remaining changes; a branch or pull request review stays open.",
			Aliases = ["keep all", "keep all changes", "accept all", "accept turn", "keep everything"],
		});

		// Review undo/redo. The modifier picks direction: Shift+Enter undoes the last keep, Shift+Backspace the
		// last revert (the inverse of the plain Keep/Revert chords). Both carry the `!terminalFocused` guard and
		// decline (fall through) when there's nothing of that kind to undo. Redo is palette/toolbar only.
		registry.Register(new CommandDefinition {
			Id = UndoKeep,
			Title = "Undo Keep (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Undo the most recent Keep — bring its change back into the pending review set.",
			Aliases = ["undo keep", "undo accept", "unkeep", "undo last keep"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+Enter", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = UndoRevert,
			Title = "Undo Revert (Review)",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Undo the most recent Revert — restore its change on disk.",
			Aliases = ["undo revert", "undo reject", "restore reverted", "undo last revert"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+Backspace", When = "!terminalFocused && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = RedoReview,
			Title = "Redo Review Action",
			RunsIn = CommandLocation.Web,
			Category = "Review",
			Description = "Re-apply the most recently undone review action (the counterpart to Undo Keep / Undo Revert).",
			Aliases = ["redo review", "redo keep", "redo revert", "redo change"],
		});

		// Pull request comments: the session branch's PR threads render inline wherever its changed files are
		// open. Submit/Cancel only bind while a comment box has focus, and every Keep/Revert/nav chord above
		// carries `!commentFocused`, so typing in a comment never acts on the review.
		registry.Register(new CommandDefinition {
			Id = PullRequestComment,
			Title = "Comment on Line (Pull Request)",
			RunsIn = CommandLocation.Web,
			Category = "Pull Request",
			When = "prCommentable",
			Description = "Open a comment box on the cursor's line of a file this session's pull request changes; "
				+ "submitting posts it to the pull request.",
			Aliases = ["comment", "add comment", "pr comment", "review comment", "comment on line", "comment on pull request"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+alt+c", When = "prCommentable && !commentFocused" }],
		});

		registry.Register(new CommandDefinition {
			Id = PullRequestSubmitComment,
			Title = "Submit Comment",
			RunsIn = CommandLocation.Web,
			Category = "Pull Request",
			Description = "Add the focused pull request comment or reply to your pending review, save an edit, or submit the review summary.",
			Aliases = ["submit comment", "add to review", "start review", "save comment"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Enter", When = "prCommentFocused" }],
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = PullRequestPostCommentNow,
			Title = "Comment Now",
			RunsIn = CommandLocation.Web,
			Category = "Pull Request",
			Description = "Post the focused pull request comment or reply immediately instead of adding it to a review.",
			Aliases = ["comment now", "post comment", "single comment", "send comment"],
			When = "prCommentFocused && !prReviewPending",
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = PullRequestFinishReview,
			Title = "Finish Review…",
			RunsIn = CommandLocation.Web,
			Category = "Pull Request",
			Description = "Submit your pull request review with a summary, as Comment, Approve, or Request changes.",
			Aliases = ["submit review", "approve", "request changes", "finish review", "pending review"],
			When = "prReviewable",
		});

		registry.Register(new CommandDefinition {
			Id = PullRequestDiscardReview,
			Title = "Discard Pending Review",
			RunsIn = CommandLocation.Web,
			Category = "Pull Request",
			Description = "Delete your pending pull request review and every comment in it, after confirming.",
			Aliases = ["discard review", "delete pending review", "cancel review"],
			When = "prReviewPending",
		});

		registry.Register(new CommandDefinition {
			Id = PullRequestCancelComment,
			Title = "Cancel Comment",
			RunsIn = CommandLocation.Web,
			Category = "Pull Request",
			Description = "Close the focused pull request comment box; its draft is kept for when it reopens.",
			Aliases = ["cancel comment", "discard comment", "close comment box"],
			DefaultKeybindings = [new CommandKeybinding { Key = "Escape", When = "prCommentFocused" }],
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = PullRequestToggleComments,
			Title = "Toggle Pull Request Comments",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "Pull Request",
			Description = "Show or hide pull request review comments in every editor, and in Next Comment or Hint "
				+ "(the 'editor.reviewComments' setting).",
			ArgsSchemaJson = Configuration.ReviewItemCommands.ArgsSchemaJson,
			Aliases = ["toggle pr comments", "show pr comments", "hide pr comments", "toggle review comments",
				"pull request comments"],
		});

		// Editor tabs. closeTab / nextTab / prevTab are gated to editor focus (a tab key shouldn't act while a
		// terminal holds focus). next/prev use literal ctrl (not $mod) — Cmd+Tab is the macOS app switcher — and
		// share the chord with session next/prev under !editorFocused (the exact complement of this guard). The
		// bulk closes + pin take an optional `path` so the context menu targets the right-clicked tab while the
		// palette acts on the active one.
		string tabPathArgs = "{\"path\":{\"type\":\"string\",\"description\":\"Absolute path of the target tab; omit to act on the active tab\"}}";

		registry.Register(new CommandDefinition {
			Id = CloseTab,
			Title = "Close Editor",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Close the active editor tab (or the tab named in 'path').",
			Aliases = ["close tab", "close editor", "close file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+w" }],
			When = "editorFocused",
			ArgsSchemaJson = tabPathArgs,
		});

		registry.Register(new CommandDefinition {
			Id = NextTab,
			Title = "Next Editor",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Activate the next editor tab (wraps around).",
			Aliases = ["next tab", "next editor", "next file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+Tab" }],
			When = "editorFocused",
		});

		registry.Register(new CommandDefinition {
			Id = PrevTab,
			Title = "Previous Editor",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Activate the previous editor tab (wraps around).",
			Aliases = ["previous tab", "prev tab", "previous editor", "previous file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "ctrl+Shift+Tab" }],
			When = "editorFocused",
		});

		registry.Register(new CommandDefinition {
			Id = CloseAllTabs,
			Title = "Close All Editors",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Close all editor tabs except pinned ones.",
			Aliases = ["close all tabs", "close all editors", "close all files"],
		});

		registry.Register(new CommandDefinition {
			Id = CloseOtherTabs,
			Title = "Close Other Editors",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Close every editor tab except the target one and pinned tabs.",
			Aliases = ["close other tabs", "close others", "close other editors"],
			ArgsSchemaJson = tabPathArgs,
		});

		registry.Register(new CommandDefinition {
			Id = CloseTabsToLeft,
			Title = "Close Editors to the Left",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Close non-pinned editor tabs to the left of the target tab.",
			Aliases = ["close tabs to the left", "close left", "close editors to the left"],
			ArgsSchemaJson = tabPathArgs,
		});

		registry.Register(new CommandDefinition {
			Id = CloseTabsToRight,
			Title = "Close Editors to the Right",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Close non-pinned editor tabs to the right of the target tab.",
			Aliases = ["close tabs to the right", "close right", "close editors to the right"],
			ArgsSchemaJson = tabPathArgs,
		});

		registry.Register(new CommandDefinition {
			Id = TogglePinTab,
			Title = "Pin / Unpin Editor",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Pin or unpin an editor tab. Pinned tabs are compact, stay furthest-left, and survive "
				+ "Close All / Close Others.",
			Aliases = ["pin tab", "unpin tab", "pin editor", "unpin editor", "toggle pin"],
			ArgsSchemaJson = tabPathArgs,
		});

		// The near-universal Ctrl+Shift+T. The handler declines (key falls through) when there's nothing to
		// reopen, so the chord is harmless with no closed tabs.
		registry.Register(new CommandDefinition {
			Id = ReopenClosed,
			Title = "Reopen Closed Editor",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Reopen the most recently closed editor tab.",
			Aliases = ["reopen closed editor", "reopen closed tab", "reopen tab", "restore closed tab", "undo close tab"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+t" }],
		});

		// Back / forward through visited editor locations and fullscreen panes — a browser/IDE-style navigation
		// history. Web-handled.
		// The traditional bindings: the back/forward mouse buttons (the MouseBack / MouseForward key tokens,
		// resolved by the web's mousedown resolver) plus Alt+Left / Alt+Right. The Alt chords carry a per-binding
		// `!terminalFocused` guard so a focused terminal keeps its Alt+arrow word-nav; the mouse buttons conflict
		// with nothing, so they bind unguarded. The handlers DECLINE (the event falls through) when there's no
		// history to step to in that direction.
		registry.Register(new CommandDefinition {
			Id = NavigateBack,
			Title = "Go Back",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Go back to the previous editor location (file + line) or fullscreen pane in the navigation history. "
				+ "Also driven by the back mouse button.",
			Aliases = ["go back", "navigate back", "back", "previous location", "go to previous location"],
			When = "navigationBackAvailable",
			DefaultKeybindings = [
				new CommandKeybinding { Key = "alt+Left", When = "!terminalFocused" },
				new CommandKeybinding { Key = "MouseBack" },
			],
		});

		registry.Register(new CommandDefinition {
			Id = NavigateForward,
			Title = "Go Forward",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Go forward to the next editor location (file + line) or fullscreen pane in the navigation history. "
				+ "Also driven by the forward mouse button.",
			Aliases = ["go forward", "navigate forward", "forward", "next location", "go to next location"],
			When = "navigationForwardAvailable",
			DefaultKeybindings = [
				new CommandKeybinding { Key = "alt+Right", When = "!terminalFocused" },
				new CommandKeybinding { Key = "MouseForward" },
			],
		});

		// Copy an editor tab's name / repo-relative / absolute path to the clipboard — the tab menu's Copy
		// submenu. Web-handled (the clipboard write follows the served browser vs native WebView split, like
		// terminal copy); each takes an optional `path` so the menu targets the right-clicked tab while the
		// palette / Claude act on the active one. Gated editorFocused so the palette rows aren't dead with no
		// editor open.
		registry.Register(new CommandDefinition {
			Id = CopyTabName,
			Title = "Copy Name",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Copy the editor tab's file name to the clipboard.",
			Aliases = ["copy name", "copy file name", "copy filename"],
			When = "editorFocused",
			ArgsSchemaJson = tabPathArgs,
		});

		registry.Register(new CommandDefinition {
			Id = CopyTabRelativePath,
			Title = "Copy Relative Path",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Copy the editor tab's path relative to the repository root to the clipboard.",
			Aliases = ["copy relative path", "copy repo path", "copy relative file path"],
			When = "editorFocused",
			ArgsSchemaJson = tabPathArgs,
		});

		registry.Register(new CommandDefinition {
			Id = CopyTabPath,
			Title = "Copy Path",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Copy the editor tab's absolute path to the clipboard.",
			Aliases = ["copy path", "copy absolute path", "copy full path", "copy file path"],
			When = "editorFocused",
			ArgsSchemaJson = tabPathArgs,
		});

		// New File is gated "!terminalFocused" (not "editorFocused") so $mod+n works anywhere except a terminal
		// (where Ctrl+N is readline next-history), including before any tab is open. Save is gated editorFocused
		// so the terminal keeps Ctrl+S = XOFF when it has focus.
		registry.Register(new CommandDefinition {
			Id = NewFile,
			Title = "New File",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Open a new scratch (untitled) editor buffer. It persists like any open file; saving "
				+ "prompts for a name and location.",
			Aliases = ["new file", "new scratch", "untitled", "create file"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+n" }],
			When = "!terminalFocused",
		});

		registry.Register(new CommandDefinition {
			Id = SaveFile,
			Title = "Save",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Save the active editor. Real files autosave continuously; a scratch (untitled) buffer "
				+ "prompts for a name and location.",
			Aliases = ["save", "save file", "save as", "save editor"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+s" }],
			When = "editorFocused",
		});

		// Recent files: a dropdown in the editor tab bar listing frecency-ranked recently-opened files. Web-handled
		// (the dropdown lives in the tab strip).
		registry.Register(new CommandDefinition {
			Id = OpenRecentFiles,
			Title = "Open Recent File",
			RunsIn = CommandLocation.Web,
			Category = "Navigation",
			Description = "Open the recent-files dropdown in the editor tab bar to reopen a recently-used file.",
			Aliases = ["recent files", "open recent", "recently opened", "reopen recent file"],
		});

		// Toggle the active file between Source (Monaco) and a rendered Preview. Gated to
		// editorFocused; the handler additionally DECLINES (key falls through to Monaco) for a file type with no
		// preview, so the chord is harmless on, say, a .cs file. The focus-editor re-press (ctrl+<editor#> while
		// the editor is already focused) routes through the same handler.
		registry.Register(new CommandDefinition {
			Id = ToggleEditorPreview,
			Title = "Toggle Preview",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Switch the active file between Source (the Monaco editor) and a rendered Preview. "
				+ "Does nothing for file types without a preview.",
			Aliases = ["toggle preview", "preview", "markdown preview", "render markdown", "svg preview", "render svg", "show preview", "source view"],
			When = "editorFocused",
		});

		// Zoom a preview embed (image / Mermaid diagram) into a full-window lightbox. The handler DECLINES
		// when the active view has no embeds, so in the Monaco editor the chord falls through (it's redo on
		// some platforms).
		registry.Register(new CommandDefinition {
			Id = ZoomEmbed,
			Title = "Zoom Embed",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Open the current preview's image or Mermaid diagram in a full-window lightbox; run "
				+ "again (or use the arrow keys) to step through the other embeds. Does nothing when no preview "
				+ "with an embed is showing.",
			Aliases = ["zoom embed", "zoom image", "zoom diagram", "enlarge image", "magnify", "lightbox"],
			When = "editorFocused",
			KeybindingsActiveInModal = true,
		});

		registry.Register(new CommandDefinition {
			Id = RotateMedia,
			Title = "Rotate Media",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Rotate the open image or video a quarter turn (again to rotate back). On a phone it also "
				+ "fills the screen, so a landscape video plays full-size with the phone held sideways. Does nothing "
				+ "when no image or video tab is showing.",
			Aliases = ["rotate image", "rotate video", "landscape", "portrait", "orientation"],
		});

		registry.Register(new CommandDefinition {
			Id = ToggleMediaFullscreen,
			Title = "Toggle Media Fullscreen",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Fill the screen with the open image or video, keeping its rotation and zoom (again, or "
				+ "Escape, to exit). Does nothing when no image or video tab is showing.",
			Aliases = ["fullscreen image", "fullscreen video", "maximize media", "expand video"],
		});

		RegisterZoom(ZoomIn, "Zoom In", "Enlarge the entire window.", ["$mod+=", "$mod+shift+="]);
		RegisterZoom(ZoomOut, "Zoom Out", "Reduce the entire window.", ["$mod+-"]);
		RegisterZoom(ResetZoom, "Reset Zoom", "Restore the window to 100% zoom.", ["$mod+0"]);

		void RegisterZoom(string id, string title, string description, string[] keys) =>
			registry.Register(new CommandDefinition {
				Id = id,
				Title = title,
				Description = description,
				RunsIn = CommandLocation.Web,
				Owner = CommandOwner.Client,
				Category = "View",
				When = "nativeShell",
				KeybindingsActiveInModal = true,
				SharedExecutionLane = "weavie.window.zoom",
				DefaultKeybindings = [.. keys.Select(key => new CommandKeybinding { Key = key })],
			});

		registry.Register(new CommandDefinition {
			Id = IncreaseFontSize,
			SharedExecutionLane = FontExecutionLane,
			Title = "Increase Font Size",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "View",
			Description = "Increase the editor and terminal font size by one pixel.",
			Aliases = ["increase font size", "bigger text", "larger font", "font bigger"],
		});

		registry.Register(new CommandDefinition {
			Id = DecreaseFontSize,
			SharedExecutionLane = FontExecutionLane,
			Title = "Decrease Font Size",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "View",
			Description = "Decrease the editor and terminal font size by one pixel.",
			Aliases = ["decrease font size", "smaller text", "smaller font", "font smaller"],
		});

		registry.Register(new CommandDefinition {
			Id = ResetFontSize,
			SharedExecutionLane = FontExecutionLane,
			Title = "Reset Font Size",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "View",
			Description = "Reset the editor and terminal font size to the default.",
			Aliases = ["reset font size", "default font size"],
		});

		// Theme verb actions (handlers wired in Core by ThemeCommands); the data-shaped override editors +
		// queries stay MCP tools. The web theme selector provides interactive preview and registry browsing.
		registry.Register(new CommandDefinition {
			Id = InstallTheme,
			SharedExecutionLane = ThemeExecutionLane,
			Title = "Install Theme from Open VSX",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "Theme",
			Description = "Install a VS Code color theme from the Open VSX registry by 'namespace' (publisher) "
				+ "and 'name' (extension), optionally a 'version'. e.g. namespace 'dracula-theme' name "
				+ "'theme-dracula'. After installing, run weavie.theme.select to switch to it.",
			Aliases = ["install theme", "add theme", "install from open vsx", "download theme"],
			ShowInPalette = false,
			ArgsSchemaJson = "{\"namespace\":{\"type\":\"string\"},\"name\":{\"type\":\"string\"},\"version\":{\"type\":\"string\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = InstallThemeFromFile,
			SharedExecutionLane = ThemeExecutionLane,
			Title = "Install Theme from File…",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.NoDeadline,
			Owner = CommandOwner.Client,
			Category = "Theme",
			Description = "Install a VS Code color theme from a local .vsix file. With no 'path', opens a file "
				+ "picker to choose one; pass 'path' (an absolute .vsix path) to install without prompting.",
			Aliases = ["install theme from file", "install vsix", "install local theme", "open vsix", "install theme from disk"],
			ArgsSchemaJson = "{\"path\":{\"type\":\"string\",\"description\":\"Absolute path to a .vsix file; omit to choose interactively\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SelectTheme,
			Title = "Select Color Theme…",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Theme",
			Description = "Browse color themes with live preview, or pass an installed theme 'id' to select it directly. Search Open VSX to preview and install more themes.",
			Aliases = ["select theme", "switch theme", "change theme", "color theme", "appearance", "open vsx"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+alt+shift+t" }],
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SelectEditorTheme,
			Title = "Select Editor Theme…",
			RunsIn = CommandLocation.Web,
			Owner = CommandOwner.Client,
			Category = "Theme",
			Description = "Pick a color theme for the code editor and diff views only, for the current light/dark mode, with live preview and a Reset back to the app theme. Pass a theme 'id' to select it directly, or an empty 'id' to reset.",
			Aliases = ["select editor theme", "editor theme", "code theme", "syntax theme", "editor color theme"],
			ArgsSchemaJson = "{\"id\":{\"type\":\"string\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = CycleThemeMode,
			SharedExecutionLane = ThemeExecutionLane,
			Title = "Cycle Theme Mode",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "Theme",
			Description = "Cycle the appearance mode: system (match OS) → light → dark → system. Light mode shows "
				+ "your light theme (theme.light), dark shows your dark theme (theme.dark), system follows the OS.",
			Aliases = ["cycle theme mode", "toggle light dark", "toggle dark mode", "switch appearance", "light dark mode", "toggle theme mode"],
			DefaultKeybindings = [new CommandKeybinding { Key = "$mod+Shift+m" }],
		});

		registry.Register(new CommandDefinition {
			Id = UndoThemeOverride,
			SharedExecutionLane = ThemeExecutionLane,
			Title = "Undo Theme Override",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "Theme",
			Description = "Undo the most recent color override on the active theme, or on the given 'theme' id (e.g. the editor theme).",
			Aliases = ["undo theme override", "undo last color", "revert theme tweak", "undo color change"],
			ArgsSchemaJson = "{\"theme\":{\"type\":\"string\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = ResetTheme,
			SharedExecutionLane = ThemeExecutionLane,
			Title = "Reset Theme Overrides",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Owner = CommandOwner.Client,
			Category = "Theme",
			Description = "Clear ALL color overrides on the active theme, or on the given 'theme' id (e.g. the editor theme), returning it to its authored colors.",
			Aliases = ["reset theme", "clear theme overrides", "restore theme defaults", "remove all overrides"],
			ArgsSchemaJson = "{\"theme\":{\"type\":\"string\"}}",
		});

		registry.Register(new CommandDefinition {
			Id = SetupWorkspace,
			Title = "Set Up This Workspace with Claude",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Workspace",
			Description = "Have Claude inspect the repository and configure this workspace's settings — the command to ready a fresh checkout and how to run its tests — on your confirmation.",
			Aliases = ["set up workspace", "configure workspace", "suggest setup command", "configure test runner", "how to run tests", "worktree setup command"],
		});

		// Infrequent, reachable from the palette + the corrections.learn card — no default keybinding (like
		// SetupWorkspace). Prefills only; the user reviews the analysis prompt and presses Enter.
		registry.Register(new CommandDefinition {
			Id = LearnFromCorrections,
			Title = "Learn From My Corrections",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "Workspace",
			Description = "Have Claude mine the corrections you made to its output after its turns ended (reverted "
				+ "hunks, hand-edits) and propose CLAUDE.md rules — prefilled into the invoking session for your "
				+ "review, never auto-sent.",
			Aliases = ["learn from corrections", "teach claude", "mine corrections", "claude.md rules from reverts",
				"learn from my edits", "learn"],
		});

		registry.Register(new CommandDefinition {
			Id = SourceOpenInBrowser,
			Title = "Open in Notion",
			RunsIn = CommandLocation.Web,
			Category = "Source",
			Description = "Open the active Notion tab's page in your browser — the full Notion app, for commenting, sharing, "
				+ "or anything the in-Weavie viewer doesn't do.",
			Aliases = ["open notion", "open notion in browser", "open page in browser", "view in notion"],
			DefaultKeybindings = [new CommandKeybinding { Key = "alt+shift+o" }],
		});

		registry.Register(new CommandDefinition {
			Id = PreviewEditBlock,
			Title = "Edit Preview Block",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Edit the focused block of a Markdown preview in place.",
			Aliases = ["edit block", "edit markdown block", "edit preview block"],
			DefaultKeybindings = [new CommandKeybinding { Key = "Enter" }],
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = PreviewShowOriginal,
			Title = "Show Original Block Source",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Show or hide the agent's original source inside the Markdown preview block you're editing.",
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = PreviewHideChange,
			Title = "Hide Change Marks",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Return the change shown in a rendered Markdown file to a plain margin bar.",
			DefaultKeybindings = [new CommandKeybinding { Key = "Escape" }],
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = PreviewChangesOnly,
			Title = "Toggle Changes Only",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "In a rendered Markdown file with pending agent changes, fold the blocks the changes don't touch, "
				+ "or show them again.",
			Aliases = ["changes only", "hide unchanged", "fold unchanged blocks", "show only changes"],
		});

		registry.Register(new CommandDefinition {
			Id = PreviewFinishBlock,
			Title = "Finish Preview Block",
			RunsIn = CommandLocation.Web,
			Category = "Editor",
			Description = "Finish editing the open Markdown preview block; its edits are already in the file.",
			DefaultKeybindings = [new CommandKeybinding { Key = "Escape" }],
			ShowInPalette = false,
		});

		// In-place Notion block editing (web-handled in source-edit.ts): Enter on a focused block opens the inline
		// editor; Enter / Escape while editing save / cancel. The handlers require actual shadow-DOM focus, so the
		// plain chords stay free everywhere else. See docs/specs/notion-writes.md.
		registry.Register(new CommandDefinition {
			Id = SourceEditBlock,
			Title = "Edit Block",
			RunsIn = CommandLocation.Web,
			Category = "Source",
			Description = "Edit the focused block of the open Notion page in place; saving writes the change back to Notion.",
			Aliases = ["edit block", "edit notion block", "edit source block", "edit notion page"],
			DefaultKeybindings = [new CommandKeybinding { Key = "Enter" }],
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = SourceCommitEdit,
			Title = "Save Block Edit",
			RunsIn = CommandLocation.Web,
			Category = "Source",
			Description = "Save the in-progress Notion block edit back to the page.",
			DefaultKeybindings = [new CommandKeybinding { Key = "Enter" }],
			ShowInPalette = false,
		});

		registry.Register(new CommandDefinition {
			Id = SourceCancelEdit,
			Title = "Cancel Block Edit",
			RunsIn = CommandLocation.Web,
			Category = "Source",
			Description = "Cancel the in-progress Notion block edit, restoring the rendered block.",
			DefaultKeybindings = [new CommandKeybinding { Key = "Escape" }],
			ShowInPalette = false,
		});

		// In-app log viewer (Core-handled in HostCore.Logs.cs): opens the captured console output as a read-only
		// tab and, when Claude runs it, returns the recent tail. Diagnostic — palette + Claude, no keybinding.
		registry.Register(new CommandDefinition {
			Id = ViewLogs,
			Title = "View Logs",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
			Category = "View",
			Description = "Open Weavie's captured console output (the host's stdout/stderr) in a read-only tab — the "
				+ "diagnostics log. When Claude runs it, the most recent lines come back too, so it can see errors that "
				+ "would otherwise only appear in the terminal Weavie was launched from.",
			Aliases = ["view logs", "show logs", "open logs", "diagnostics", "stdout", "console output", "log viewer"],
		});

		RegisterReviewHints(registry);
		RegisterReviewChapters(registry);
		RegisterReviewSync(registry);
		RegisterWorkflows(registry);
		RegisterScripts(registry);
		registry.Register(new CommandDefinition {
			Id = ResetCommandLearning,
			Scope = CommandScope.Host,
			Title = "Reset Command Learning",
			Category = "Commands",
			Description = "Clear learned command ordering for this workspace.",
			RunsIn = CommandLocation.Core,
			OnTimeout = OperationSeverity.ActionFailed,
		});
		InferenceCommands.Register(registry);
		CredentialCommands.Register(registry);

		// Multi-session + worktree commands: Core-handled new/fork/close wired per host via
		// SessionCommands.RegisterHandlers; next/prev/switch are web-handled by the session rail.
		SessionCommands.Register(registry);
	}

	// The same chord answers the plan review bar's newest review while the editor holds focus.
	private static CommandKeybinding PlanReviewBinding(string key) => new() { Key = key, When = "editorFocused && planReviewShown" };

	/// <summary>Default bindings for an index-taking command: <paramref name="modifiers"/>+1..9, each carrying its index.</summary>
	internal static IReadOnlyList<CommandKeybinding> IndexedKeybindings(string modifiers) => [.. Enumerable.Range(1, 9).Select(index => {
		string n = index.ToString(CultureInfo.InvariantCulture);
		return new CommandKeybinding { Key = $"{modifiers}+{n}", ArgsJson = $"{{\"index\":{n}}}" };
	})];
}
