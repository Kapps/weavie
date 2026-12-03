import { ChevronLeft, ChevronRight, MessageSquare } from "lucide-solid";
import { For, type JSX, onCleanup, onMount, Show, useContext } from "solid-js";
import type { ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { AgentCard } from "./AgentCard";
import { AgentFindingBody } from "./AgentFindingBody";
import { asideReplyBlocked } from "./AgentPaneSideConversations";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { installTextSelection, selectionLabel } from "./agent-reply-selection";
import { AgentRowContext } from "./agent-row-context";
import { agentBlock } from "./block-store";
import type { AgentSelection } from "./composer-state";
import { conversationSelections } from "./composer-store";
import { findingHasBody, showFindingRow, shownIndex, unseenFindingRow } from "./finding-navigation";
import { bindFindingTarget } from "./finding-target";
import { agentPaneModel } from "./pane-store";
import "./agent-findings.css";

const COMMENT = "Comment on Finding";
const STEPS = [
  {
    direction: -1,
    command: CommandIds.previousAgentFinding,
    label: "Previous Finding",
    edge: "First finding",
    icon: ChevronLeft,
  },
  {
    direction: 1,
    command: CommandIds.nextAgentFinding,
    label: "Next Finding",
    edge: "Last finding",
    icon: ChevronRight,
  },
] as const;

/** A turn's findings as one card that shows one at a time, with a dot for each and ‹ › to step. */
export function AgentFindingsCard(props: {
  entry: AgentTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  const rows = () => props.entry.findingRows!;
  const index = () => shownIndex(props.session, props.entry);
  const row = () => rows()[index()]!;
  const record = () => {
    const ref = row().findingUpdate ?? row().block;
    return ref === undefined ? undefined : agentBlock(props.session, ref.key);
  };
  const navigation =
    props.entry.conversationId === undefined
      ? agentPaneModel(props.session)?.findingNavigation
      : undefined;
  const show = (at: number): void => {
    if (navigation) navigation.show(rows()[at]!.id);
    else showFindingRow(props.session, props.entry, at);
  };
  // A button runs the command, so a rebinding user meets the same path as the key.
  const step = (direction: 1 | -1): void => {
    navigation?.select(props.entry.id);
    void runCommandInSessionWithFeedback(props.session, STEPS[direction < 0 ? 0 : 1].command);
  };
  const edge = (direction: 1 | -1): boolean =>
    direction < 0 ? index() === 0 : index() === rows().length - 1;
  const title = () => {
    const block = record()?.block;
    return block?.title ?? row().text ?? row().summary ?? "";
  };
  // What a comment is about: the finding shown, by name, over the words highlighted in it, if any.
  const about = (excerpt: string | null): AgentSelection => {
    const name = `Finding "${title()}" (${(row().findingUpdate ?? row().block)?.id})`;
    return excerpt === null
      ? { label: selectionLabel(title()), text: name }
      : { label: selectionLabel(excerpt), text: `${name}\n\n${excerpt}` };
  };
  const conversation = props.entry.conversationId;
  const target = conversationSelections(
    props.session,
    conversation === undefined
      ? undefined
      : {
          id: conversation,
          unavailable: () =>
            asideReplyBlocked(agentPaneModel(props.session)?.conversation(conversation)),
        },
  );
  const context = useContext(AgentRowContext);
  let card: HTMLElement | undefined;
  let commentButton: HTMLButtonElement | undefined;
  let selection: ReturnType<typeof installTextSelection> | undefined;
  onMount(() => {
    const installed = installTextSelection(card!, target, about, context);
    selection = installed;
    // A palette opened over the card keeps this handler past the card.
    onCleanup(() => {
      selection = undefined;
      installed.dispose();
    });
  });
  const comment = (): boolean => selection?.comment(COMMENT, about(null), commentButton!) ?? false;
  const own = bindFindingTarget(props.entry.id, navigation, {
    session: props.session,
    comment,
    step(direction) {
      if (navigation) return navigation.step(direction);
      show(index() + direction);
      return true;
    },
    play: () => false,
    focus() {
      card?.focus();
      return card !== undefined;
    },
  });
  // Up and Down move between the point rows, from the card itself or a row; a call path has its own.
  const onKeyDown = (event: KeyboardEvent): void => {
    if (
      (event.key !== "ArrowDown" && event.key !== "ArrowUp") ||
      event.altKey ||
      event.ctrlKey ||
      event.metaKey
    )
      return;
    const from = event.target as HTMLElement;
    if (from !== card && !from.matches("[data-finding-point]")) return;
    const points = [...card!.querySelectorAll<HTMLElement>("[data-finding-point]")];
    const at = points.indexOf(from);
    const next = points[event.key === "ArrowDown" ? at + 1 : at < 0 ? points.length - 1 : at - 1];
    if (next === undefined) return;
    event.preventDefault();
    next.focus();
  };
  const updated = () => agentPaneModel(props.session)?.findingUpdated(row()) ?? false;
  const body = () => {
    const block = record()?.block;
    return block !== undefined && findingHasBody(row(), block) ? block : undefined;
  };
  return (
    <AgentCard
      label={title()}
      title={
        <span class="agent-finding-main">
          <span class="agent-finding-labels">
            <span class="agent-entry-label">
              {row().findingUpdate ? "Finding updated" : "Finding"}
            </span>
            <span class="agent-finding-id">{(row().findingUpdate ?? row().block)?.id}</span>
            <Show when={rows().length > 1}>
              <span class="agent-finding-count" aria-live="polite">
                {index() + 1} of {rows().length}
              </span>
            </Show>
            <Show when={updated()}>
              <span class="agent-finding-updated-mark">Updated</span>
            </Show>
          </span>
          <span class="agent-finding-title">{title()}</span>
        </span>
      }
      class="agent-entry agent-finding"
      collapsed={false}
      headOnly={body() === undefined}
      expandable={false}
      wrapLabel={true}
      meta={
        <Show when={rows().length > 1}>
          <span class="agent-finding-dots">
            <For each={rows()}>
              {(member, at) => (
                <button
                  type="button"
                  class="agent-finding-dot"
                  classList={{
                    current: at() === index(),
                    unseen: unseenFindingRow(props.session, props.entry, at()),
                    steer: member.afterSteer === true,
                  }}
                  aria-label={`Finding ${at() + 1}${member.afterSteer ? ", after your steer" : ""}`}
                  aria-current={at() === index() ? "true" : undefined}
                  title={
                    member.afterSteer ? "First finding after your steer" : `Finding ${at() + 1}`
                  }
                  onClick={() => show(at())}
                />
              )}
            </For>
          </span>
          <For each={STEPS}>
            {(entry) => (
              <button
                type="button"
                class="ui-icon-button"
                disabled={edge(entry.direction)}
                title={
                  edge(entry.direction) ? entry.edge : entry.label + liveKeyHint(entry.command)
                }
                aria-label={entry.label}
                onClick={() => step(entry.direction)}
              >
                <span class="ui-icon">
                  <entry.icon aria-hidden="true" />
                </span>
              </button>
            )}
          </For>
        </Show>
      }
      onToggle={() => {}}
      toggleName={null}
      toggleHint=""
      actions={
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
      }
      onOwn={own}
      data={{
        "data-agent-finding-card": "",
        "aria-current": navigation?.card()?.id === props.entry.id ? "true" : undefined,
      }}
      ref={(element) => {
        card = element;
        element.tabIndex = 0;
        element.addEventListener("keydown", onKeyDown);
      }}
    >
      <Show when={body()} keyed>
        {(block) => (
          <AgentFindingBody
            row={row()}
            block={block}
            pin={`${row().id}:${record()!.revision}`}
            selections={target}
            session={props.session}
          />
        )}
      </Show>
    </AgentCard>
  );
}
