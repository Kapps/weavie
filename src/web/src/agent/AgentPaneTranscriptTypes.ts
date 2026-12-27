import type {
  AgentAnchor,
  AgentPaneUpdate,
  AgentWorkflowRunRow,
  AgentWorkflowVisitRow,
} from "../bridge";
import type { ActivityDetailsSource } from "./AgentActivityDetailsSource";
import type { AgentConversationProjection } from "./AgentConversationProjection";
import type { RequestKind } from "./AgentPaneMessageFormat";
import type { AgentWorking } from "./AgentPaneModel";

export type AgentTranscriptTone =
  | "activity"
  | "assistant"
  | "error"
  | "pending"
  | "system"
  | "user"
  | "warning";

export interface AgentActivityStep {
  actionMessage?: AgentPaneUpdate;
  category: string;
  detailText: string | null;
  id: string;
  label: string;
  status: string | null;
  tone: "muted" | "pending" | "running";
}

export interface AgentTranscriptEntry {
  actionMessage: AgentPaneUpdate | null;
  detailCount: number;
  details: AgentActivityStep[];
  activityDetails?: ActivityDetailsSource;
  activityRevision?: number;
  id: string;
  kind:
    | "turn-work"
    | "turn-steps"
    | "updates"
    | "activity"
    | "aside"
    | "block"
    | "block-added"
    | "finding-updated"
    | "findings"
    | "dashboard"
    | "walkthrough"
    | "message"
    | "thought"
    | "notice"
    | "plan"
    | "request"
    | "subagent"
    | "workflow"
    | "run"
    | "stage";
  label: string;
  status: string | null;
  streaming: boolean;
  summary: string | null;
  text: string | null;
  tone: AgentTranscriptTone;
  updatesOpen?: boolean;
  turnId?: string | undefined;
  turnWork?: {
    working: AgentWorking | null;
    folded: boolean;
    agents: number;
    pending: RequestKind | null;
  };

  /** An agent message the agent stopped on, which never folds into its turn's work. */
  final?: true;
  /** A row of something the user sent into a running turn. */
  steer?: true;
  /** The accepted question after which this conversation produced the message. */
  afterAnswer?: string;
  /** The stage that asked a question shown outside its folded frame. */
  fromStage?: string;
  /** Why a carried question can no longer be answered. */
  closedReason?: string;
  thoughtCollapsed?: true;
  thoughtOpen?: boolean;
  turnStart?: true;
  turnKey?: string | undefined;
  promptTurnId?: string;
  /** A prompt another session's agent sent, not the user. */
  fromPeer?: true;
  /** The submission whose text this row is. */
  submissionId?: string;
  /** Where the submission was asked from, for a prompt a surface places under its selection. */
  anchor?: AgentAnchor;
  /** What the user made of the card this prompt starts, when anything but leaving it expanded. */
  replyCard?: "collapsed" | "dismissed";
  /** The user's row a pending request came after, which says whose it is once it moves to the end. */
  promptedBy?: string;
  conversation?: AgentConversationProjection;
  /** An explicitly requested walkthrough owns its generation and its published block in one card. */
  walkthroughRequest?: { stopped: boolean; error: string | null } | undefined;
  asideActive?: boolean | undefined;
  /** When a side conversation's running turn began. */
  asideStartedAt?: number | null | undefined;
  asideCollapsed?: boolean | undefined;
  asideEntries?: readonly AgentTranscriptEntry[];
  pendingEntries?: readonly AgentTranscriptEntry[];
  asideReplyable?: boolean | undefined;
  conversationId?: string;
  subagent?: AgentSubagentInfo | undefined;
  block?:
    | { id: string; key: string; kind: "chart" | "table" | "finding" | "walkthrough" }
    | undefined;
  /** The finding a finding-updated row says changed. */
  findingUpdate?: { id: string; key: string };
  /** The finding and correction rows in this card, in pin order. */
  findingRows?: readonly AgentTranscriptEntry[];
  /** The ids of findings pinned again in place in this card. */
  findingRepins?: readonly string[];
  /** A finding row pinned first after the user steered. */
  afterSteer?: true;
  /** The dashboard a dashboard card shows, a block belongs to, or a block-added line points at. */
  dashboardId?: string;
  /** The workflow run a run's title row shows. */
  workflowRun?: AgentWorkflowRunRow;
  /** The visit a stage's row shows. */
  workflowVisit?: AgentWorkflowVisitRow;
  /** The workflow visit (`run/visit`) whose turns this entry belongs to. */
  visit?: string;
  /** A row of the question a turn went on to ask, in the asked visit's box and not the one the turn worked in. */
  asked?: true;
  /** On a stage's row: the prompts and steers the user sent during it. */
  fromYou?: number;
  /** On a stage's row: the findings pinned during it. */
  findingCount?: number;
  /** On a stage's row: how many groups or task lists hold it on the rail. */
  railDepth?: number;
  /** On a stage's row: working (its rows follow it), finished and open, folded to the row alone, or folded and opened. */
  railState?: "live" | "open" | "folded" | "opened";
  /** On a stage's row: the key its fold is toggled by, or absent when it holds nothing to open. */
  railFold?: string;
  /** On a stage's row: a group or task list, drawn as a label over the steps it holds. */
  railLabel?: true;
  /** On a stage's row: the step that shows its group's question and answer, not the group itself. */
  railDecision?: true;
  /** On a decision's row: who answered it and how, or empty when the run did not record it. */
  railAnswer?: string;
  /** On a stage's row: it holds no rows and no stages. */
  railEmpty?: true;
  /** On a stage's row and the rows it shows: the frame drawn around that stage's output. */
  railFrame?: AgentRailFrame;
}

/** The frame around one stage's output: the stage row that heads it, and what its colour says. */
export interface AgentRailFrame {
  head: string;
  tone: "past" | "live" | "asking" | "paused";
}

/** A chart, table or finding entry. */
export type AgentBlockTranscriptEntry = AgentTranscriptEntry & {
  block: NonNullable<AgentTranscriptEntry["block"]>;
};

/** What a subagent card shows beyond its nested transcript. */
export interface AgentSubagentInfo {
  completedAtMs: number | null;
  name: string;
  startedAtMs: number | null;
  state: string;
  task: string | null;
  via: string | null;
}

export type AgentSectionLabel = "Updates" | "Results";

/** One scoped snapshot; unchanged entries retain identity and nested cards link to their own live views. */
export interface AgentTranscriptSnapshot {
  readonly agentTurnStartId: string | null;
  readonly agentTurnStartIndex: number | null;
  readonly entries: readonly AgentTranscriptEntry[];
  readonly entryIndexes: ReadonlyMap<string, number>;
  /** The entries that are cards a user can open and collapse: side conversations and dashboards. */
  readonly cardIndexes: readonly number[];
  readonly latestResultIndex: number | null;
  readonly pendingRowIndexes: readonly number[];
  readonly sectionLabels: ReadonlyMap<string, AgentSectionLabel>;
  readonly turnActive: boolean;
}
