import { Minus, Plus } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { AgentMarkdown } from "./AgentMarkdown";
import type { AgentBlockTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { agentBlock, findingOpen } from "./block-store";
import { FindingMentions } from "./finding-mentions";
import "./agent-findings.css";

const HEAD = "ui-row ui-row-stack agent-finding-head";

/**
 * A pinned finding where the agent pinned it: its title, always shown, over the detail the user opens. It draws
 * from the block's latest state alone, since its row still names the title a correction replaced.
 */
export function AgentFindingEntry(props: {
  entry: AgentBlockTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  // Held by row, so a finding pinned under the id of one a refused turn took away starts closed.
  const [open, setOpen] = findingOpen(props.session, props.entry.id);
  let head: HTMLButtonElement | undefined;
  // The pane rests at its end, so a card opened there would push its own title out of view.
  const toggle = (): void => {
    if (setOpen(!open())) requestAnimationFrame(() => head?.scrollIntoView({ block: "nearest" }));
  };
  const label = (block: AgentBlock): JSX.Element => (
    <span class="agent-finding-main">
      <span class="agent-entry-label">Finding</span>
      <span class="agent-finding-title">{block.title}</span>
    </span>
  );
  return (
    <Show when={agentBlock(props.session, props.entry.block.key)?.block}>
      {(block) => (
        <article
          class="agent-entry agent-finding ui-card"
          data-open={open() && block().finding?.detail ? "" : undefined}
        >
          <Show when={block().finding?.detail} fallback={<div class={HEAD}>{label(block())}</div>}>
            {(detail) => (
              <>
                <button
                  type="button"
                  class={HEAD}
                  aria-expanded={open()}
                  ref={head}
                  onClick={toggle}
                >
                  {label(block())}
                  <span class="agent-finding-toggle">
                    <span class="ui-icon">{open() ? <Minus /> : <Plus />}</span>
                  </span>
                </button>
                <Show when={open()}>
                  <FindingMentions.Provider value={false}>
                    <div class="agent-finding-detail">
                      <AgentMarkdown
                        attachable={false}
                        cacheKey={block().finding!}
                        content={detail()}
                        flavor="agent"
                        renderMermaid={true}
                        session={props.session}
                      />
                    </div>
                  </FindingMentions.Provider>
                </Show>
              </>
            )}
          </Show>
        </article>
      )}
    </Show>
  );
}
