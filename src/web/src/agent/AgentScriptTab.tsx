import {
  createEffect,
  createMemo,
  createSignal,
  For,
  type JSX,
  on,
  onCleanup,
  Show,
} from "solid-js";
import type { ClientSession } from "../bridge";
import { runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { ScriptDetail } from "../messaging/protocol-types";
import { WorkEntry, WorkFact, WorkTabFrame } from "./AgentWorkTab";
import { agentScript, scriptDetail, scriptIdOf, scriptSelection } from "./agent-scripts-store";
import { liveNow } from "./live-clock";
import { ScriptCaptureView } from "./ScriptCaptureView";
import { ScriptHistory, ScriptLink } from "./ScriptHistory";
import { scheduleText, scriptRunViews } from "./script-format";

const time = (ms: number | null): string | null =>
  ms === null ? null : new Date(ms).toLocaleString();

/** One armed script as an editor tab: its description, text and kept runs, asked for again on each revision. */
export default function AgentScriptTab(props: {
  session: ClientSession;
  path: string;
  bind(element: HTMLElement): () => void;
  /** Opens a file of this session in the editor. */
  openFile(path: string): void;
}): JSX.Element {
  const item = createMemo(() => agentScript(props.session, scriptIdOf(props.path)));
  const [detail, setDetail] = createSignal<ScriptDetail | null>(null);
  const [error, setError] = createSignal<string | null>(null);
  createEffect(
    on(
      [() => props.session, () => scriptIdOf(props.path), () => item()?.revision],
      ([session, id, revision], previous) => {
        if (session !== previous?.[0] || id !== previous?.[1]) {
          setDetail(null);
          setError(null);
        }
        if (revision === undefined) return;
        let current = true;
        onCleanup(() => {
          current = false;
        });
        scriptDetail(session, id).then(
          (next) => {
            if (!current) return;
            setDetail(next);
            setError(null);
          },
          (failure: unknown) => current && setError(String(failure)),
        );
      },
    ),
  );
  const now = liveNow(() => item()?.state === "running");
  const runs = createMemo(() => (detail() === null ? [] : scriptRunViews(detail()!, now())));

  const capture = () => {
    const selected = scriptSelection.get(props.session);
    return selected?.id === scriptIdOf(props.path) ? selected.capture : undefined;
  };
  const open = (target?: string) =>
    void runCommandInSessionWithFeedback(props.session, CommandIds.openScript, {
      id: scriptIdOf(props.path),
      capture: target,
    });

  return (
    <WorkTabFrame item={item()} gone="This script is no longer listed." bind={props.bind}>
      {(script) => (
        <WorkEntry
          label={`Script · ${scheduleText(script().everySeconds)}`}
          running={script().state === "running"}
          failed={script().state === "failed"}
          status={script().state}
          data-agent-script={script().id}
          data-state={script().state}
        >
          <div class="agent-entry-summary">{script().name}</div>
          <Show when={error()}>{(message) => <p role="alert">{message()}</p>}</Show>
          <Show
            when={capture()}
            fallback={
              <>
                <dl class="agent-task-facts">
                  <WorkFact term="Description" value={script().description} />
                  <WorkFact
                    term="Library"
                    value={
                      detail()?.library &&
                      `${detail()!.library!.entry} (${detail()!.library!.scope})`
                    }
                  />
                  <WorkFact term="Last run" value={time(script().lastRunAtMs)} />
                  <WorkFact term="Next run" value={time(script().nextRunAtMs)} />
                  <WorkFact term="Time limit" value={`${script().timeLimitSeconds}s`} />
                  <WorkFact term="Error" value={script().failure} />
                </dl>
                <Show when={detail()}>
                  {(loaded) => (
                    <>
                      <Show when={loaded().source}>
                        {(source) => (
                          <dl class="agent-task-facts">
                            <dt>Source at arm time</dt>
                            <dd>
                              <Show
                                when={source().armed.version}
                                fallback={`Source unavailable: ${source().armed.error}`}
                              >
                                <ScriptLink
                                  label={`Open ${source().path} at arm time`}
                                  open={() => open("armed")}
                                >
                                  {source().path}
                                </ScriptLink>
                              </Show>
                            </dd>
                          </dl>
                        )}
                      </Show>
                      <section class="agent-task-tool">
                        <div class="agent-entry-label">
                          {loaded().source
                            ? "Launcher"
                            : loaded().library === null
                              ? "Script"
                              : "Run"}
                        </div>
                        <pre data-script-text>{loaded().script}</pre>
                      </section>
                      <Show when={loaded().library}>
                        {(source) => (
                          <>
                            <Show when={source().parameters.length > 0}>
                              <section class="agent-task-tool">
                                <div class="agent-entry-label">Parameters</div>
                                <dl class="agent-task-facts">
                                  <For each={source().parameters}>
                                    {(parameter) => (
                                      <WorkFact term={parameter.name} value={parameter.value} />
                                    )}
                                  </For>
                                </dl>
                              </section>
                            </Show>
                            <section class="agent-task-tool" data-script-library={source().entry}>
                              <div class="agent-entry-label">Files</div>
                              <For each={source().files}>
                                {(file) => (
                                  <button
                                    type="button"
                                    class="ui-row ui-row-content agent-script-file"
                                    data-script-file={file.name}
                                    title={file.path}
                                    onClick={() => props.openFile(file.path)}
                                  >
                                    <span class="ui-row-name">{file.name}</span>
                                  </button>
                                )}
                              </For>
                            </section>
                          </>
                        )}
                      </Show>
                      <ScriptHistory detail={loaded()} runs={runs()} open={open} />
                    </>
                  )}
                </Show>
              </>
            }
          >
            {(selected) => (
              <Show when={detail()}>
                {(loaded) => (
                  <ScriptCaptureView
                    session={props.session}
                    detail={loaded()}
                    capture={selected()}
                    runs={runs()}
                    back={() => open()}
                  />
                )}
              </Show>
            )}
          </Show>
        </WorkEntry>
      )}
    </WorkTabFrame>
  );
}
