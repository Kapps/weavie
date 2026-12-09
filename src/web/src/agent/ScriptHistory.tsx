import { createMemo, For, type JSX, Show } from "solid-js";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import type { ScriptDetail } from "../messaging/protocol-types";
import type { ScriptRunView } from "./script-format";
import "./script-history.css";

export function ScriptLink(props: {
  label: string;
  children: JSX.Element;
  open(button: HTMLButtonElement): void;
  focusOnMount?: boolean;
}): JSX.Element {
  return (
    <button
      ref={(button) => {
        if (props.focusOnMount) queueMicrotask(() => button.focus());
      }}
      type="button"
      class="ui-button script-history-link"
      aria-label={props.label}
      title={props.label + liveKeyHint(CommandIds.openScript)}
      onClick={(event) => props.open(event.currentTarget)}
    >
      {props.children}
    </button>
  );
}

export const runTime = (ms: number): string =>
  `${new Date(ms).toISOString().slice(0, 19).replace("T", " ")} UTC`;

export function ScriptHistory(props: {
  detail: ScriptDetail;
  runs: ScriptRunView[];
  open(capture: string, button: HTMLButtonElement): void;
}): JSX.Element {
  const source = () => props.detail.source;
  const filename = () => source()?.path.split("/").at(-1);
  const starts = createMemo(() => props.runs.map((r) => r.record.startedAtMs));
  return (
    <section class="agent-task-tool">
      <div class="script-section-head">
        <h3 class="ui-section-label">Run history</h3>
        <small>Latest {props.detail.keptRuns} runs</small>
      </div>
      <div class="script-history-scroll">
        <table class="script-history">
          <thead>
            <tr>
              <th>Started</th>
              <th>Exit code</th>
              <th>Wakes</th>
              <th>Output</th>
              <Show when={source()}>
                <th>Saved source</th>
              </Show>
            </tr>
          </thead>
          <tbody>
            <For each={starts()}>
              {(started, index) => {
                const run = () => props.runs[index()]!;
                const capture = () => run().record.source;
                const iso = new Date(started).toISOString();
                const open = (button: HTMLButtonElement) => props.open(iso, button);
                return (
                  <tr data-script-run={run().outcome}>
                    <td>
                      <ScriptLink label={`Open run at ${runTime(started)}`} open={open}>
                        <time datetime={iso}>{runTime(started)}</time>
                      </ScriptLink>
                    </td>
                    <td>{run().record.exitCode ?? run().outcome}</td>
                    <td>{run().wakes.length}</td>
                    <td>
                      <pre>{run().output}</pre>
                      <Show when={run().truncated}>
                        <small>{run().truncated}</small>
                      </Show>
                    </td>
                    <Show when={source()}>
                      {(entry) => (
                        <td>
                          <Show
                            when={capture()?.version}
                            fallback={
                              <span>
                                Source unavailable{capture()?.error && `: ${capture()!.error}`}
                              </span>
                            }
                          >
                            <ScriptLink
                              label={`Open ${entry().path} for ${runTime(started)}`}
                              open={open}
                            >
                              {filename()}
                            </ScriptLink>
                            <Show when={entry().armed.version}>
                              <small>
                                {entry().armed.version === capture()?.version
                                  ? "Same as armed"
                                  : "Changed since armed"}
                              </small>
                            </Show>
                          </Show>
                        </td>
                      )}
                    </Show>
                  </tr>
                );
              }}
            </For>
          </tbody>
        </table>
      </div>
    </section>
  );
}
