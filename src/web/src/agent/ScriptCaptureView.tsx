import { createMemo, createResource, For, type JSX, Match, Show, Switch } from "solid-js";
import type { ClientSession } from "../bridge";
import { highlightLines } from "../editor/preview/highlight";
import type { ScriptCapture, ScriptDetail } from "../messaging/protocol-types";
import { runTime, ScriptLink } from "./ScriptHistory";
import type { ScriptRunView } from "./script-format";

export function ScriptCaptureView(props: {
  session: ClientSession;
  detail: ScriptDetail;
  capture: string;
  runs: ScriptRunView[];
  back(): void;
}): JSX.Element {
  const armed = () => props.capture === "armed";
  const run = createMemo(() =>
    props.runs.find((r) => r.record.startedAtMs === Date.parse(props.capture)),
  );
  const source = () => (armed() ? props.detail.source?.armed : run()?.record.source);
  return (
    <section class="agent-task-tool">
      <ScriptLink label="Back to script" open={props.back} focusOnMount>
        Back to script
      </ScriptLink>
      <div class="script-section-head">
        <h3 class="ui-section-label">
          {armed() ? "Source at arm time" : `Run at ${runTime(Date.parse(props.capture))}`}
        </h3>
        <Show when={!armed() && props.detail.source}>Captured at run start</Show>
      </div>
      <Show when={armed() || run()} fallback={<p>This run is no longer retained.</p>}>
        <Show when={props.detail.source}>
          {(entry) => (
            <CapturedText
              session={props.session}
              id={props.detail.id}
              path={entry().path}
              capture={source()}
            />
          )}
        </Show>
        <Show when={run()}>
          {(r) => (
            <section class="agent-task-tool">
              <h3 class="ui-section-label">Run details</h3>
              <table class="script-history script-run-facts">
                <tbody>
                  <tr>
                    <th>Output</th>
                    <td>
                      <pre>{r().output}</pre>
                      {r().truncated}
                    </td>
                  </tr>
                  <tr>
                    <th>Exit code</th>
                    <td>{r().record.exitCode ?? r().outcome}</td>
                  </tr>
                  <tr>
                    <th>Result</th>
                    <td>{r().outcome}</td>
                  </tr>
                  <tr>
                    <th>Duration</th>
                    <td>{r().duration}</td>
                  </tr>
                  <Show when={r().usage}>
                    {(usage) => (
                      <tr>
                        <th>Usage</th>
                        <td>{usage()}</td>
                      </tr>
                    )}
                  </Show>
                  <For each={r().calls}>
                    {(call) => (
                      <tr>
                        <th>{call.tool}</th>
                        <td>{call.text}</td>
                      </tr>
                    )}
                  </For>
                  <For each={r().wakes}>
                    {(wake) => (
                      <tr>
                        <th>Wake message</th>
                        <td>{wake}</td>
                      </tr>
                    )}
                  </For>
                </tbody>
              </table>
            </section>
          )}
        </Show>
      </Show>
    </section>
  );
}

function CapturedText(props: {
  session: ClientSession;
  id: string;
  path: string;
  capture: ScriptCapture | null | undefined;
}): JSX.Element {
  const [source] = createResource(
    () => props.capture?.version,
    (version) =>
      props.session
        .feature("scripts")
        .request<{ text: string }, { id: string; version: string }>("source", {
          id: props.id,
          version,
        }),
  );
  const lines = createMemo(() =>
    source.state === "ready" ? highlightLines(source()!.text, props.path) : [],
  );
  return (
    <section class="script-source">
      <div class="script-section-head">
        <span>{props.path}</span>
        <small>Read-only</small>
      </div>
      <Switch>
        <Match when={!props.capture?.version}>
          Source unavailable: {props.capture?.error ?? "No capture was saved."}
        </Match>
        <Match when={source.error}>Source unavailable: {String(source.error)}</Match>
        <Match when={source.loading}>Loading source…</Match>
        <Match when={source.state === "ready"}>
          <pre data-script-source-text class="hljs">
            <For each={lines()}>
              {(line, i) => (
                <>
                  <span class="script-code-line" data-line={i() + 1} innerHTML={line} />
                  {i() < lines().length - 1 && "\n"}
                </>
              )}
            </For>
          </pre>
        </Match>
      </Switch>
    </section>
  );
}
