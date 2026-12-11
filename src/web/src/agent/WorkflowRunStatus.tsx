import { For, type JSX, Show } from "solid-js";
import type { ClientSession, SessionRunBlock, SessionRunProgress } from "../bridge";
import { sessionInfo } from "../chrome/session-store";
import { sessionTooltip, statusDot } from "../chrome/session-summary";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";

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

/**
 * The stage the run stands at, as the bar names it beside its blocks; `asking` is the run waiting on the user, which a
 * question inside a task list leaves its block working for.
 */
function label(progress: SessionRunProgress, asking: boolean): string {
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
  return at.state === "needsYou" || asking ? `${name} · needs you` : name;
}

// A block reached on the rail shows its stage's row when clicked, where the pane has a rail to show it on.
function Cell(props: {
  run: string;
  visit: number;
  state: string;
  title: string;
  interactive: boolean;
}): JSX.Element {
  return (
    <Show
      when={props.interactive && props.visit > 0}
      fallback={<span class="pane-run-block" data-state={props.state} title={props.title} />}
    >
      <button
        type="button"
        class="pane-run-block"
        data-state={props.state}
        title={props.title}
        aria-label={props.title}
        onClick={(event) => {
          event.stopPropagation();
          void runCommandWithFeedback(CommandIds.revealWorkflowStage, {
            visit: `${props.run}/${props.visit}`,
          });
        }}
      />
    </Show>
  );
}

function Block(props: { run: string; block: SessionRunBlock; interactive: boolean }): JSX.Element {
  return (
    <Show
      when={props.block.tasks.length > 0}
      fallback={
        <Cell
          run={props.run}
          visit={props.block.visit}
          state={props.block.state}
          title={blockTitle(props.block.stage, props.block.outcome, props.block.state)}
          interactive={props.interactive}
        />
      }
    >
      <span class="pane-run-tasks">
        <For each={props.block.tasks}>
          {(task) => (
            <Cell
              run={props.run}
              visit={task.visit}
              state={task.state}
              title={blockTitle(
                `${props.block.stage} ${task.task} · ${task.item}`,
                task.outcome,
                task.state,
              )}
              interactive={props.interactive}
            />
          )}
        </For>
      </span>
    </Show>
  );
}

/** A pane header's bar for the workflow run `session` owns, kept once it ends until another starts; nothing with none. */
export function WorkflowRunStatus(props: {
  session: ClientSession | null;
  /** Whether a block shows its stage's row when clicked; only a pane with a rail has one. */
  interactive: boolean;
}): JSX.Element {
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
              <span class="ui-icon">
                <span class={`session-status status-${statusDot(session())}`} />
              </span>
              <span class="pane-run-blocks">
                <For each={progress().blocks}>
                  {(block) => (
                    <Block run={progress().run} block={block} interactive={props.interactive} />
                  )}
                </For>
              </span>
              <span class="pane-run-label">
                {label(progress(), session().run?.state === "needsAnswer")}
              </span>
            </span>
          )}
        </Show>
      )}
    </Show>
  );
}
