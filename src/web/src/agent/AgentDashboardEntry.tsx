import { For, type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import { AgentBlockEntry } from "./AgentBlockEntry";
import { AgentCard } from "./AgentCard";
import { AgentCardOpenButton } from "./AgentCardOpenButton";
import type { AgentBlockTranscriptEntry, AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { blockUpdatedAt, cardCollapsed, ownCardOnFocus, setCardCollapsed } from "./agent-cards";
import { agentBlock } from "./block-store";

/** A dashboard's card: its blocks at full size, or, collapsed, what it holds and when it last changed. */
export function AgentDashboardEntry(props: {
  entry: AgentTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  const dashboardId = props.entry.dashboardId!;
  const conversationId = props.entry.conversationId ?? null;
  const card = { kind: "dashboard", conversationId, dashboardId } as const;
  const collapsed = () => cardCollapsed(props.session, props.entry);
  const blocks = () => (props.entry.asideEntries ?? []) as AgentBlockTranscriptEntry[];
  const toggle = () => setCardCollapsed(props.session, card, !collapsed());
  const own = ownCardOnFocus(() => ({ session: props.session, card, toggle, play: null }));

  return (
    <AgentCard
      class="agent-aside"
      title={null}
      expandable={true}
      label={`Dashboard · ${props.entry.summary ?? dashboardId}`}
      collapsed={collapsed()}
      headOnly={collapsed()}
      meta={
        <Show when={collapsed()}>
          <small>{dashboardMeta(props.session, blocks())}</small>
        </Show>
      }
      wrapLabel={false}
      onToggle={toggle}
      toggleName={null}
      toggleHint={liveKeyHint(CommandIds.toggleAgentAside)}
      actions={<AgentCardOpenButton session={props.session} card={card} />}
      onOwn={own}
      data={{ "data-agent-dashboard": dashboardId }}
    >
      <div class="agent-dashboard-blocks">
        <For each={blocks()}>
          {(block) => <AgentBlockEntry entry={block} session={props.session} height={null} />}
        </For>
      </div>
    </AgentCard>
  );
}

/** "4 charts · 1 table · updated 14:32", leaving out what a dashboard doesn't have. */
function dashboardMeta(
  session: ClientSession,
  blocks: readonly AgentBlockTranscriptEntry[],
): string {
  const count = (kind: "chart" | "table") =>
    blocks.filter((block) => block.block.kind === kind).length;
  const latest = Math.max(
    0,
    ...blocks.map((block) => agentBlock(session, block.block.key)?.block.updatedAtMs ?? 0),
  );
  return [
    plural(count("chart"), "chart"),
    plural(count("table"), "table"),
    latest > 0 ? blockUpdatedAt(latest) : "",
  ]
    .filter((part) => part.length > 0)
    .join(" · ");
}

const plural = (count: number, noun: string): string =>
  count === 0 ? "" : `${count} ${noun}${count === 1 ? "" : "s"}`;
