import { For, type JSX, Show } from "solid-js";
import type { ClientSession, SessionRunBlock, SessionRunProgress } from "../bridge";
import { sessionInfo } from "../chrome/session-store";
import { sessionTooltip, statusDot } from "../chrome/session-summary";

const standing: Record<string, string> = {
  todo: "not started",
  current: "working",
  done: "done",
  skipped: "skipped",
  needsYou: "needs you",
  failed: "paused",
};

/** A block's tooltip: its stage, or its task, and what it came to or where it stands. */
const blockTitle = (name: string, outcome: string, state: string): string =>
  `${name} · ${outcome.length > 0 ? outcome : (standing[state] ?? state)}`;

/** The stage the run stands at, as the bar names it beside its blocks. */
function label(progress: SessionRunProgress): string {
  if (progress.ended === "done") return "done";
  if (progress.ended === "cancelled") return "stopped";
  const at = progress.blocks.find(
    (block) => block.state === "current" || block.state === "needsYou" || block.state === "failed",
  );
  if (at === undefined)
    return progress.blocks.findLast((block) => block.state === "done")?.stage ?? "";
  const task = at.tasks.findIndex((entry) => entry.state !== "done");
  const name =
    at.tasks.length > 0 && task >= 0 ? `${at.stage} ${task + 1}/${at.tasks.length}` : at.stage;
  return at.state === "needsYou" ? `${name} · needs you` : name;
}

function Block(props: { block: SessionRunBlock }): JSX.Element {
  return (
    <Show
      when={props.block.tasks.length > 0}
      fallback={
        <span
          class="pane-run-block"
          data-state={props.block.state}
          title={blockTitle(props.block.stage, props.block.outcome, props.block.state)}
        />
      }
    >
      <span class="pane-run-tasks">
        <For each={props.block.tasks}>
          {(task) => (
            <span
              class="pane-run-block"
              data-state={task.state}
              title={blockTitle(
                `${props.block.stage} ${task.task} · ${task.item}`,
                task.outcome,
                task.state,
              )}
            />
          )}
        </For>
      </span>
    </Show>
  );
}

/** A pane header's bar for the workflow run `session` owns, kept once it ends until another starts; nothing with none. */
export function WorkflowRunStatus(props: { session: ClientSession | null }): JSX.Element {
  return (
    <Show when={sessionInfo(props.session)}>
      {(session) => (
        <Show when={session().runProgress}>
          {(progress) => (
            <span
              class="pane-run"
              title={sessionTooltip(session())}
              data-run-state={session().run?.state ?? progress().ended}
            >
              <span class={`session-status status-${statusDot(session())}`} />
              <span class="pane-run-blocks">
                <For each={progress().blocks}>{(block) => <Block block={block} />}</For>
              </span>
              <span class="pane-run-label">{label(progress())}</span>
            </span>
          )}
        </Show>
      )}
    </Show>
  );
}
