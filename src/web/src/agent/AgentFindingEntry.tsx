import { MessageSquare, Minus, Plus } from "lucide-solid";
import { type JSX, onCleanup, Show } from "solid-js";
import type { AgentBlock, ClientSession } from "../bridge";
import { keyHint } from "../commands/key-hint";
import { CommandIds } from "../commands/types";
import { AgentBlockContent } from "./AgentBlockContent";
import { AgentCallPath } from "./AgentCallPath";
import { AgentMarkdown } from "./AgentMarkdown";
import type { AgentBlockTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { chartHeight } from "./agent-block-layout";
import { ownCommandOnFocus } from "./agent-command-owner";
import { installTextSelection, selectionLabel } from "./agent-reply-selection";
import { agentBlock, findingOpen } from "./block-store";
import type { AgentSelection } from "./composer-state";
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
  // What a comment is about: the finding by name, over the words highlighted in it, if any.
  const about = (excerpt: string | null): AgentSelection => {
    const block = record()?.block;
    const name = `Finding "${block?.title}" (${block?.id})`;
    return excerpt === null
      ? { label: selectionLabel(block?.title ?? ""), text: name }
      : { label: selectionLabel(excerpt), text: `${name}\n\n${excerpt}` };
  };
  let commentButton: HTMLButtonElement | undefined;
  let selection: ReturnType<typeof installTextSelection> | undefined;
  const select = (card: HTMLElement): void => {
    selection = installTextSelection(card, props.session, about);
    onCleanup(selection.dispose);
  };
  const comment = (): boolean => {
    if (selection === undefined || commentButton === undefined) return false;
    selection.comment(about(null), commentButton);
    return true;
  };
  // The finding last pressed or focused owns Comment on Finding, until the user moves on; the omnibar keeps it.
  const own = ownCommandOnFocus(CommandIds.commentAgentFinding, "agentFindingFocused", comment);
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
          ref={select}
          onFocusIn={own}
          onPointerDown={own}
        >
          <div class="agent-finding-top">
            <Show when={evidence(block())} fallback={<div class={HEAD}>{label(block())}</div>}>
              <button type="button" class={HEAD} aria-expanded={open()} ref={head} onClick={toggle}>
                {label(block())}
                <span class="agent-finding-toggle">
                  <span class="ui-icon">{open() ? <Minus /> : <Plus />}</span>
                </span>
              </button>
            </Show>
            <button
              type="button"
              class="ui-icon-button agent-finding-comment"
              title={`Comment on Finding${keyHint(CommandIds.commentAgentFinding)}`}
              aria-label="Comment on Finding"
              ref={commentButton}
              onClick={comment}
            >
              <MessageSquare aria-hidden="true" />
            </button>
          </div>
          <Show when={open() ? evidence(block()) : null}>
            {(finding) => (
              <div class="agent-finding-detail">
                <Show when={finding().path} keyed>
                  {(path) => <AgentCallPath path={path} pathKey={pin()} session={props.session} />}
                </Show>
                <Show when={finding().chart}>
                  <div style={{ height: `${chartHeight}px` }}>{content(block(), "chart")}</div>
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
            )}
          </Show>
        </article>
      )}
    </Show>
  );
}
