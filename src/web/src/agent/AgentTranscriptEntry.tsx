import { RotateCcw } from "lucide-solid";
import { createUniqueId, type JSX, Match, Show, Switch } from "solid-js";
import type { AgentPaneUpdate, ClientSession } from "../bridge";
import { liveKeyLabel } from "../commands/keys-live";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { displayPath } from "../editor/fs-path";
import { fileIndexFor } from "../files/session-file-index";
import { ActivityDetails, ActivityStepList, AgentRichContent } from "./AgentActivityDetails";
import { AsideEntry } from "./AgentAsideEntry";
import { AgentBlockAddedEntry } from "./AgentBlockAddedEntry";
import { AgentBlockEntry } from "./AgentBlockEntry";
import { AgentDashboardEntry } from "./AgentDashboardEntry";
import { DISCLOSURE_ROW, Disclosure, DisclosureIcon } from "./AgentDisclosure";
import { AgentFindingsCard } from "./AgentFindingsCard";
import { AgentImage } from "./AgentImage";
import { InputRequestActions } from "./AgentInputActions";
import { AnswerSummary, ResolvedInputSummary } from "./AgentInputSummary";
import { AgentMarkdown } from "./AgentMarkdown";
import { NestedTranscript } from "./AgentNestedCard";
import { ApprovalActions, AuthenticationActions } from "./AgentPaneActions";
import { EditLocationActions, PlanActions } from "./AgentPaneEditActions";
import { AgentLinkedText, AgentPathLink } from "./AgentPaneLinks";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { isPendingRequest } from "./AgentPendingRequests";
import { AgentRunEntry, AgentStageEntry } from "./AgentRailEntry";
import { SubagentRow, subagentRunning } from "./AgentRosterRows";
import { AgentThoughtEntry } from "./AgentThoughtEntry";
import { AgentTurnWork } from "./AgentTurnWork";
import { AgentWorkflowEntry } from "./AgentWorkflowEntry";
import { agentControlState } from "./agent-controls-store";
import { agentDisplay } from "./agent-display";
import { type ConciseToolInput, conciseToolInput, formattedToolInput } from "./approval-input";
import { isStructuredInput } from "./input-questions";
import { liveNow } from "./live-clock";
import { PlayResults } from "./PlayResults";
import type { AgentSectionLabel } from "./pane-store";
import { WalkthroughCard } from "./walkthrough/WalkthroughCard";
import { WalkthroughRequestCard } from "./walkthrough/WalkthroughRequestCard";
import { playReply } from "./word-player";

export function TranscriptEntry(props: {
  expandedDetails: ReadonlySet<string>;
  entry: AgentTranscriptEntry;
  keyboardRequestKey: string | null;
  latestPromptTurn: string | null;
  /** Whether a prompt's row offers Rewind: only where the row is the conversation's own transcript. */
  rewindable: boolean;
  onDetailsToggle: (entryId: string, open: boolean) => void;
  onUpdatesToggle: (entryId: string, open: boolean) => void;
  sectionLabel: AgentSectionLabel | null;
  session: ClientSession;
}): JSX.Element {
  if (props.entry.kind === "turn-work") return <AgentTurnWork entry={props.entry} />;
  if (props.entry.kind === "turn-steps")
    return (
      <div class="agent-disclosure-body">
        <ActivityStepList entry={props.entry} session={props.session} steps={props.entry.details} />
      </div>
    );
  if (props.entry.kind === "subagent") {
    const now = liveNow(() => subagentRunning(props.entry));
    return (
      <div class="agent-subagents-list">
        <SubagentRow
          entry={props.entry}
          session={props.session}
          now={now()}
          pending={
            <NestedTranscript
              entries={props.entry.pendingEntries!}
              pendingOnly={true}
              expandedDetails={props.expandedDetails}
              keyboardRequestKey={props.keyboardRequestKey}
              onDetailsToggle={props.onDetailsToggle}
              onUpdatesToggle={props.onUpdatesToggle}
              session={props.session}
            />
          }
        />
      </div>
    );
  }
  if (props.entry.kind === "thought") {
    return <AgentThoughtEntry {...props} />;
  }
  if (props.entry.kind === "updates") {
    return (
      <article class="agent-entry agent-entry-updates">
        <button
          type="button"
          class={`${DISCLOSURE_ROW} agent-updates-toggle`}
          aria-expanded={props.entry.updatesOpen}
          onClick={() => props.onUpdatesToggle(props.entry.id, !props.entry.updatesOpen)}
        >
          <DisclosureIcon />
          <span class="agent-thought-label">
            {props.entry.label} · {props.entry.summary}
          </span>
          <span class="agent-thought-preview">{props.entry.text}</span>
        </button>
      </article>
    );
  }
  if (props.entry.kind === "activity") {
    return (
      <article class={`agent-entry agent-entry-activity agent-tone-${props.entry.tone}`}>
        <ActivityDetails
          entry={props.entry}
          expanded={props.expandedDetails.has(props.entry.id)}
          onToggle={(open) => props.onDetailsToggle(props.entry.id, open)}
          session={props.session}
          steps={props.entry.details}
        />
      </article>
    );
  }
  const block = props.entry.block;
  if (block !== undefined && props.entry.kind === "walkthrough") {
    return <WalkthroughCard entry={{ ...props.entry, block }} session={props.session} />;
  }
  if (props.entry.findingRows !== undefined) {
    return <AgentFindingsCard entry={props.entry} session={props.session} />;
  }
  if (block !== undefined) {
    return (
      <AgentBlockEntry entry={{ ...props.entry, block }} session={props.session} height={null} />
    );
  }
  if (props.entry.kind === "dashboard") {
    return <AgentDashboardEntry entry={props.entry} session={props.session} />;
  }
  if (props.entry.kind === "block-added") {
    return <AgentBlockAddedEntry entry={props.entry} />;
  }
  if (props.entry.kind === "run") return <AgentRunEntry entry={props.entry} />;
  if (props.entry.kind === "stage")
    return <AgentStageEntry entry={props.entry} session={props.session} pinned={false} />;
  if (props.entry.kind === "workflow") {
    return <AgentWorkflowEntry entry={props.entry} session={props.session} />;
  }
  if (props.entry.kind === "aside") {
    const Card = props.entry.walkthroughRequest ? WalkthroughRequestCard : AsideEntry;
    return (
      <Card
        entry={props.entry}
        expandedDetails={props.expandedDetails}
        onDetailsToggle={props.onDetailsToggle}
        onUpdatesToggle={props.onUpdatesToggle}
        keyboardRequestKey={props.keyboardRequestKey}
        session={props.session}
      />
    );
  }
  const requestTitleId = createUniqueId();
  const pending = (): boolean => isPendingRequest(props.entry);
  return (
    <article
      class={`agent-entry agent-entry-${props.entry.kind} agent-tone-${props.entry.tone}`}
      aria-labelledby={pending() ? requestTitleId : undefined}
      classList={{
        "agent-entry-edit": props.entry.actionMessage?.type === "edit-location",
        "agent-entry-result": props.sectionLabel !== null,
        "agent-entry-waiting": pending(),
        "agent-entry-question": isStructuredInput(props.entry.actionMessage),
        "ui-card": pending(),
      }}
    >
      <Show when={pending()}>
        <h3 id={requestTitleId} class="ui-section-label ui-card-tag">
          {entryLabel(props.entry)}
        </h3>
      </Show>
      <Show when={!pending() && (props.sectionLabel !== null || showEntryHeader(props.entry))}>
        <div class="agent-entry-head" title={entryTitle(props.entry)}>
          <span class="agent-entry-label">
            {props.entry.kind === "plan" && props.sectionLabel !== null
              ? `${props.sectionLabel} · Plan`
              : props.entry.fromStage
                ? entryLabel(props.entry)
                : (props.sectionLabel ?? entryLabel(props.entry))}
          </span>
          <Show when={props.entry.status !== null}>
            <small class="agent-entry-status">{props.entry.status}</small>
          </Show>
          <Show when={props.sectionLabel === "Results" && props.entry.conversationId === undefined}>
            <PlayResults
              owedId={props.entry.id}
              host={(button) => button.closest(".agent-entry")}
              play={(entry) => playReply(entry, agentDisplay().playbackWordsPerMinute)}
            />
          </Show>
          <Show
            when={
              props.rewindable &&
              agentControlState(props.session).rewindable &&
              props.entry.promptTurnId
            }
          >
            {(turnId) => (
              <RewindAction latest={turnId() === props.latestPromptTurn} turnId={turnId()} />
            )}
          </Show>
        </div>
      </Show>
      <div class="agent-entry-main">
        <Show when={props.entry.summary !== null && !isStructuredInput(props.entry.actionMessage)}>
          <div class="agent-entry-summary">
            <AgentLinkedText session={props.session} text={props.entry.summary ?? ""} />
          </div>
        </Show>
        <Show when={entryText(props)}>
          {(text) => (
            <Show
              when={props.entry.kind === "message" && props.entry.tone === "assistant"}
              fallback={
                <pre class="agent-entry-text" title={text().path ?? undefined}>
                  <Show
                    when={text().path}
                    fallback={<AgentLinkedText session={props.session} text={text().text} />}
                  >
                    {(path) => (
                      <AgentPathLink
                        session={props.session}
                        path={path()}
                        line={undefined}
                        text={text().text}
                      />
                    )}
                  </Show>
                </pre>
              }
            >
              <AgentMarkdown
                attachable={props.entry.kind === "message" && props.entry.tone === "assistant"}
                cacheKey={props.entry}
                content={props.entry.text ?? ""}
                flavor="agent"
                renderMermaid={!props.entry.streaming}
                session={props.session}
              />
            </Show>
          )}
        </Show>
        <Show when={entryDetails(props.entry.actionMessage)}>
          {(details) => {
            const key = () => `${props.entry.id}:${details().noun}`;
            return (
              <Disclosure
                summaryClass=""
                class="agent-request-details"
                label={`${props.expandedDetails.has(key()) ? "hide" : "show"} ${details().noun}`}
                open={props.expandedDetails.has(key())}
                onToggle={(open) => props.onDetailsToggle(key(), open)}
              >
                <pre class="agent-entry-text">{details().text}</pre>
              </Disclosure>
            );
          }}
        </Show>
        <AgentMedia message={props.entry.actionMessage} session={props.session} />
        <AgentRichContent message={props.entry.actionMessage} session={props.session} />
        <EntryActions
          detailsExpanded={props.expandedDetails.has(props.entry.id)}
          entry={props.entry}
          keyboardRequestKey={props.keyboardRequestKey}
          onDetailsToggle={(open) => props.onDetailsToggle(props.entry.id, open)}
          session={props.session}
        />
      </div>
    </article>
  );
}

// An approval shows the telling part of its tool input, naming files the way the user reads them.
function entryText(props: {
  entry: AgentTranscriptEntry;
  session: ClientSession;
}): ConciseToolInput | null {
  const message = props.entry.actionMessage;
  if (isStructuredInput(message)) return null;
  if (message?.type !== "approval-requested")
    return props.entry.text ? { text: props.entry.text, path: null } : null;
  const { root, home } = fileIndexFor(props.session);
  return conciseToolInput(props.entry.text, props.entry.summary, (path) =>
    displayPath(path, root, home),
  );
}

function RewindAction(props: { latest: boolean; turnId: string }): JSX.Element {
  const key = (): string => (props.latest ? liveKeyLabel(CommandIds.rewindAgentConversation) : "");
  return (
    <button
      type="button"
      class="agent-entry-rewind"
      title={key() === "" ? "Rewind to here" : `Rewind to here (${key()})`}
      onClick={() =>
        void runCommandWithFeedback(CommandIds.rewindAgentConversation, { turnId: props.turnId })
      }
    >
      <span class="ui-icon ui-icon-sm">
        <RotateCcw aria-hidden="true" />
      </span>
      Rewind
    </button>
  );
}

function showEntryHeader(entry: AgentTranscriptEntry): boolean {
  return entry.fromStage !== undefined || entry.kind !== "message" || entry.tone !== "assistant";
}

function EntryActions(props: {
  detailsExpanded: boolean;
  entry: AgentTranscriptEntry;
  keyboardRequestKey: string | null;
  onDetailsToggle: (open: boolean) => void;
  session: ClientSession;
}): JSX.Element {
  return (
    <Show when={props.entry.actionMessage}>
      {(message) => (
        <Switch>
          <Match when={message().itemType === "plan-review"}>
            <PlanActions message={message()} session={props.session} />
          </Match>
          <Match when={message().type === "approval-requested" && props.entry.status === "pending"}>
            <ApprovalActions
              session={props.session}
              message={message()}
              answersToKeys={props.entry.id === props.keyboardRequestKey}
              beforeAllow={(send) => send()}
            />
          </Match>
          <Match
            when={message().type === "authentication-requested" && props.entry.status === "pending"}
          >
            <AuthenticationActions
              session={props.session}
              message={message()}
              answersToKeys={props.entry.id === props.keyboardRequestKey}
            />
          </Match>
          <Match when={message().type === "input-requested" && props.entry.status === "pending"}>
            <InputRequestActions
              session={props.session}
              message={message()}
              answersToKeys={props.entry.id === props.keyboardRequestKey}
            />
          </Match>
          <Match when={isStructuredInput(message())}>
            <Show when={!props.detailsExpanded}>
              <AnswerSummary
                message={message()}
                fromStage={props.entry.fromStage}
                closedReason={props.entry.closedReason}
              />
            </Show>
            <ResolvedInputSummary
              session={props.session}
              expanded={props.detailsExpanded}
              message={message()}
              onToggle={props.onDetailsToggle}
            />
          </Match>
          <Match when={message().type === "edit-location"}>
            <EditLocationActions session={props.session} message={message()} />
          </Match>
          <Match
            when={(message().locations?.length ?? 0) > 0 || (message().diffs?.length ?? 0) > 0}
          >
            <EditLocationActions session={props.session} message={message()} />
          </Match>
          <Match when={message().type === "item-completed" && message().itemType === "plan"}>
            <PlanActions message={message()} session={props.session} />
          </Match>
        </Switch>
      )}
    </Show>
  );
}

function AgentMedia(props: {
  message: AgentPaneUpdate | null;
  session: ClientSession;
}): JSX.Element {
  const source = (): string | null => {
    const message = props.message;
    return message?.mediaData !== null && message?.mediaData !== undefined && message.mediaType
      ? `data:${message.mediaType};base64,${message.mediaData}`
      : null;
  };
  return (
    <>
      <Show when={source() !== null && props.message?.mediaType?.startsWith("image/")}>
        <AgentImage
          class="agent-entry-media"
          src={source() ?? ""}
          alt={props.message?.type === "user-image" ? "Attached image" : "Agent-provided content"}
        />
      </Show>
      <Show when={source() !== null && props.message?.mediaType?.startsWith("audio/")}>
        <a class="agent-entry-media" href={source() ?? ""} download="agent-provided-audio">
          Download agent-provided audio
        </a>
      </Show>
      <Show when={props.message?.resourceUri}>
        {(uri) => (
          <pre class="agent-entry-resource">
            {props.message?.type === "input-requested" && props.message.itemType === "url" ? (
              uri()
            ) : (
              <AgentLinkedText session={props.session} text={uri()} />
            )}
          </pre>
        )}
      </Show>
    </>
  );
}

function entryLabel(entry: AgentTranscriptEntry): string {
  if (entry.fromStage)
    return entry.kind === "message" ? entry.fromStage : `${entry.label} from ${entry.fromStage}`;
  if (entry.kind === "message" && entry.tone === "user") {
    return entry.label === "You" || entry.label === "Image" ? "Prompt" : entry.label;
  }
  switch (entry.label) {
    case "Interrupted":
      return "Interrupted";
    case "Permission":
      return "Permission";
    case "Warning":
      return "Warning";
    case "Working":
      return "Working";
    default:
      return entry.label;
  }
}

function entryTitle(entry: AgentTranscriptEntry): string {
  return entry.status === null ? entry.label : `${entry.label} ${entry.status}`;
}

// The collapsed text an entry can reveal: an approval's tool input, or a prompt's attached selection.
function entryDetails(message: AgentPaneUpdate | null): { noun: string; text: string } | null {
  if (message?.type === "approval-requested") {
    const input = formattedToolInput(message.text ?? null);
    return input ? { noun: "input", text: input } : null;
  }
  return message?.type === "user-selection" && message.text
    ? { noun: "selection", text: message.text }
    : null;
}
