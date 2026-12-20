import { MessageSquarePlus, WandSparkles, Wrench, X } from "lucide-solid";
import { For, type JSX, Show } from "solid-js";
import { AgentMarkdown } from "../../agent/AgentMarkdown";
import { CommentButton } from "../../agent/CommentButton";
import type { ClientSession } from "../../bridge";
import { keyHint } from "../../commands/key-hint";
import { captureCommandRunnerFor } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import { ItemPosition } from "../review-items/ReviewItemStepper";
import type { PlacedHint } from "./hint-anchor";
import { COMMENT_HINT, commentUnavailable } from "./hint-comment";
import type { HintSeverity } from "./review-hints-store";

export const SEVERITY_LABELS: Record<HintSeverity, string> = {
  bug: "Bug",
  warn: "Warning",
  nit: "Nit",
};

// Text actions precede the comment and dismiss icons.
const ACTIONS = [
  [CommandIds.reviewHintsFix, "Fix", Wrench],
  [CommandIds.reviewHintsFixWith, "Fix with…", WandSparkles],
  [CommandIds.reviewHintsComment, "Comment on PR", MessageSquarePlus],
] as const;

/** A hint title with its `code` spans rendered as code, matching the markdown body; unpaired backticks stay text. */
export function HintTitle(props: { text: string }): JSX.Element {
  const parts = () => {
    const split = props.text.split("`");
    return split.length % 2 === 1 ? split : [props.text];
  };
  return (
    <For each={parts()}>{(part, index) => (index() % 2 === 1 ? <code>{part}</code> : part)}</For>
  );
}

/** The collapsed hint after its line's end: one element, ellipsized to the editor's visible width. */
export function HintPill(props: { placed: PlacedHint }): JSX.Element {
  const hint = () => props.placed.hint;
  return (
    <div
      class={`weavie-hint-pill weavie-hint-${hint().severity}`}
      classList={{ "weavie-hint-changed": props.placed.changed }}
      data-hint-id={hint().id}
    >
      <b>✦ {SEVERITY_LABELS[hint().severity]}</b> <HintTitle text={hint().title} />
    </div>
  );
}

/** The expanded hint below its line: buttons only, since editor-hosted inputs never receive keystrokes. */
export function HintPopover(props: {
  placed: PlacedHint;
  session: ClientSession;
  /** Whether the file is in the session's pull request, so the hint can become a PR comment. */
  commentable: boolean;
  commentButton: (button: HTMLButtonElement) => void;
  onPointer: (inside: boolean) => void;
}): JSX.Element {
  const hint = () => props.placed.hint;
  const run = captureCommandRunnerFor(props.session, new Map());
  return (
    // biome-ignore lint/a11y/noStaticElementInteractions: hover tracking only; every action is a button.
    <div
      class={`weavie-hint-hover weavie-hint-${hint().severity}`}
      onMouseDown={(event) => event.preventDefault()}
      onMouseEnter={() => props.onPointer(true)}
      onMouseLeave={() => props.onPointer(false)}
    >
      <div class="weavie-hint-meta">
        <b class="ui-section-label">{SEVERITY_LABELS[hint().severity]}</b>
        <span class="weavie-hint-who">✦ {hint().agent}</span>
        <Show when={hint().category}>{(category) => <span>{category()}</span>}</Show>
        <Show when={props.placed.changed}>
          <span title="This line was edited since the hint was made.">Changed</span>
        </Show>
        <span class="weavie-hint-actions">
          <ItemPosition session={props.session} item={`hint:${hint().id}`} />
          <For
            each={ACTIONS.filter(
              ([id]) => id !== CommandIds.reviewHintsComment || props.commentable,
            )}
          >
            {([id, label, Icon]) => (
              <button
                type="button"
                class="ui-button"
                title={`${label}${keyHint(id)}`}
                aria-label={label}
                onClick={() => void run(id, undefined)}
              >
                <span class="ui-icon">
                  <Icon />
                </span>
                {label}
              </button>
            )}
          </For>
          <CommentButton
            name={COMMENT_HINT}
            command={CommandIds.reviewHintsReply}
            unavailable={commentUnavailable(props.session)}
            ref={props.commentButton}
            onClick={() => void run(CommandIds.reviewHintsReply, undefined)}
          />
          <button
            type="button"
            class="ui-icon-button"
            title={`Dismiss hint${keyHint(CommandIds.reviewHintsDismiss)}`}
            aria-label="Dismiss hint"
            onClick={() => void run(CommandIds.reviewHintsDismiss, undefined)}
          >
            <span class="ui-icon">
              <X />
            </span>
          </button>
        </span>
      </div>
      <div class="weavie-hint-title">
        <HintTitle text={hint().title} />
      </div>
      <Show when={hint().body !== ""}>
        <div class="weavie-hint-text">
          <AgentMarkdown
            attachable={false}
            cacheKey={hint()}
            content={hint().body}
            flavor="agent"
            renderMermaid={false}
            session={props.session}
          />
        </div>
      </Show>
    </div>
  );
}
