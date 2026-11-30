import { createMemo, For, type JSX, Show } from "solid-js";
import type { AgentCallFrame, AgentCallPath as CallPath, ClientSession } from "../bridge";
import { highlightLines } from "../editor/preview/highlight";
import { AgentPathLink } from "./AgentPaneLinks";
import { pickedFrame } from "./block-store";
import { findText } from "./walkthrough/walkthrough-page";

const leaf = (path: string): string => path.slice(path.lastIndexOf("/") + 1);

// The lines without the indentation they all share, so nested code starts at the left edge.
function dedent(code: string): string {
  const lines = code.split("\n");
  const shared = Math.min(
    ...lines.filter((line) => line.trim() !== "").map((line) => line.search(/\S/)),
  );
  return lines.map((line) => line.slice(shared)).join("\n");
}

/**
 * A call path: its frames in the order the code runs. The picked frame opens to the lines the host read around it,
 * its own line lit and its token marked, under a link that opens the file there. It draws one pin's path, and the
 * pick is held under `pathKey`; a correction mounts another.
 */
export function AgentCallPath(props: {
  path: CallPath;
  pathKey: string;
  session: ClientSession;
}): JSX.Element {
  // The frame the finding turns on starts picked, when the path names one.
  const flagged = props.path.frames.findIndex((frame) => frame.flag != null);
  const [picked, setPicked] = pickedFrame(props.session, props.pathKey, Math.max(flagged, 0));
  let list: HTMLOListElement | undefined;
  const step = (event: KeyboardEvent, index: number): void => {
    const next = index + (event.key === "ArrowDown" ? 1 : event.key === "ArrowUp" ? -1 : 0);
    if (next === index || next < 0 || next >= props.path.frames.length) return;
    event.preventDefault();
    setPicked(next);
    list?.querySelectorAll<HTMLElement>(".agent-call-frame-head")[next]?.focus();
  };
  return (
    <section class="agent-call-path">
      <Show when={props.path.title}>
        {(title) => <div class="agent-call-title">{title()}</div>}
      </Show>
      <ol class="agent-call-frames" ref={list}>
        <For each={props.path.frames}>
          {(frame, index) => (
            <li class="agent-call-frame" data-picked={picked() === index() ? "" : undefined}>
              <button
                type="button"
                class="ui-row ui-row-stack agent-call-frame-head"
                aria-expanded={picked() === index()}
                onClick={() => setPicked(index())}
                onKeyDown={(event) => step(event, index())}
              >
                <span class="agent-call-number">{index() + 1}</span>
                <span class="ui-row-text">
                  <span class="agent-call-name">
                    <span class="agent-call-token">{frame.token}</span>
                    <Show when={frame.flag}>
                      {(flag) => <span class="agent-call-flag">{flag()}</span>}
                    </Show>
                    <span class="ui-row-end ui-row-note">
                      {leaf(frame.path)}:{frame.line}
                    </span>
                  </span>
                  <span>{frame.text}</span>
                </span>
              </button>
              <Show when={picked() === index()}>
                <FrameCode frame={frame} session={props.session} />
              </Show>
            </li>
          )}
        </For>
      </ol>
    </section>
  );
}

// A virtualized row can mount many times with the same immutable excerpt.
const highlightedFrames = new WeakMap<AgentCallFrame, string[]>();

function frameLines(frame: AgentCallFrame): string[] {
  let lines = highlightedFrames.get(frame);
  if (lines === undefined) {
    lines = highlightLines(dedent(frame.code), frame.path);
    highlightedFrames.set(frame, lines);
  }
  return lines;
}

function FrameCode(props: { frame: AgentCallFrame; session: ClientSession }): JSX.Element {
  const lines = createMemo(() => frameLines(props.frame));
  const draw = (line: HTMLElement, html: string, at: boolean): void => {
    line.innerHTML = html;
    const token = at ? findText(line, props.frame.token) : null;
    if (token === null) return;
    const mark = document.createElement("mark");
    mark.append(token.extractContents());
    token.insertNode(mark);
  };
  return (
    <div class="agent-call-code">
      <div class="agent-call-file">
        <AgentPathLink
          session={props.session}
          path={props.frame.path}
          line={props.frame.line}
          text={`${props.frame.path}:${props.frame.line}`}
        />
      </div>
      <pre class="hljs">
        <code>
          <For each={lines()}>
            {(html, index) => {
              const number = props.frame.from + index();
              const at = number === props.frame.line;
              return (
                <span class="agent-call-line" data-at={at ? "" : undefined}>
                  <span class="agent-call-line-number">{number}</span>
                  <span ref={(line) => draw(line, html, at)} />
                  {"\n"}
                </span>
              );
            }}
          </For>
        </code>
      </pre>
    </div>
  );
}
