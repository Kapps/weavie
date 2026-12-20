import { createEffect, type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { cardTabPath } from "../editor/tab-entry";
import { AgentAsideReply } from "./AgentAsideReply";
import { AgentCardTabFrame } from "./AgentCardTabFrame";
import { NestedTranscript } from "./AgentNestedCard";
import type { AgentSubagentInfo, AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { liveNow } from "./live-clock";
import { createNestedExpansion } from "./nested-expansion";
import { agentPaneModel } from "./pane-store";
import { SubagentStatus } from "./SubagentStatus";

/** A subagent's or BTW's whole transcript as an editor tab, rendered like the agent pane; a BTW keeps its reply box. */
export default function AgentConversationTab(props: {
  session: ClientSession;
  kind: "subagent" | "aside";
  path: string;
  bind(element: HTMLElement): () => void;
}): JSX.Element {
  const expansion = createNestedExpansion(props.session);
  let pane: HTMLElement | undefined;
  createEffect(() => {
    const readers = agentPaneModel(props.session)?.readers;
    const target = readers?.contextRow();
    if (
      !target ||
      props.path !== cardTabPath({ kind: "aside", conversationId: target.conversationId })
    )
      return;
    queueMicrotask(() => {
      const row = pane?.querySelector<HTMLElement>(
        `[data-agent-entry="${CSS.escape(target.card)}"]`,
      );
      if (!row?.checkVisibility()) return;
      row.scrollIntoView({ block: "start" });
      const card = row.matches("[data-agent-finding-card]")
        ? row
        : row.querySelector<HTMLElement>("[data-agent-finding-card]");
      card?.focus({ preventScroll: true });
      readers?.setContextRow(null);
    });
  });
  return (
    <AgentCardTabFrame
      session={props.session}
      kind={props.kind}
      path={props.path}
      noun="conversation"
      class=""
      bind={(node) => {
        pane = node;
        return props.bind(node);
      }}
    >
      {(card) => (
        <>
          <Show when={card().subagent}>
            {(subagent) => <SubagentHeader card={card()} subagent={subagent()} />}
          </Show>
          <NestedTranscript
            pendingOnly={false}
            entries={card().asideEntries ?? []}
            expandedDetails={expansion.expandedDetails()}
            keyboardRequestKey={null}
            onUpdatesToggle={expansion.onUpdatesToggle}
            onDetailsToggle={expansion.onDetailsToggle}
            session={props.session}
          />
          <Show when={props.kind === "aside"}>
            <AgentAsideReply session={props.session} entry={card()} />
          </Show>
        </>
      )}
    </AgentCardTabFrame>
  );
}

function SubagentHeader(props: {
  card: AgentTranscriptEntry;
  subagent: AgentSubagentInfo;
}): JSX.Element {
  const now = liveNow(() => props.subagent.state === "running");
  return (
    <article class={`agent-entry agent-entry-subagent agent-tone-${props.card.tone}`}>
      <div class="agent-entry-head">
        <span class="agent-entry-label">Subagent</span>
        <SubagentStatus info={props.subagent} now={now()} />
      </div>
      <div class="agent-entry-main">
        <div class="agent-entry-summary">{props.subagent.name}</div>
        <Show when={props.subagent.task}>
          {(task) => <div class="agent-entry-detail">{task()}</div>}
        </Show>
      </div>
    </article>
  );
}
