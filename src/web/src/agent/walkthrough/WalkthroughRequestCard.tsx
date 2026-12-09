import { BookOpen, Square } from "lucide-solid";
import { createMemo, type JSX, Show } from "solid-js";
import { liveKeyHint } from "../../commands/keys-live";
import { runCommandInSessionWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import type { AsideEntryProps } from "../AgentAsideEntry";
import { AgentCard } from "../AgentCard";
import { AgentCardOpenButton } from "../AgentCardOpenButton";
import { DISCLOSURE_ROW, DisclosureIcon } from "../AgentDisclosure";
import { AgentMarkdown } from "../AgentMarkdown";
import { NestedTranscript } from "../AgentNestedCard";
import { requestedWalkthrough } from "../AgentPaneBlocks";
import { hasPendingRequest } from "../AgentPendingRequests";
import {
  cardCollapsed,
  openCard,
  openCardTitle,
  ownCardOnFocus,
  setCardCollapsed,
  stopAside,
} from "../agent-cards";
import { ownCommandOnFocus } from "../agent-command-owner";
import { agentBlock } from "../block-store";
import { CollapsibleCardContent } from "../CollapsibleCardContent";
import { pendingQuestion, WaitingQuestion } from "./WalkthroughCard";

/** The side conversation owns generation; its published block owns the reader. */
export function WalkthroughRequestCard(props: AsideEntryProps): JSX.Element {
  const conversationId = props.entry.conversationId!;
  const aside = { kind: "aside", conversationId } as const;
  const published = createMemo(() => {
    const row = requestedWalkthrough(props.entry);
    if (!row?.block) return;
    const block = agentBlock(props.session, row.block.key)?.block;
    if (block?.walkthrough)
      return {
        title: block.title,
        overview: block.walkthrough,
        card: { kind: "walkthrough", conversationId, blockId: block.id } as const,
      };
  });
  const pending = () =>
    props.entry.pendingEntries ?? props.entry.asideEntries?.filter(hasPendingRequest) ?? [];
  const waiting = () => pendingQuestion(props.session, published()?.card);
  const working = () => props.entry.asideActive === true;
  const retryable = () => !working() && !published();
  const stopped = () => props.entry.walkthroughRequest?.stopped;
  const status = () => {
    if (pending().length || waiting()) return "Needs input";
    const ready = published();
    if (ready) {
      const count = ready.overview.stops.length;
      return `${count} ${count === 1 ? "stop" : "stops"}`;
    }
    return working() ? "Generating…" : stopped() ? "Stopped" : "Failed";
  };
  const collapsed = () => cardCollapsed(props.session, props.entry);
  const toggle = () => setCardCollapsed(props.session, aside, !collapsed());
  const detailsOpen = () => props.expandedDetails.has(props.entry.id);
  const ownDetails = ownCommandOnFocus(
    CommandIds.toggleWalkthroughDetails,
    "walkthroughRequestFocused",
    (_args, context) => {
      if (context.session !== props.session) return false;
      const open = collapsed() || !detailsOpen();
      if (collapsed()) setCardCollapsed(props.session, aside, false);
      props.onDetailsToggle(props.entry.id, open);
      return true;
    },
  );
  const own = ownCardOnFocus(() => ({
    session: props.session,
    card: published()?.card ?? aside,
    toggle,
    play: null,
  }));
  const title = () => published()?.title ?? props.entry.label;
  return (
    <AgentCard
      class="agent-walkthrough-request"
      title={
        <>
          <span class="ui-icon">
            <BookOpen aria-hidden="true" />
          </span>
          {title()}
        </>
      }
      expandable={true}
      label={title()}
      collapsed={collapsed()}
      headOnly={collapsed() && !pending().length && !waiting() && !retryable()}
      meta={<small role="status">{status()}</small>}
      wrapLabel={true}
      onToggle={toggle}
      toggleName={null}
      toggleHint={liveKeyHint(CommandIds.toggleAgentAside)}
      actions={
        <>
          <Show when={working() && !published()}>
            <button
              type="button"
              class="ui-icon-button"
              aria-label="Stop generating walkthrough"
              title={`Stop generating walkthrough${liveKeyHint(CommandIds.stopAgentAside)}`}
              onClick={() => void stopAside(props.session, conversationId)}
            >
              <span class="ui-icon">
                <Square aria-hidden="true" />
              </span>
            </button>
          </Show>
          <Show when={published()}>
            {(read) => <AgentCardOpenButton session={props.session} card={read().card} />}
          </Show>
        </>
      }
      onOwn={(event) => {
        own(event);
        ownDetails(event);
      }}
      data={{ "data-walkthrough-request": conversationId }}
    >
      <Show when={pending().length}>
        <NestedTranscript {...props} entries={pending()} pendingOnly={true} />
      </Show>
      <Show when={waiting()}>
        {(question) => (
          <WaitingQuestion session={props.session} card={published()!.card} question={question()} />
        )}
      </Show>
      <Show when={retryable()}>
        <div class="walkthrough-request-outcome">
          <span>
            {stopped()
              ? "Walkthrough generation stopped."
              : (props.entry.walkthroughRequest?.error ??
                "The agent finished without publishing a walkthrough.")}
          </span>
          <button
            type="button"
            class="ui-button"
            title={`Try again${liveKeyHint(CommandIds.retryWalkthrough)}`}
            onClick={() =>
              void runCommandInSessionWithFeedback(props.session, CommandIds.retryWalkthrough, {
                conversationId,
              })
            }
          >
            Try again
          </button>
        </div>
      </Show>
      <CollapsibleCardContent collapsed={collapsed()}>
        <div class="walkthrough-request-content">
          <Show
            when={published()}
            fallback={
              <Show when={working() && !pending().length}>
                Reading the source for this walkthrough.
              </Show>
            }
          >
            {(read) => (
              <AgentMarkdown
                attachable={false}
                cacheKey={read().overview}
                content={read().overview.gist}
                flavor="agent"
                renderMermaid={false}
                session={props.session}
              />
            )}
          </Show>
          <div class="walkthrough-request-actions">
            <Show when={published()}>
              {(read) => (
                <button
                  type="button"
                  class="ui-button"
                  title={openCardTitle()}
                  onClick={() => void openCard(props.session, read().card)}
                >
                  Open walkthrough
                </button>
              )}
            </Show>
            <button
              type="button"
              class={DISCLOSURE_ROW}
              aria-expanded={detailsOpen()}
              title={`Toggle Walkthrough Details${liveKeyHint(CommandIds.toggleWalkthroughDetails)}`}
              onClick={() =>
                void runCommandInSessionWithFeedback(
                  props.session,
                  CommandIds.toggleWalkthroughDetails,
                )
              }
            >
              <DisclosureIcon />
              Details
            </button>
          </div>
          <Show when={detailsOpen()}>
            <div class="walkthrough-request-prompt">{props.entry.summary}</div>
            <button
              type="button"
              class="ui-button"
              title={openCardTitle()}
              onClick={() => void openCard(props.session, aside)}
            >
              View conversation
            </button>
          </Show>
        </div>
      </CollapsibleCardContent>
    </AgentCard>
  );
}
