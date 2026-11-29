import { Minus, Plus } from "lucide-solid";
import { type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { AgentMarkdown } from "./AgentMarkdown";
import type { AgentBlockTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { agentBlock, findingOpen } from "./block-store";
import "./agent-findings.css";

const HEAD = "ui-row ui-row-stack agent-finding-head";

/** A pinned finding where the agent pinned it: its title, always shown, over the detail the user opens. */
export function AgentFindingEntry(props: {
  entry: AgentBlockTranscriptEntry;
  session: ClientSession;
}): JSX.Element {
  const block = () => agentBlock(props.session, props.entry.block.key)?.block;
  const title = () => block()?.title ?? props.entry.summary ?? "";
  const [open, setOpen] = findingOpen(props.session, props.entry.block.key);
  let head: HTMLButtonElement | undefined;
  // The pane rests at its end, so a card opened there would push its own title out of view.
  const toggle = (): void => {
    if (setOpen(!open())) requestAnimationFrame(() => head?.scrollIntoView({ block: "nearest" }));
  };
  const label = (): JSX.Element => (
    <span class="agent-finding-main">
      <span class="agent-entry-label">Finding</span>
      <span class="agent-finding-title">{title()}</span>
    </span>
  );
  return (
    <article
      class="agent-entry agent-finding ui-card"
      data-open={open() && block()?.finding?.detail ? "" : undefined}
    >
      <Show when={block()?.finding?.detail} fallback={<div class={HEAD}>{label()}</div>}>
        {(detail) => (
          <>
            <button type="button" class={HEAD} aria-expanded={open()} ref={head} onClick={toggle}>
              {label()}
              <span class="agent-finding-toggle">
                <span class="ui-icon">{open() ? <Minus /> : <Plus />}</span>
              </span>
            </button>
            <Show when={open()}>
              <div class="agent-finding-detail">
                <AgentMarkdown
                  attachable={false}
                  cacheKey={block()!.finding!}
                  content={detail()}
                  flavor="agent"
                  renderMermaid={true}
                  session={props.session}
                />
              </div>
            </Show>
          </>
        )}
      </Show>
    </article>
  );
}
