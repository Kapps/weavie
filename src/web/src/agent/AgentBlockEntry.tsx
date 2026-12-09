import { Paperclip } from "lucide-solid";
import { type JSX, Show, useContext } from "solid-js";
import "./agent-blocks.css";
import type { ClientSession } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";
import { AgentBlockContent } from "./AgentBlockContent";
import { AgentCardOpenButton } from "./AgentCardOpenButton";
import { cardOf } from "./AgentPaneBlocks";
import type { AgentBlockTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { chartHeight } from "./agent-block-layout";
import { wholeBlockSelection } from "./agent-block-selection";
import { blockUpdatedAt, ownCardOnFocus } from "./agent-cards";
import { ownCommandOnFocus } from "./agent-command-owner";
import { AgentCardToggleContext, AgentRowContext } from "./agent-row-context";
import { agentBlock } from "./block-store";
import { attachAgentSelection, conversationSelections } from "./composer-store";

/**
 * A chart or table: a fixed frame whose contents follow the block's latest state. `height` is the frame's height in
 * an editor tab, where the user sizes it; null keeps the transcript's.
 */
export function AgentBlockEntry(props: {
  entry: AgentBlockTranscriptEntry;
  session: ClientSession;
  height: number | null;
}): JSX.Element {
  const row = useContext(AgentRowContext);
  // A block outside a dashboard opens alone from the pane's transcript; a dashboard's opens with its card, and
  // one in a tab, where there is no transcript row, is already open.
  const card =
    props.entry.dashboardId === undefined && row !== undefined ? cardOf(props.entry) : null;
  const record = () => agentBlock(props.session, props.entry.block.key);
  const title = () => record()?.block.title ?? props.entry.summary ?? "";
  const attachAll = (): boolean => {
    const block = record()?.block;
    if (block === undefined) return false;
    attachAgentSelection(props.session, wholeBlockSelection(block));
    return true;
  };
  // The block last pressed or focused owns Attach Block to Prompt, until the user moves on; the omnibar keeps it.
  const own = ownCommandOnFocus(CommandIds.attachAgentBlock, "agentBlockFocused", attachAll);
  // A lone block has no collapsed state; Alt+B over it acts on the card around it, a BTW's.
  const enclosing = useContext(AgentCardToggleContext);
  const ownCard = ownCardOnFocus(() =>
    card === null ? null : { session: props.session, card, toggle: enclosing ?? null, play: null },
  );
  const press = (event: Event): void => {
    own(event);
    ownCard(event);
  };
  const heading = () => (
    <div class="agent-entry-head">
      <span class="agent-block-title">{title()}</span>
      <button
        type="button"
        class="ui-icon-button agent-block-attach"
        title={`Attach Block to Prompt${keyHint(CommandIds.attachAgentBlock)}`}
        aria-label="Attach Block to Prompt"
        onClick={attachAll}
      >
        <span class="ui-icon">
          <Paperclip />
        </span>
      </button>
      <Show when={card}>
        {(open) => <AgentCardOpenButton session={props.session} card={open()} />}
      </Show>
      <Show when={record()?.block.updatedAtMs}>
        {(time) => <span class="agent-entry-status">{blockUpdatedAt(time())}</span>}
      </Show>
    </div>
  );
  return (
    <div
      class="agent-entry agent-entry-block"
      data-block={props.entry.block.kind}
      data-sized={props.height === null ? undefined : ""}
      style={{
        height:
          props.height !== null
            ? `${props.height}px`
            : props.entry.block.kind === "chart"
              ? `${chartHeight}px`
              : undefined,
      }}
      onFocusIn={press}
      onPointerDown={press}
    >
      <Show when={!record()?.block.table}>{heading()}</Show>
      <div class="agent-block-body">
        <AgentBlockContent
          session={props.session}
          selections={conversationSelections(props.session, undefined)}
          entryId={props.entry.id}
          id={props.entry.block.id}
          title={title()}
          tableHeading={heading}
          chart={record()?.block.chart}
          table={record()?.block.table}
        />
      </div>
    </div>
  );
}
