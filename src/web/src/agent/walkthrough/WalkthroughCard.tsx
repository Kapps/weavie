import { For, type JSX, Show } from "solid-js";
import type { ClientSession } from "../../bridge";
import { liveKeyHint } from "../../commands/keys-live";
import { CommandIds } from "../../commands/types";
import { type AgentCardRef, cardTabPath } from "../../editor/tab-entry";
import { AgentCard } from "../AgentCard";
import { AgentCardOpenButton } from "../AgentCardOpenButton";
import { AgentMarkdown } from "../AgentMarkdown";
import type { AgentBlockTranscriptEntry } from "../AgentPaneTranscriptTypes";
import { hasPendingRequest } from "../AgentPendingRequests";
import { cardCollapsed, openCard, ownCardOnFocus, setCardCollapsed } from "../agent-cards";
import { agentBlock } from "../block-store";
import { CollapsibleCardContent } from "../CollapsibleCardContent";
import { StopRow } from "./WalkthroughStop";
import { walkthroughQuestions } from "./walkthrough-page";
import { requestTarget, type WalkthroughTarget } from "./walkthrough-view";
import "./walkthrough.css";

type ReaderCard = Extract<AgentCardRef, { kind: "walkthrough" }>;

function openAt(session: ClientSession, card: ReaderCard, target: WalkthroughTarget): void {
  requestTarget(session, cardTabPath(card), target);
  void openCard(session, card);
}

export function pendingQuestion(
  session: ClientSession,
  card: ReaderCard | undefined,
): string | undefined {
  return (
    card &&
    walkthroughQuestions(session, card.conversationId, card.blockId).find(({ entry }) =>
      (entry.asideEntries ?? []).some(hasPendingRequest),
    )?.entry.conversationId
  );
}

export function WaitingQuestion(props: {
  session: ClientSession;
  card: ReaderCard;
  question: string;
}): JSX.Element {
  return (
    <button
      type="button"
      class="ui-row"
      onClick={() => openAt(props.session, props.card, { question: props.question })}
    >
      <span class="ui-row-name">A question is waiting for you</span>
    </button>
  );
}

/** A walkthrough's card in the pane: the short version and its stops; a stop opens the tab there. */
export function WalkthroughCard(props: {
  entry: AgentBlockTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  const blockId = props.entry.block.id;
  const card = {
    kind: "walkthrough",
    conversationId: props.entry.conversationId ?? null,
    blockId,
  } as const;
  const walkthrough = () => agentBlock(props.session, props.entry.block.key)?.block.walkthrough;
  const collapsed = () => cardCollapsed(props.session, props.entry);
  const toggle = () => setCardCollapsed(props.session, card, !collapsed());
  const own = ownCardOnFocus(() => ({ session: props.session, card, toggle, play: null }));
  const waiting = () => pendingQuestion(props.session, card);

  return (
    <AgentCard
      class="agent-aside"
      title={null}
      expandable={true}
      label={`Walkthrough · ${props.entry.summary ?? blockId}`}
      collapsed={collapsed()}
      headOnly={collapsed() && waiting() === undefined}
      meta={null}
      wrapLabel={false}
      onToggle={toggle}
      toggleName={null}
      toggleHint={liveKeyHint(CommandIds.toggleAgentAside)}
      actions={<AgentCardOpenButton session={props.session} card={card} />}
      onOwn={own}
      data={{ "data-agent-walkthrough": blockId }}
    >
      <Show when={walkthrough()}>
        {(read) => (
          // Laid out as a BTW card's transcript: the gist as a reply, the stops as rows beside it.
          <div class="walkthrough-card agent-aside-transcript">
            <CollapsibleCardContent collapsed={collapsed()}>
              <div class="agent-entry agent-entry-message agent-tone-assistant">
                <AgentMarkdown
                  attachable={false}
                  cacheKey={read()}
                  content={read().gist}
                  flavor="agent"
                  renderMermaid={false}
                  session={props.session}
                />
              </div>
              <For each={read().stops}>
                {(stop, index) => (
                  <StopRow
                    stop={stop}
                    index={index()}
                    title={`Open at Stop ${index() + 1}`}
                    onClick={() => openAt(props.session, card, { stopId: stop.id })}
                  />
                )}
              </For>
            </CollapsibleCardContent>
            <Show when={waiting()}>
              {(question) => (
                <WaitingQuestion session={props.session} card={card} question={question()} />
              )}
            </Show>
          </div>
        )}
      </Show>
    </AgentCard>
  );
}
