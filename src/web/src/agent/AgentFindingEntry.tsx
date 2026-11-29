import { Minus, Plus } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { AgentBlockContent } from "./AgentBlockContent";
import { AgentCallPath } from "./AgentCallPath";
import { AgentMarkdown } from "./AgentMarkdown";
import type { AgentBlockTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { chartHeight } from "./agent-block-layout";
import { agentBlock, findingOpen } from "./block-store";
import { FindingMentions } from "./finding-mentions";
import "./agent-findings.css";

const HEAD = "ui-row ui-row-stack agent-finding-head";

/**
 * A pinned finding where the agent pinned it: its title, always shown, over the evidence the user opens. It draws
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
  // What the card opens to: the call path, chart and table Weavie draws, over the agent's markdown.
  const evidence = (block: AgentBlock) => {
    const finding = block.finding;
    return finding?.path || finding?.chart || finding?.table || finding?.detail ? finding : null;
  };
  const record = () => agentBlock(props.session, props.entry.block.key);
  // One pin of this row: a correction's path and table start from their own pick, sort and filters.
  const pin = (): string => `${props.entry.id}:${record()?.revision}`;
  const content = (block: AgentBlock, part: "chart" | "table"): JSX.Element => (
    <AgentBlockContent
      session={props.session}
      entryId={pin()}
      id={block.id}
      title={block.title}
      chart={part === "chart" ? block.finding?.chart : null}
      table={part === "table" ? block.finding?.table : null}
    />
  );
  return (
    <Show when={record()?.block}>
      {(block) => (
        <article
          class="agent-entry agent-finding ui-card"
          data-open={open() && evidence(block()) ? "" : undefined}
        >
          <Show when={evidence(block())} fallback={<div class={HEAD}>{label(block())}</div>}>
            {(finding) => (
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
                      <Show when={finding().path} keyed>
                        {(path) => (
                          <AgentCallPath path={path} pathKey={pin()} session={props.session} />
                        )}
                      </Show>
                      <Show when={finding().chart}>
                        <div style={{ height: `${chartHeight}px` }}>
                          {content(block(), "chart")}
                        </div>
                      </Show>
                      <Show when={finding().table}>{content(block(), "table")}</Show>
                      <Show when={finding().detail}>
                        {(detail) => (
                          <AgentMarkdown
                            attachable={false}
                            cacheKey={finding()}
                            content={detail()}
                            flavor="agent"
                            renderMermaid={true}
                            session={props.session}
                          />
                        )}
                      </Show>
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
