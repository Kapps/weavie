import { createEffect, createMemo, createSignal, For, Index, type JSX, on, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import type { ScriptDetail } from "../messaging/protocol-types";
import { WorkEntry, WorkFact, WorkTabFrame } from "./AgentWorkTab";
import { agentScript, scriptDetail, scriptIdOf } from "./agent-scripts-store";
import { liveNow } from "./live-clock";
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
      () => item()?.revision,
      (revision) => {
        if (revision === undefined) return;
        // Only the newest revision's answer lands.
        const current = () => revision === item()?.revision;
        scriptDetail(props.session, scriptIdOf(props.path)).then(
          (next) => {
            if (!current()) return;
            setDetail(next);
            setError(null);
          },
          (failure: unknown) => current() && setError(String(failure)),
        );
      },
    ),
  );
  const now = liveNow(() => item()?.state === "running");
  const runs = createMemo(() => (detail() === null ? [] : scriptRunViews(detail()!, now())));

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
          <dl class="agent-task-facts">
            <WorkFact term="Description" value={script().description} />
            <WorkFact
              term="Library"
              value={
                detail()?.library && `${detail()!.library!.entry} (${detail()!.library!.scope})`
              }
            />
            <WorkFact term="Last run" value={time(script().lastRunAtMs)} />
            <WorkFact term="Next run" value={time(script().nextRunAtMs)} />
            <WorkFact term="Time limit" value={`${script().timeLimitSeconds}s`} />
            <WorkFact term="Error" value={script().failure ?? error()} />
          </dl>
          <Show when={detail()}>
            {(loaded) => (
              <>
                <section class="agent-task-tool">
                  <div class="agent-entry-label">
                    {loaded().library === null ? "Script" : "Run"}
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
                <div class="agent-task-tool agent-entry-label">
                  Keeps the last {loaded().keptRuns} runs
                </div>
                <Index each={runs()}>
                  {(run) => (
                    <section class="agent-task-tool" data-script-run={run().outcome}>
                      <div class="agent-entry-label">{run().summary}</div>
                      <dl class="agent-task-facts">
                        <WorkFact term="Output" value={run().truncated} />
                        <For each={run().calls}>
                          {(call) => <WorkFact term={call.tool} value={call.text} />}
                        </For>
                        <For each={run().wakes}>
                          {(wake) => <WorkFact term="Wake" value={wake} />}
                        </For>
                      </dl>
                      <Show when={run().output !== ""}>
                        <pre>{run().output}</pre>
                      </Show>
                    </section>
                  )}
                </Index>
              </>
            )}
          </Show>
        </WorkEntry>
      )}
    </WorkTabFrame>
  );
}
