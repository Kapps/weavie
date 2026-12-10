import { BookOpen, FolderTree, ListOrdered } from "lucide-solid";
import { createEffect, createSignal, For, type JSX, onCleanup, Show } from "solid-js";
import { keyHint } from "../../commands/key-hint";
import { runCommandWithFeedback } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import type { ReviewOrder } from "./review-chapters";
import type { ReviewOverview } from "./review-store";

const POSITIONS: readonly {
  order: ReviewOrder;
  title: string;
  command: string;
  icon: () => JSX.Element;
}[] = [
  {
    order: "files",
    title: "Show Files by Path",
    command: CommandIds.reviewShowFiles,
    icon: () => <FolderTree />,
  },
  {
    order: "chapters",
    title: "Show Chapters",
    command: CommandIds.reviewShowChapters,
    icon: () => <ListOrdered />,
  },
  {
    order: "chapter",
    title: "Show One Chapter",
    command: CommandIds.reviewShowChapter,
    icon: () => <BookOpen />,
  },
];

const elapsed = (ms: number): string => {
  const seconds = Math.max(0, Math.floor(ms / 1000));
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, "0")}`;
};

/** The review's order, and what its chapter plan is doing. See docs/specs/review-chapters.md. */
export function ReviewOrderSwitch(props: { overview: () => ReviewOverview }): JSX.Element {
  const plan = () => props.overview().plan;
  const making = () => plan().run === "making";
  const [now, setNow] = createSignal(Date.now());
  createEffect(() => {
    if (!making()) return;
    setNow(Date.now());
    const timer = setInterval(() => setNow(Date.now()), 1000);
    onCleanup(() => clearInterval(timer));
  });
  return (
    <span class="review-order">
      {/* Icon segments, as the tab strip's review switch: the header has no room for three labels. */}
      <fieldset
        class="review-order-switch editor-review-action editor-review-switch"
        aria-label="Review order"
      >
        <For each={POSITIONS}>
          {(position) => (
            <button
              type="button"
              class="editor-review-segment ui-button"
              classList={{ ready: plan().ready && position.order !== "files" }}
              aria-label={position.title}
              aria-pressed={props.overview().order === position.order}
              aria-busy={making() && plan().asked === position.order}
              title={`${position.title}${keyHint(position.command)}`}
              onClick={() => void runCommandWithFeedback(position.command)}
            >
              <span class="ui-icon">
                <Show when={making() && plan().asked === position.order} fallback={position.icon()}>
                  <span class="ui-spinner" aria-hidden="true" />
                </Show>
              </span>
            </button>
          )}
        </For>
      </fieldset>
      <Show when={making()}>
        <span class="review-order-status">
          Making chapters · {elapsed(now() - plan().startedAtMs)}
        </span>
        <button
          type="button"
          class="ui-button"
          title={`Stop Making Chapters${keyHint(CommandIds.reviewStopChapters)}`}
          onClick={() => void runCommandWithFeedback(CommandIds.reviewStopChapters)}
        >
          Stop
        </button>
      </Show>
      <Show when={!making() && plan().ready}>
        <span class="review-order-status">Chapters ready</span>
      </Show>
      <Show when={!making() && plan().failure !== ""}>
        <span class="review-order-status failure" title={plan().failure}>
          {plan().failure}
        </span>
      </Show>
    </span>
  );
}
