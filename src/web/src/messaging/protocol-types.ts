import type { OverrideOp } from "../theme/overrides";
import type { VsCodeColorTheme } from "../theme/vscode-theme";
import type { SessionAddress } from "./message-envelope";

export type ThemeMode = "system" | "light" | "dark";

export interface ThemeSlot {
  id: string;
  ops?: OverrideOp[];
  theme?: VsCodeColorTheme;
}

export type TermSession = "claude" | "shell";

export type SessionStatusName =
  | "starting"
  | "working"
  | "needsInput"
  | "idle"
  | "waiting"
  | "watching"
  | "error";

export interface SessionChip {
  id: string;
  /** What messages call it: the name it was given, else its branch. */
  label: string;
  /** What the session list calls it: the name it was given, else `branchTitle`. */
  title: string;
  branch: string;
  /** The readable branch leaf: `feature/review-front-door` → `review front door`. */
  branchTitle: string;
  loaded: boolean;
  providerId: string;
  agentSurface: "terminal" | "structured" | "unavailable";
  agentInputProtocol: number;
  status: SessionStatusName;
  /** What the agent is doing (`running pnpm test`, `wants to edit App.tsx`), or null when only the status applies. */
  activity: string | null;
  /** The session's live workflow run, or null when none is running. */
  run: SessionRun | null;
  /** The session's latest run's progress, finished or not, until another starts; null when it has had none. */
  runProgress: SessionRunProgress | null;
  /** Why the session's saved workflow run couldn't be loaded, or empty. */
  workflowProblem: string;
  /** When the agent last started or finished work (Unix ms), or null if it never has. */
  lastActiveAt: number | null;
  /** A turn finished here that no one has viewed since — the panel's "Finished" section. */
  unseen: boolean;
  /** Why this session's state can no longer be trusted and it must be reloaded, or null. */
  reloadRequired: string | null;
  /** A worktree Weavie didn't create (another tool or agent made it), so it may still be in use elsewhere. */
  external: boolean;
  /** The root of the repo the session's checkout belongs to. */
  repo: string;
  /** The repo's name; on a rail session, empty unless the workspace's sessions span more than one repo. */
  repoLabel: string;
}

export type SessionRunState =
  | "working"
  | "waitingOnYou"
  | "needsAnswer"
  | "watching"
  | "deciding"
  | "paused"
  | "stalled";

/** Where a stage or task of a run stands. */
export type SessionRunBlockState = "todo" | "current" | "done" | "skipped" | "needsYou" | "failed";

/** One task of a task list's block, numbered from 1; `visit` is 0 before it starts. */
export interface SessionRunTask {
  task: number;
  item: string;
  state: SessionRunBlockState;
  outcome: string;
  visit: number;
}

/** One stage with work or task list; `outcome` is the first line of its summary, `visit` 0 before it is reached. */
export interface SessionRunBlock {
  stage: string;
  state: SessionRunBlockState;
  outcome: string;
  visit: number;
  tasks: SessionRunTask[];
}

/** A run's progress through its workflow as written, groups flattened; `ended` is empty while it runs. */
export interface SessionRunProgress {
  run: string;
  workflow: string;
  ended: "" | "done" | "cancelled";
  blocks: SessionRunBlock[];
}

/** A live workflow run as the session list shows it. */
export interface SessionRun {
  id: string;
  workflow: string;
  stage: string;
  state: SessionRunState;
  /** Why a paused run stopped, or the question awaiting the user (and why the model handed it over); empty otherwise. */
  reason: string;
  /** The agent the stage runs on when it differs from the session's own; empty otherwise. */
  agent: string;
}

export type AttentionKindName = "turnComplete" | "needsInput" | "failed";

export interface NotificationPrefs {
  sounds: boolean;
  os: boolean;
  volume: number;
  soundPack: string;
  gates: Record<AttentionKindName, boolean>;
}

export interface AgentDefaults {
  defaultProvider: string;
  providers: AgentProviderInfo[];
}

/** How a device presents agent conversations. */
export interface AgentDisplay {
  /** Where a reply read from its start rests: a fraction of the agent pane's height below its top. */
  replyStartOffset: number;
  tableView: "reading" | "sheet" | "inspector";
  thoughtDisplay: "collapsed" | "all";
  progressDisplay: "folded" | "all";
  /** Whether a workflow run's finished stages fold into one row each on its rail. */
  foldWorkflowStages: boolean;
  /** Lines of a finding point's text shown under its head while the row is closed. */
  findingPreviewLines: number;
  findingCollapseOtherPoints: boolean;
  /** How fast Play shows a card one word at a time. */
  playbackWordsPerMinute: number;
}

export interface AgentProviderInfo {
  id: string;
  name: string;
  available: boolean;
  unavailableReason: string | null;
  warning: string | null;
  surface: "terminal" | "structured";
}

/** Who sent a prompt: the user, another session's agent, the session's armed scripts, or its workflow run. */
export type AgentTurnOrigin =
  | { kind: "user" }
  | { kind: "session"; id: string; title: string }
  | { kind: "script"; names: string[] }
  | {
      kind: "workflow";
      run: string;
      visit: number;
      purpose: "stage" | "revise" | "question" | "summary" | "notice";
    };

/** A workflow run's title row in the session's conversation; times are Unix ms, images are file paths. */
export interface AgentWorkflowRunRow {
  id: string;
  workflow: string;
  state: "running" | "needsYou" | "paused" | "done" | "cancelled";
  startedAtMs: number;
  endedAtMs: number | null;
  prompt: string;
  images: string[];
}

/** One visit of a run: a pass through a stage, group, task list or task; `parent` is 0 at the top level. */
export interface AgentWorkflowVisitRow {
  run: string;
  id: number;
  parent: number;
  stage: string;
  kind: "work" | "group" | "list" | "task";
  task: number;
  item: string;
  pass: number;
  state: "deciding" | "running" | "asking" | "paused" | "done" | "skipped" | "left" | "cancelled";
  summary: string;
  reason: string;
  role: string | null;
  ownConversation: boolean;
  startedAtMs: number;
  endedAtMs: number | null;
  attempts: number;
}

export interface AgentPaneUpdate {
  type: string;
  providerId: string;
  threadId?: string | null;
  isPrimaryThread?: boolean | null;
  conversationId?: string | null;
  anchorTurnId?: string | null;
  turnId?: string | null;
  startedAtMs?: number | null;
  completedAtMs?: number | null;
  itemId?: string | null;
  requestId?: string | null;
  itemType?: string | null;
  itemIds?: string[] | null;
  category?: string | null;
  summary?: string | null;
  text?: string | null;
  status?: string | null;
  /** Whether the agent stopped on this agent message, so it is a reply and not a progress note. */
  final?: boolean | null;
  questions?: AgentInputQuestion[] | null;
  answers?: Record<string, string[]> | null;
  actions?: AgentActionOption[] | null;
  locations?: AgentPaneLocation[] | null;
  diffs?: AgentPaneDiff[] | null;
  content?: AgentPaneContent[] | null;
  parentItemId?: string | null;
  background?: boolean | null;
  terminalId?: string | null;
  mediaType?: string | null;
  mediaData?: string | null;
  resourceUri?: string | null;
  planPath?: string | null;
  /** The block a block row shows; its data arrives separately as an `AgentBlockRecord`. */
  blockId?: string | null;
  findingRevision?: string | null;
  savedFinding?: { key: string; title: string } | null;
  /** Where a prompt or side conversation was asked from. */
  anchor?: AgentAnchor | null;
  reviewConceptId?: string | null;
  /** Who sent a submitted prompt, when the user did not type it. */
  origin?: AgentTurnOrigin | null;
  /** The workflow run a `workflow-run` row shows. */
  run?: AgentWorkflowRunRow | null;
  /** The workflow visit a `workflow-visit` row shows. */
  visit?: AgentWorkflowVisitRow | null;
}

/** Block fields the host leaves out arrive as `null`. */
/** A JSON scalar in a block: a number, a string, or null. Times are Unix milliseconds. Absent block fields arrive as `null`. */
export type AgentBlockValue = number | string | null;

export interface AgentChartAxis {
  type?: "time" | "category" | "number" | null;
  label?: string | null;
  unit?: string | null;
}

export interface AgentChartSeries {
  name: string;
  style?: "solid" | "comparison" | null;
  axis?: "y" | "y2" | null;
  points: [AgentBlockValue, AgentBlockValue][];
}

export interface AgentChart {
  kind: "line" | "area" | "bar" | "scatter";
  x: AgentChartAxis;
  y?: AgentChartAxis | null;
  y2?: AgentChartAxis | null;
  series: AgentChartSeries[];
  thresholds?: { label?: string | null; axis?: "y" | "y2" | null; value: number }[] | null;
  bands?:
    | {
        label?: string | null;
        axis?: "x" | "y" | "y2" | null;
        from: AgentBlockValue;
        to: AgentBlockValue;
      }[]
    | null;
}

export interface AgentTable {
  replacementCount: number;
  firstRowId: number;
  columns: { name: string; type: "time" | "number" | "text" | "level" }[];
  rows: AgentBlockValue[][];
}

/** A chart, table, finding or walkthrough an agent shows in its pane; only its latest state exists. */
export interface AgentBlock {
  findingRevision?: string | null;
  evidenceUnavailable?: boolean | null;
  id: string;
  title: string;
  updatedAtMs?: number | null;
  chart?: AgentChart | null;
  table?: AgentTable | null;
  /** A finding's evidence; the block's title states the finding. */
  finding?: AgentFinding | null;
  walkthrough?: AgentWalkthrough | null;
}

/** What a finding rests on: its plain spoken sentences, its points, the call path, chart and table, and markdown. */
export interface AgentFinding {
  say?: string | null;
  points?: AgentFindingPoint[] | null;
  detail?: string | null;
  path?: AgentCallPath | null;
  chart?: AgentChart | null;
  table?: AgentTable | null;
}

/** One thing to know about a finding: a head the user scans and the text it opens to, with points of its own. */
export interface AgentFindingPoint {
  head: string;
  text: string;
  where?: string | null;
  mark?: "unverified" | "gap" | "fix" | null;
  points?: AgentFindingPoint[] | null;
}

/** The code that runs, frame by frame, in the order it runs. */
export interface AgentCallPath {
  title?: string | null;
  frames: AgentCallFrame[];
}

/** One place a call path runs through: `token` on `line` of `path`, and the lines the host read around it from `from`. */
export interface AgentCallFrame {
  path: string;
  line: number;
  token: string;
  text: string;
  flag?: string | null;
  from: number;
  code: string;
  /** The file's line count when pinned. */
  lines?: number | null;
}

/**
 * Where a prompt was asked from and the text selected there: lines of the file `path`, or a place in walkthrough
 * `blockId` of conversation `conversationId`. `place` is the asking surface's own; `card` is the card's first prompt,
 * which its follow-ups repeat.
 */
export interface AgentAnchor {
  /** A whole item's original attachment, reused when several items can share the same place. */
  selectionId?: string | null;
  path?: string | null;
  /** Absent for the primary conversation. */
  conversationId?: string | null;
  blockId?: string | null;
  place: string;
  quote: string;
  card: string;
}

/** A guided read of how some code works; its code is anchors into copies the host keeps. */
export interface AgentWalkthrough {
  /** The worktree the cited paths are relative to. */
  root: string;
  problem: string;
  gist: string;
  example?: string | null;
  closing?: string | null;
  change?: string | null;
  stops: WalkthroughStop[];
  files: WalkthroughFile[];
}

/** A cited file: the hash of its first recorded copy and of the copy the last update recorded ("" once gone). */
export interface WalkthroughFile {
  path: string;
  before: string;
  after?: string | null;
  late?: boolean;
}

export interface WalkthroughStop {
  id: string;
  name: string;
  title: string;
  lead: string;
  code: WalkthroughCode[];
  state?: { cells: { label: string; value: string }[]; note?: string | null } | null;
  why?: { title: string; text: string; source: { kind: string; ref?: string | null } } | null;
  predict?: { question: string; answer: string } | null;
  effect?: "changed" | "affected" | "added" | null;
  note?: string | null;
}

/** Lines `from`–`to` of `path`, as the copy `source` held them. */
export interface WalkthroughCode {
  path: string;
  from: number;
  to: number;
  source: string;
  folds?: { from: number; to: number; label: string }[] | null;
  notes?: WalkthroughNote[] | null;
}

export interface WalkthroughNote {
  line: number;
  token: string;
  text: string;
  was?: string | null;
}

/** A block's latest state at the output generation and revision that last changed it. */
export interface AgentBlockRecord {
  generation: number;
  revision: number;
  providerId: string;
  conversationId: string | null;
  block: AgentBlock;
}

export interface AgentPaneContent {
  type: string;
  text?: string | null;
  mediaType?: string | null;
  mediaData?: string | null;
  resourceUri?: string | null;
  name?: string | null;
}

export interface AgentActionOption {
  id: string;
  label: string;
  kind: string;
}

export interface AgentPaneLocation {
  path: string;
  line: number | null;
}

export interface AgentPaneDiff {
  path: string;
}

export interface AgentPaneWireUpdate extends AgentPaneUpdate {
  generation: number;
  ordinal: number;
  revision: number;
  textOffset: number;
  textLength: number;
  /** A history record whose tool output is fetched on expand via `agent.toolOutput`. */
  outputDeferred?: boolean;
}

export interface AgentInputQuestion {
  id: string;
  header: string;
  question: string;
  allowsOther: boolean;
  kind: "string" | "number" | "integer" | "boolean" | "array";
  required: boolean;
  format: string | null;
  initialValues: string[];
  minimum: number | null;
  maximum: number | null;
  minimumLength: number | null;
  maximumLength: number | null;
  pattern: string | null;
  options: AgentInputOption[];
}

export interface AgentInputOption {
  value: string;
  label: string;
  description: string;
}

export interface AgentControlOption {
  id: string;
  label: string;
  description: string | null;
  group: string | null;
}

export interface AgentControlAxis {
  id: string;
  label: string;
  description: string | null;
  category: string | null;
  kind: "select" | "boolean";
  value: string;
  valueLabel: string;
  options: AgentControlOption[];
}

/** The suggestion profile pickers; each axis id is a setting key and each option id a value for it. */
export interface InferenceChoices {
  axes: AgentControlAxis[];
  warning: string | null;
  error: string | null;
}

interface AgentSlashEntryBase {
  id: string;
  name: string;
  description: string;
}

export type AgentSlashEntry =
  | (AgentSlashEntryBase & {
      kind: "weavieCommand";
      commandId: string;
      inputHint: string | null;
      inputName: string | null;
    })
  | (AgentSlashEntryBase & {
      commandId: null;
      inputHint: string | null;
      inputName: null;
    } & ({ kind: "providerCommand" } | { kind: "mcpPrompt" }));

/** One saved role as a session lists it. */
export interface AgentRoleEntry {
  name: string;
  /** Its model in the agent's words. */
  model: string;
  /** Its model and options in the agent's words. */
  summary: string;
  /** Why this session can't take it, or null. */
  unavailable: string | null;
}

/** The session's role, and how its controls differ from it. */
export interface AgentRoles {
  role: string | null;
  defaultRole: string | null;
  /** Whether a control a role sets is no longer the role's value. */
  edited: boolean;
  /** The axis ids whose value is not the role's, or not the session's usual mode. */
  changed: string[];
  /** The axis id that enters and leaves plan mode, or null. */
  plan: string | null;
  /** Provider axis ids for the corresponding commands, or null if unavailable. */
  fast: string | null;
  approval: string | null;
  sandbox: string | null;
  /** The axis ids of the on/off controls. */
  switches: string[];
  /** The axis ids of the switches that are on. */
  on: string[];
  available: AgentRoleEntry[];
  /** Why a role can't be picked right now, or null. */
  locked: string | null;
  defaults: {
    revision: number;
    provider: string;
    setup: string | null;
    onSetup: boolean;
    link: string | null;
    summary: string | null;
    permissions: { axis: string; label: string; from: string; to: string; value: string }[];
  } | null;
}

export interface AgentControlState {
  ready: boolean;
  rewindable: boolean;
  axes: AgentControlAxis[];
  roles: AgentRoles;
  slash: AgentSlashEntry[];
}

export interface AgentQueuedSubmission {
  id: string;
  text: string;
  attachments: number;
  origin: AgentTurnOrigin;
}

export interface AgentContextWindowUsage {
  usedTokens: number;
  capacityTokens: number;
}

export interface AgentUsageLimit {
  id: string;
  status: "allowed" | "warning" | "exhausted";
  usedPercent: number | null;
  resetsAtMs: number | null;
}

export interface AgentUsageSnapshot {
  contextWindow: AgentContextWindowUsage | null;
  limits: AgentUsageLimit[];
}

export interface SuggestionAction {
  label: string;
  kind: "RunCommand" | "Snooze" | "DismissForever";
  commandId?: string;
  argsJson?: string;
}

export interface Suggestion {
  id: string;
  title: string;
  body: string;
  actions: SuggestionAction[];
}

/** What the page shows of one repo: its raw test profile, its contextual suggestions, and its recent files. */
export interface RepoState {
  repo: string;
  testProfile: string;
  suggestions: Suggestion[];
  recentFiles: string[];
}

/** A repo a session can be started in, with the host's name for it. */
export interface KnownRepo {
  repo: string;
  label: string;
}

export type ResizeEdge =
  | "top"
  | "bottom"
  | "left"
  | "right"
  | "top-left"
  | "top-right"
  | "bottom-left"
  | "bottom-right";

export interface FontSpec {
  family: string;
  size: number;
  weight: string;
}

export interface EditorOptionsSpec {
  inlayHints: "on" | "off" | "offUnlessPressed" | "onUnlessPressed";
  minimap: boolean;
  bracketPairColorization: boolean;
  smoothScrolling: boolean;
  cursorSmoothCaretAnimation: "off" | "on" | "explicit";
  renderWhitespace: "none" | "boundary" | "selection" | "trailing" | "all";
  scrollBeyondLastLine: boolean;
  mouseWheelScrollSensitivity: number;
  fastScrollSensitivity: number;
  middleClickAutoscroll: boolean;
  wordWrap: "off" | "on" | "wordWrapColumn" | "bounded";
  lineNumbers: "on" | "off" | "relative" | "interval";
  cursorBlinking: "blink" | "smooth" | "phase" | "expand" | "solid";
  renderLineHighlight: "none" | "gutter" | "line" | "all";
  stickyScroll: boolean;
  stickyScrollMaxLines: number;
  fontLigatures: boolean;
  indentGuides: boolean;
  hoverDelay: number;
  suggestExpandDocs: boolean;
  commentProse: CommentProseMode;
  markdownView: "preview" | "source";
  markdownChangeMarks: "current" | "all";
  paneShortcutHints: boolean;
  fullscreenCenter: "window" | "container";
  videoAutoplay: boolean;
  gitBlame: GitBlameMode;
  gitBlameMaxLines: number;
  reviewOverviewCollapse: "global" | "session";
  reviewComments: boolean;
  reviewHints: boolean;
  reviewStepSettled: boolean;
  reviewCollapseTests: boolean;
  inlineReplies: boolean;
  /** Files past the ones on screen the unified review mounts while it rests. */
  reviewScreensAhead: number;
  spellCheck: boolean;
  /** The dictionary every spelling request names; the session's host installs one it lacks. */
  spellCheckLocale: string;
}

export type CommentProseMode = "none" | "documentation" | "multiline" | "all";

/** Which lines carry the faded blame annotation: none, the cursor's line, or each line starting a commit's run. */
export type GitBlameMode = "off" | "currentLine" | "all";

export interface SearchMatch {
  path: string;
  line: number;
  column: number;
  preview: string;
}

export interface BackendEndpoint {
  bridgeUrl: string;
  resourceBase: string;
}

export interface BackendInfo {
  id: string;
  name: string;
  isLocal: boolean;
}

export interface PullRequestInfo {
  number: number;
  title: string;
  author: string;
  headRef: string;
  url: string;
  draft: boolean;
}

export type ScriptState = "armed" | "running" | "failed" | "stopped" | "done";

/** One armed script's row on the session feature `scripts`, message `list`. Times are Unix ms. */
export interface ScriptListItem {
  id: string;
  name: string;
  description: string;
  /** Seconds between run starts, or null for a script that runs once. */
  everySeconds: number | null;
  timeLimitSeconds: number;
  state: ScriptState;
  lastRunAtMs: number | null;
  nextRunAtMs: number | null;
  failure: string | null;
  /** The script library entry it was armed from, or null for a script written inline. */
  library: string | null;
  /** Changes whenever anything about this script does; ask for `scripts/detail` again when it moves. */
  revision: number;
}

/** Every script of a session, live or ended, in arming order. */
export interface ScriptListMessage {
  items: ScriptListItem[];
}

export type ScriptRunOutcome = "succeeded" | "failed" | "timedOut" | "stopped" | "interrupted";

/** One registry call a script run made. */
export interface ScriptCall {
  tool: string;
  commandId: string | null;
  ok: boolean;
  durationMs: number;
  /** What a `callConnector` call's turn spent; null for every other call. */
  usage: ScriptCallUsage | null;
}

/** A connector call's tokens, cost (null when the agent reports none) and model. */
export interface ScriptCallUsage {
  inputTokens: number | null;
  outputTokens: number | null;
  cachedReadTokens: number | null;
  cachedWriteTokens: number | null;
  cost: { amount: number; currency: string } | null;
  model: string;
}

/** One kept run; `outcome` is null while it runs. */
export interface ScriptRun {
  source: ScriptCapture | null;
  startedAtMs: number;
  endedAtMs: number | null;
  exitCode: number | null;
  outcome: ScriptRunOutcome | null;
  /** The last 64 KiB of merged output. */
  output: string;
  /** How many earlier bytes of output were dropped. */
  droppedBytes: number;
  calls: ScriptCall[];
  wakes: string[];
}

/** A retained entry-file version, or why it could not be captured. */
export interface ScriptCapture {
  version: string | null;
  error: string | null;
}

/** The `scripts/detail {id}` response: one script's full record, runs oldest first, and how many runs are kept. */
export interface ScriptDetail {
  source: { path: string; armed: ScriptCapture } | null;
  id: string;
  name: string;
  description: string;
  script: string;
  everySeconds: number | null;
  timeLimitSeconds: number;
  state: ScriptState;
  nextRunAtMs: number | null;
  failure: string | null;
  runs: ScriptRun[];
  keptRuns: number;
  library: ScriptLibrarySource | null;
}

/** The `scripts/library` response: every entry of the session's script library, by name, the winning scope first. */
export interface ScriptLibraryListMessage {
  items: ScriptLibraryEntry[];
}

/** One library entry: its header file, and its description, the scope shadowing it, or why it is invalid. */
export interface ScriptLibraryEntry {
  name: string;
  scope: "personal" | "repository";
  /** The entry's SCRIPT.md, or null when it has none. */
  headerPath: string | null;
  description: string | null;
  shadowedBy: "personal" | "repository" | null;
  error: string | null;
}

/** The library entry a script was armed from: its scope and folder, the values it was given, and its copied files. */
export interface ScriptLibrarySource {
  entry: string;
  scope: "personal" | "repository";
  parameters: { name: string; value: string }[];
  /** Each copied file by its path in the entry, and the absolute path of the script's copy of it. */
  files: { name: string; path: string }[];
}

/** A live script an unload would pause. */
export interface ScriptSummary {
  name: string;
  everySeconds: number | null;
}

/** The data of an unload refused over live scripts; re-run with `pauseScripts: true` to pause them. */
export interface ScriptRefusal {
  session: SessionAddress;
  scripts: ScriptSummary[];
}
