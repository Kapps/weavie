import { createMemo, type JSX, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import { ActivityStepOutput } from "./AgentActivityDetails";
import { AgentPathLink } from "./AgentPaneLinks";
import { WorkEntry, WorkFact, WorkTabFrame } from "./AgentWorkTab";
import { backgroundItem, backgroundRunning } from "./agent-background-store";
import { backgroundStatus } from "./background-format";
import { liveNow } from "./live-clock";
import { agentPaneModel } from "./pane-store";

/** One background task as an editor tab: its state, timing, usage, activity, and result, following it live. */
export default function AgentTaskTab(props: {
  session: ClientSession;
  path: string;
  bind(element: HTMLElement): () => void;
}): JSX.Element {
  const item = createMemo(() => backgroundItem(props.session, props.path));
  const step = createMemo(() => {
    const id = item()?.transcriptItemId;
    return id == null ? undefined : agentPaneModel(props.session)?.activityStep(id);
  });
  const now = liveNow(() => item() !== undefined && backgroundRunning(item()!));

  return (
    <WorkTabFrame item={item()} gone="This task is no longer listed." bind={props.bind}>
      {(task) => (
        <WorkEntry
          label={`Task · ${task().type}`}
          running={backgroundRunning(task())}
          failed={task().state === "failed"}
          status={backgroundStatus(
            task().state,
            task().startedAtMs,
            task().endedAtMs,
            now(),
            task().usage,
          )}
          data-agent-task={task().id}
          data-state={task().state}
        >
          <div class="agent-entry-summary">{task().name}</div>
          <dl class="agent-task-facts">
            <WorkFact term="Started" value={new Date(task().startedAtMs).toLocaleString()} />
            <WorkFact term="Detail" value={task().detail} />
            <WorkFact term="Last activity" value={task().lastActivity} />
            <Show when={task().summary}>
              {(summary) => (
                <>
                  <dt>{task().state === "failed" ? "Error" : "Result"}</dt>
                  <dd data-task-summary>{summary()}</dd>
                </>
              )}
            </Show>
            <Show when={task().outputPath}>
              {(path) => (
                <>
                  <dt>Output file</dt>
                  <dd>
                    <AgentPathLink
                      session={props.session}
                      path={path()}
                      line={undefined}
                      text={path()}
                    />
                  </dd>
                </>
              )}
            </Show>
          </dl>
          <Show when={step()}>
            {(tool) => (
              <section class="agent-task-tool" data-task-tool>
                <div class="agent-entry-label">
                  Tool call · {tool().label} · {tool().status ?? "done"}
                </div>
                <ActivityStepOutput session={props.session} step={tool()} />
              </section>
            )}
          </Show>
        </WorkEntry>
      )}
    </WorkTabFrame>
  );
}
