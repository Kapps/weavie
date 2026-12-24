import { type Accessor, createMemo, For, type JSX, Show } from "solid-js";
import type { AgentCallFrame, AgentCallPath as CallPath, ClientSession } from "../bridge";
import { MORE_LINES, MORE_LINES_LABEL, moreLinesTitle } from "../editor/more-lines";
import { highlightLines } from "../editor/preview/highlight";
import { notify } from "../notify/notify";
import { AgentPathLink } from "./AgentPaneLinks";
import { type FrameExcerpt, frameExcerpt, pickedFrame } from "./block-store";
import { findText } from "./walkthrough/walkthrough-page";
import "../editor/code-view.css";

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
 * A call path: its frames in the order the code runs. A press opens a frame to the lines the host read around it,
 * its own line lit and its token marked, under a link that opens the file there, and a press on the open frame closes
 * it. It draws one pin's path, and the pick is held under `pathKey`; a correction mounts another.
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
                onClick={() => setPicked(picked() === index() ? null : index())}
                onKeyDown={(event) => step(event, index())}
              >
                <span class="agent-call-number">{index() + 1}</span>
                <span class="ui-row-text">
                  <span class="agent-call-name">
                    <span class="agent-call-token">{frame.token}</span>
                    <Show when={frame.flag}>
                      {(flag) => <span class="ui-badge agent-call-flag">{flag()}</span>}
                    </Show>
                    <span class="ui-row-end ui-row-note">
                      {leaf(frame.path)}:{frame.line}
                    </span>
                  </span>
                  <span>{frame.text}</span>
                </span>
              </button>
              <Show when={picked() === index()}>
                <FrameCode
                  frame={frame}
                  frameKey={`${props.pathKey}/${index()}`}
                  session={props.session}
                />
              </Show>
            </li>
          )}
        </For>
      </ol>
    </section>
  );
}

// A virtualized row can mount many times with the same immutable excerpt.
const highlightedExcerpts = new WeakMap<FrameExcerpt, string[]>();

function excerptLines(excerpt: FrameExcerpt, path: string): string[] {
  let lines = highlightedExcerpts.get(excerpt);
  if (lines === undefined) {
    lines = highlightLines(dedent(excerpt.code), path);
    highlightedExcerpts.set(excerpt, lines);
  }
  return lines;
}

// The stored excerpts with a load in flight, by their accessor.
const loadingExcerpts = new WeakSet<Accessor<FrameExcerpt>>();

function FrameCode(props: {
  frame: AgentCallFrame;
  frameKey: string;
  session: ClientSession;
}): JSX.Element {
  const [excerpt, setExcerpt] = frameExcerpt(props.session, props.frameKey, {
    from: props.frame.from,
    code: props.frame.code,
    lineCount: props.frame.lines ?? null,
  });
  // A row per line, new with each excerpt, so every line is drawn again under its own number.
  const rows = createMemo(() =>
    excerptLines(excerpt(), props.frame.path).map((html, index) => ({
      html,
      number: excerpt().from + index,
    })),
  );
  const to = () => excerpt().from + rows().length - 1;
  // One load at a time for the excerpt, wherever it is mounted: it reads the lines shown and `above` and `below`
  // more from the file now, which must still hold the lines shown.
  const load = async (above: number, below: number): Promise<void> => {
    if (loadingExcerpts.has(excerpt)) return;
    loadingExcerpts.add(excerpt);
    try {
      await read(above, below);
    } finally {
      loadingExcerpts.delete(excerpt);
    }
  };
  const read = async (above: number, below: number): Promise<void> => {
    const { from, code } = excerpt();
    const last = to();
    const first = Math.max(1, from - above);
    const lines = await props.session
      .feature("agent")
      .request<{ text: string; lineCount: number }, unknown>("codeLines", {
        path: props.frame.path,
        from: first,
        to: last + below,
      });
    const held = lines.text.split("\n").slice(from - first, last - first + 1);
    if (held.join("\n") !== code)
      throw new Error(`${props.frame.path} has changed since this finding was pinned.`);
    setExcerpt({ from: first, code: lines.text, lineCount: lines.lineCount });
  };
  const more = (side: "above" | "below"): JSX.Element => (
    <button
      type="button"
      class="ui-row ui-row-compact code-band"
      title={moreLinesTitle(side)}
      onClick={() =>
        void (side === "above" ? load(MORE_LINES, 0) : load(0, MORE_LINES)).catch(
          (error: unknown) =>
            notify("error", error instanceof Error ? error.message : String(error)),
        )
      }
    >
      {MORE_LINES_LABEL}
    </button>
  );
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
      <Show when={excerpt().from > 1}>{more("above")}</Show>
      <pre class="hljs">
        <code>
          <For each={rows()}>
            {(row) => {
              const at = row.number === props.frame.line;
              return (
                <span class="agent-call-line" data-at={at ? "" : undefined}>
                  <span class="agent-call-line-number">{row.number}</span>
                  <span ref={(line) => draw(line, row.html, at)} />
                  {"\n"}
                </span>
              );
            }}
          </For>
        </code>
      </pre>
      <Show when={to() < (excerpt().lineCount ?? Number.POSITIVE_INFINITY)}>{more("below")}</Show>
    </div>
  );
}
