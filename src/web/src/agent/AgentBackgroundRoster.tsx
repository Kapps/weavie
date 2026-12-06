import {
  createEffect,
  createMemo,
  createSignal,
  For,
  type JSX,
  Match,
  on,
  onCleanup,
  Show,
  Switch,
} from "solid-js";
import { setContext } from "../commands/context";
import { liveKeyHint } from "../commands/keys-live";
import { registerCommand, runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { DisclosureIcon } from "./AgentDisclosure";
import { ScriptRow, TaskRow } from "./AgentRosterRows";
import { agentBackground, backgroundRunning } from "./agent-background-store";
import { agentScripts, scriptTabPath } from "./agent-scripts-store";
import { liveNow } from "./live-clock";
import type { AgentPaneModel } from "./pane-store";
import { rosterRows } from "./roster-rows";
import "./agent-subagents.css";

/** Session-wide background tasks and armed scripts. */
export function AgentBackgroundRoster(props: { model: AgentPaneModel }): JSX.Element {
  const [expanded, setExpanded] = createSignal(false);
  let toggle: HTMLButtonElement | undefined;
  const tasks = createMemo(
    () =>
      new Map(
        agentBackground(props.model.session)
          .filter((item) => item.kind !== "subagent")
          .map((item) => [`task:${item.id}`, item]),
      ),
  );
  const scripts = createMemo(
    () =>
      new Map(
        agentScripts(props.model.session).map((script) => [scriptTabPath(script.id), script]),
      ),
  );
  // An armed script waiting for its next tick is not running; only a run in progress is.
  const rows = createMemo(() =>
    rosterRows(
      [...tasks()].map(([key, item]) => ({
        key,
        running: backgroundRunning(item),
      })),
      [...scripts()].map(([key, script]) => ({
        key,
        running: script.state === "running",
      })),
    ),
  );
  // Keys, not items: every update replaces the items, and a row must keep its focus across one.
  const visible = createMemo(() => (expanded() ? rows().map((row) => row.key) : []));
  const count = () => rows().length;
  const running = () => rows().filter((row) => row.running).length;
  const now = liveNow(() => running() > 0);
  const title = () =>
    `Expand or Collapse Background Work${liveKeyHint(CommandIds.toggleBackgroundWork)}`;
  createEffect(
    on(props.model.generation, () => {
      setExpanded(false);
    }),
  );
  createEffect(() => setContext("agentBackgroundRosterAvailable", count() > 0));
  onCleanup(() => setContext("agentBackgroundRosterAvailable", false));
  onCleanup(
    registerCommand(CommandIds.toggleBackgroundWork, (_args, context) => {
      if (context.session !== props.model.session || count() === 0) return false;
      setExpanded((value) => !value);
      if (expanded()) toggle?.focus({ preventScroll: true });
      return true;
    }),
  );

  return (
    <Show when={count() > 0}>
      <section class="agent-subagents" data-agent-background-work="" aria-label="Background Work">
        <button
          ref={toggle}
          type="button"
          class="ui-row agent-subagents-toggle"
          aria-expanded={expanded()}
          aria-label={`${expanded() ? "Collapse" : "Expand"} Background Work`}
          title={title()}
          onClick={() => void runCommandWithFeedback(CommandIds.toggleBackgroundWork)}
        >
          <DisclosureIcon />
          <span>Background Work</span>
          <span>{count()}</span>
          <Show when={running() > 0}>
            <span class="ui-icon">
              <span class="agent-working-spinner" aria-hidden="true" />
            </span>
            <span>{running()} running</span>
          </Show>
        </button>
        <Show when={visible().length > 0}>
          <div class="agent-subagents-list">
            <For each={visible()}>
              {(key) => (
                <Switch>
                  <Match when={tasks().get(key)}>
                    {(item) => <TaskRow item={item()} now={now()} />}
                  </Match>
                  <Match when={scripts().get(key)}>
                    {(script) => <ScriptRow script={script()} />}
                  </Match>
                </Switch>
              )}
            </For>
          </div>
        </Show>
      </section>
    </Show>
  );
}
