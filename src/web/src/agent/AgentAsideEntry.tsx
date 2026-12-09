import { Square } from "lucide-solid";
import type { JSX, Signal } from "solid-js";
import { Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import { AgentAsideReply } from "./AgentAsideReply";
import { AgentCard } from "./AgentCard";
import { AgentCardOpenButton } from "./AgentCardOpenButton";
import { NestedTranscript } from "./AgentNestedCard";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { hasPendingRequest } from "./AgentPendingRequests";
import { cardCollapsed, ownCardOnFocus, setCardCollapsed, stopAside } from "./agent-cards";
import { CollapsibleCardContent } from "./CollapsibleCardContent";
import { pressPlayResults } from "./PlayResults";

/** A BTW's card: its transcript and reply box, with Stop while it works. A walkthrough question supplies its heading and
 * the quote it was asked about. */
export interface AsideEntryProps {
  entry: AgentTranscriptEntry;
  question?: { label: string; height: Signal<number | null> };
  quote?: JSX.Element;
  expandedDetails: ReadonlySet<string>;
  onDetailsToggle: (entryId: string, open: boolean) => void;
  onUpdatesToggle: (entryId: string, open: boolean) => void;
  keyboardRequestKey: string | null;
  session: ClientSession;
}

export function AsideEntry(props: AsideEntryProps): JSX.Element {
  const conversationId = props.entry.conversationId;
  if (typeof conversationId !== "string" || conversationId.length === 0) {
    throw new Error("An aside entry requires a conversation id.");
  }
  const card = { kind: "aside", conversationId } as const;
  const collapsed = () => cardCollapsed(props.session, props.entry);
  const toggle = () => setCardCollapsed(props.session, card, !collapsed());
  let article: HTMLElement | undefined;
  const play = () => !collapsed() && article !== undefined && pressPlayResults(article);
  const own = ownCardOnFocus(() => ({ session: props.session, card, toggle, play }));

  return (
    <AgentCard
      class="agent-aside"
      inlineReply={
        props.question === undefined
          ? undefined
          : { session: props.session, height: props.question.height }
      }
      footer={
        <CollapsibleCardContent collapsed={collapsed()}>
          <AgentAsideReply session={props.session} entry={props.entry} />
        </CollapsibleCardContent>
      }
      title={null}
      expandable={true}
      label={props.question?.label ?? props.entry.label}
      collapsed={collapsed()}
      headOnly={collapsed() && !(props.entry.asideEntries ?? []).some(hasPendingRequest)}
      meta={
        <Show when={props.entry.status !== null}>
          <small>{props.entry.status}</small>
        </Show>
      }
      wrapLabel={false}
      onToggle={toggle}
      toggleName={null}
      toggleHint={liveKeyHint(CommandIds.toggleAgentAside)}
      actions={
        <>
          <Show when={props.entry.asideActive === true}>
            <button
              type="button"
              class="ui-icon-button"
              aria-label="Stop"
              title={`Stop${liveKeyHint(CommandIds.stopAgentAside)}`}
              onClick={() => void stopAside(props.session, conversationId)}
            >
              <span class="ui-icon">
                <Square aria-hidden="true" />
              </span>
            </button>
          </Show>
          <AgentCardOpenButton session={props.session} card={card} />
        </>
      }
      onOwn={own}
      ref={(element) => {
        article = element;
      }}
      data={{ "data-agent-aside": conversationId }}
    >
      <CollapsibleCardContent collapsed={collapsed()}>{props.quote}</CollapsibleCardContent>
      <NestedTranscript
        entries={props.entry.asideEntries ?? []}
        pendingOnly={collapsed()}
        expandedDetails={props.expandedDetails}
        keyboardRequestKey={props.keyboardRequestKey}
        onDetailsToggle={props.onDetailsToggle}
        onUpdatesToggle={props.onUpdatesToggle}
        session={props.session}
      />
    </AgentCard>
  );
}
