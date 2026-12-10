import { For, type JSX } from "solid-js";
import type { ClientSession } from "../bridge";
import { createHeightResize } from "../chrome/height-resize";
import { AgentBlockEntry } from "./AgentBlockEntry";
import { AgentCardTabFrame } from "./AgentCardTabFrame";
import type { AgentBlockTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { chartHeight } from "./agent-block-layout";

/** What a blocks tab saves with its tab: each block's height as the user sized it, by block id. */
export interface BlocksTabViewState {
  heights: Record<string, number>;
}

const minimumHeight = 160;

/** A dashboard's blocks, or one block, one per row at editor width; each row's height is the user's to drag. */
export default function AgentBlocksTab(props: {
  session: ClientSession;
  kind: "dashboard" | "block";
  path: string;
  viewState: () => BlocksTabViewState | null;
  setViewState: (state: BlocksTabViewState) => void;
  bind(element: HTMLElement): () => void;
}): JSX.Element {
  const heightOf = (id: string): number | null => props.viewState()?.heights[id] ?? null;
  const setHeight = (id: string, height: number): void =>
    props.setViewState({
      heights: { ...props.viewState()?.heights, [id]: height },
    });
  return (
    <AgentCardTabFrame
      session={props.session}
      kind={props.kind}
      path={props.path}
      noun={props.kind}
      class="agent-blocks-tab"
      bind={props.bind}
    >
      {(card) => (
        <For
          each={
            (card().kind === "dashboard"
              ? (card().asideEntries ?? [])
              : [card()]) as AgentBlockTranscriptEntry[]
          }
        >
          {(block) => (
            <BlockRow
              block={block}
              session={props.session}
              height={heightOf(block.block.id)}
              setHeight={(height) => setHeight(block.block.id, height)}
            />
          )}
        </For>
      )}
    </AgentCardTabFrame>
  );
}

function BlockRow(props: {
  block: AgentBlockTranscriptEntry;
  session: ClientSession;
  height: number | null;
  setHeight: (height: number) => void;
}): JSX.Element {
  let frame!: HTMLDivElement;
  const resize = createHeightResize({
    measure: () => frame.getBoundingClientRect().height,
    saved: () => props.height,
    save: props.setHeight,
    minimum: minimumHeight,
  });
  return (
    <div class="agent-blocks-tab-row">
      <div ref={frame}>
        <AgentBlockEntry
          entry={props.block}
          session={props.session}
          height={resize.height() ?? (props.block.block.kind === "chart" ? chartHeight : null)}
        />
      </div>
      <resize.Handle label={`Resize ${props.block.summary ?? props.block.label}`} hint="" />
    </div>
  );
}
