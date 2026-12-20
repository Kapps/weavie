import { type JSX, Show } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { AgentBlockContent } from "./AgentBlockContent";
import { AgentCallPath } from "./AgentCallPath";
import { AgentFindingPoints } from "./AgentFindingPoints";
import { AgentMarkdown } from "./AgentMarkdown";
import { asideReplyBlocked } from "./AgentPaneSideConversations";
import { chartHeight } from "./agent-block-layout";
import { type ConversationSelections, conversationSelections } from "./composer-store";
import { FindingMentions } from "./finding-mentions";
import { agentPaneModel } from "./pane-store";

export const missingFindingEvidence = "Evidence was not recorded for this revision.";

export function findingSelections(
  session: ClientSession,
  conversationId: string | null | undefined,
): ConversationSelections {
  return conversationSelections(
    session,
    conversationId
      ? {
          id: conversationId,
          unavailable: () =>
            asideReplyBlocked(agentPaneModel(session)?.conversation(conversationId)),
        }
      : undefined,
  );
}

/**
 * What one finding of a card reads as, each part only when it has one: a correction's change over its title, the
 * plain spoken text, the points, the call path, chart and table Weavie draws, and the agent's markdown.
 */
export function AgentFindingBody(props: {
  change?: string | null;
  surface?: "activity" | "peek";
  block: AgentBlock;
  /** One pin of this row, so a correction's rows, path and table start from their own state. */
  pin: string;
  selections: ConversationSelections;
  session: ClientSession;
}): JSX.Element {
  const finding = () => props.block.finding;
  const content = (part: "chart" | "table"): JSX.Element => (
    <AgentBlockContent
      session={props.session}
      selections={props.selections}
      entryId={props.pin}
      id={props.block.id}
      title={props.block.title}
      chart={part === "chart" ? finding()?.chart : null}
      table={part === "table" ? finding()?.table : null}
    />
  );
  return (
    <FindingMentions.Provider value={false}>
      <div class="agent-finding-detail">
        <Show when={props.change}>
          <p class="agent-finding-change">{props.change}</p>
        </Show>
        <Show when={props.block.evidenceUnavailable}>
          <p role="status">{missingFindingEvidence}</p>
        </Show>
        <Show when={finding()?.say}>{(say) => <p class="agent-finding-say">{say()}</p>}</Show>
        <Show when={finding()?.points?.length ? finding()!.points : undefined}>
          {(points) => (
            <AgentFindingPoints
              surface={props.surface}
              points={points()}
              pinKey={props.pin}
              session={props.session}
            />
          )}
        </Show>
        <Show when={finding()?.path} keyed>
          {(path) => <AgentCallPath path={path} pathKey={props.pin} session={props.session} />}
        </Show>
        <Show when={finding()?.chart}>
          <div style={{ height: `${chartHeight}px` }}>{content("chart")}</div>
        </Show>
        <Show when={finding()?.table}>{content("table")}</Show>
        <Show when={finding()?.detail}>
          {(detail) => (
            <AgentMarkdown
              attachable={false}
              cacheKey={props.block}
              content={detail()}
              flavor="agent"
              renderMermaid={true}
              session={props.session}
            />
          )}
        </Show>
      </div>
    </FindingMentions.Provider>
  );
}
