import { ChevronDown, ChevronUp, MessageSquare } from "lucide-solid";
import { For, type JSX, onCleanup, onMount, Show, useContext } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { AgentBlockContent } from "./AgentBlockContent";
import { AgentCallPath } from "./AgentCallPath";
import { AgentCard } from "./AgentCard";
import { AgentMarkdown } from "./AgentMarkdown";
import { asideReplyBlocked } from "./AgentPaneSideConversations";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { chartHeight } from "./agent-block-layout";
import { installTextSelection, selectionLabel } from "./agent-reply-selection";
import { AgentRowContext } from "./agent-row-context";
import { agentBlock, findingOpen } from "./block-store";
import type { AgentSelection } from "./composer-state";
import { conversationSelections } from "./composer-store";
import { bindFindingComment } from "./finding-comment";
import { FindingMentions } from "./finding-mentions";
import { findingEvidence } from "./finding-navigation";
import { agentPaneModel } from "./pane-store";
import "./agent-findings.css";

const SKIN = "agent-entry agent-finding";
const COMMENT = "Comment on Finding";
const STEPS = [
  {
    direction: -1,
    command: CommandIds.previousAgentFinding,
    label: "Previous Finding",
    edge: "First finding",
    icon: ChevronUp,
  },
  {
    direction: 1,
    command: CommandIds.nextAgentFinding,
    label: "Next Finding",
    edge: "Last finding",
    icon: ChevronDown,
  },
] as const;

/** A pin or correction opens the latest finding at that row in the transcript. */
export function AgentFindingEntry(props: {
  blockKey: string;
  entry: AgentTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  const record = () => agentBlock(props.session, props.blockKey);
  return (
    <Show
      when={record()}
      fallback={
        <Show when={props.entry.findingUpdate}>
          {(ref) => (
            <AgentCard
              label={props.entry.text ?? ref().id}
              title={
                <FindingLabel
                  label={props.entry.label}
                  id={ref().id}
                  text={props.entry.text}
                  updated={false}
                />
              }
              class={`${SKIN} agent-finding-updated`}
              collapsed={true}
              headOnly={true}
              expandable={false}
              wrapLabel={true}
              meta={null}
              onToggle={() => {}}
              toggleName={null}
              toggleHint=""
              actions={null}
              onOwn={() => {}}
              data={{}}
            >
              {null}
            </AgentCard>
          )}
        </Show>
      }
    >
      {(pinned) => (
        <FindingCard
          block={pinned().block}
          // One pin of this row: a correction's path and table start from their own pick, sort and filters.
          pin={`${props.entry.id}:${pinned().revision}`}
          entry={props.entry}
          session={props.session}
        />
      )}
    </Show>
  );
}

function FindingCard(props: {
  block: AgentBlock;
  pin: string;
  entry: AgentTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  // Held by row, so a finding pinned under the id of one a refused turn took away starts closed.
  const [open, setOpen] = findingOpen(props.session, props.entry.id);
  let card: HTMLElement | undefined;
  let commentButton: HTMLButtonElement | undefined;
  const navigation =
    props.entry.conversationId === undefined
      ? agentPaneModel(props.session)?.findingNavigation
      : undefined;
  // The pane rests at its end, so a card opened there would push its own title out of view.
  const toggle = (): void => {
    if (navigation) {
      navigation.select(props.entry.id);
      void runCommandInSessionWithFeedback(props.session, CommandIds.toggleAgentFinding);
      return;
    }
    if (setOpen(!open()))
      requestAnimationFrame(() => card?.firstElementChild?.scrollIntoView({ block: "nearest" }));
  };
  const label = (): JSX.Element => (
    <FindingLabel
      label={props.entry.label}
      id={props.block.id}
      text={props.entry.findingUpdate ? props.entry.text : props.block.title}
      updated={agentPaneModel(props.session)?.findingUpdated(props.entry) ?? false}
    />
  );
  // What the card opens to: the call path, chart and table Weavie draws, over the agent's markdown.
  const evidence = () => findingEvidence(props.entry, props.block);
  // What a comment is about: the finding by name, over the words highlighted in it, if any.
  const about = (excerpt: string | null): AgentSelection => {
    const name = `Finding "${props.block.title}" (${props.block.id})`;
    return excerpt === null
      ? { label: selectionLabel(props.block.title), text: name }
      : { label: selectionLabel(excerpt), text: `${name}\n\n${excerpt}` };
  };
  const id = props.entry.conversationId;
  const target = conversationSelections(
    props.session,
    id === undefined
      ? undefined
      : {
          id,
          unavailable: () => asideReplyBlocked(agentPaneModel(props.session)?.conversation(id)),
        },
  );
  const row = useContext(AgentRowContext);
  let selection: ReturnType<typeof installTextSelection> | undefined;
  onMount(() => {
    const installed = installTextSelection(card!, target, about, row);
    selection = installed;
    // A palette opened over the card keeps this handler past the card.
    onCleanup(() => {
      selection = undefined;
      installed.dispose();
    });
  });
  const comment = (): boolean => selection?.comment(COMMENT, about(null), commentButton!) ?? false;
  const select = bindFindingComment(props.session, props.entry.id, navigation, comment);
  const content = (part: "chart" | "table"): JSX.Element => (
    <AgentBlockContent
      session={props.session}
      selections={target}
      entryId={props.pin}
      id={props.block.id}
      title={props.block.title}
      chart={part === "chart" ? props.block.finding?.chart : null}
      table={part === "table" ? props.block.finding?.table : null}
    />
  );
  return (
    <AgentCard
      label={props.block.title}
      title={label()}
      class={props.entry.findingUpdate ? `${SKIN} agent-finding-updated` : SKIN}
      collapsed={!open()}
      headOnly={!open() || !evidence()}
      expandable={!!evidence()}
      wrapLabel={true}
      meta={null}
      onToggle={toggle}
      toggleName={navigation ? "Toggle Finding Evidence" : null}
      toggleHint={navigation ? liveKeyHint(CommandIds.toggleAgentFinding) : ""}
      actions={
        <>
          <Show when={navigation && navigation.rows().length > 1 ? navigation : undefined}>
            {(nav) => (
              <For each={STEPS}>
                {(step) => (
                  <button
                    type="button"
                    class="ui-icon-button"
                    disabled={nav().edge(props.entry.id, step.direction)}
                    title={
                      nav().edge(props.entry.id, step.direction)
                        ? step.edge
                        : step.label + liveKeyHint(step.command)
                    }
                    aria-label={step.label}
                    onClick={() => {
                      nav().select(props.entry.id);
                      void runCommandInSessionWithFeedback(props.session, step.command);
                    }}
                  >
                    <span class="ui-icon">
                      <step.icon aria-hidden="true" />
                    </span>
                  </button>
                )}
              </For>
            )}
          </Show>
          <button
            type="button"
            class="ui-icon-button"
            disabled={target.unavailable() !== null}
            title={target.unavailable() ?? COMMENT + liveKeyHint(CommandIds.commentAgentFinding)}
            aria-label={COMMENT}
            ref={commentButton}
            onClick={comment}
          >
            <span class="ui-icon">
              <MessageSquare aria-hidden="true" />
            </span>
          </button>
        </>
      }
      onOwn={select}
      data={{
        "aria-current": navigation?.current()?.id === props.entry.id ? "true" : undefined,
      }}
      ref={(element) => {
        card = element;
      }}
    >
      <Show when={evidence()}>
        {(finding) => (
          <FindingMentions.Provider value={false}>
            <div class="agent-finding-detail">
              <Show when={props.entry.findingUpdate}>
                <div class="agent-finding-title">{props.block.title}</div>
              </Show>
              <Show when={finding().path} keyed>
                {(path) => (
                  <AgentCallPath path={path} pathKey={props.pin} session={props.session} />
                )}
              </Show>
              <Show when={finding().chart}>
                <div style={{ height: `${chartHeight}px` }}>{content("chart")}</div>
              </Show>
              <Show when={finding().table}>{content("table")}</Show>
              <Show when={finding().detail}>
                {(detail) => (
                  <AgentMarkdown
                    attachable={false}
                    cacheKey={finding()}
                    content={detail()}
                    flavor="agent"
                    renderMermaid={true}
                    session={props.session}
                  />
                )}
              </Show>
            </div>
          </FindingMentions.Provider>
        )}
      </Show>
    </AgentCard>
  );
}

// What a finding's card and the row of its correction both read as: the label and id over one sentence.
function FindingLabel(props: {
  label: string;
  id: string;
  text: string | null;
  updated: boolean;
}): JSX.Element {
  return (
    <span class="agent-finding-main">
      <span class="agent-finding-labels">
        <span class="agent-entry-label">{props.label}</span>
        <span class="agent-finding-id">{props.id}</span>
        <Show when={props.updated}>
          <span class="agent-finding-updated-mark">Updated</span>
        </Show>
      </span>
      <span class="agent-finding-title">{props.text}</span>
    </span>
  );
}
