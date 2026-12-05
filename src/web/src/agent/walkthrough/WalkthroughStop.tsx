import { createSignal, For, type JSX, onCleanup, onMount, Show } from "solid-js";
import type {
  ClientSession,
  WalkthroughStop as Stop,
  WalkthroughCode,
  WalkthroughFile,
} from "../../bridge";
import { samePath } from "../../editor/fs-path";
import { AgentMarkdown } from "../AgentMarkdown";
import { AgentPathLink } from "../AgentPaneLinks";
import type { SelectionActions } from "../selection-actions";
import {
  type BlockModel,
  type BuiltBlock,
  type MoreLines,
  prepareWalkthroughCode,
  type QuestionCard,
} from "./walkthrough-code";
import { codePlace } from "./walkthrough-questions";

const EFFECTS = { changed: "changed", affected: "plays out differently", added: "new" } as const;

/** What an update did to a stop, as a tag at a row's end; nothing for a stop no update touched. */
function EffectTag(props: { effect: Stop["effect"] }): JSX.Element {
  return (
    <Show when={props.effect}>
      {(effect) => (
        <span class={`walkthrough-tag ui-row-end is-${effect()}`}>{EFFECTS[effect()]}</span>
      )}
    </Show>
  );
}

/** A stop in a list of stops: its number, title and what an update did to it. */
export function StopRow(props: {
  stop: Stop;
  index: number;
  title: string | undefined;
  onClick: () => void;
}): JSX.Element {
  return (
    <button
      type="button"
      class="ui-row walkthrough-stop-row"
      title={props.title}
      onClick={props.onClick}
    >
      <span class="walkthrough-number">{props.index + 1}</span>
      <span class="ui-row-name">{props.stop.title}</span>
      <EffectTag effect={props.stop.effect ?? null} />
    </button>
  );
}

/** Markdown the reader can select and ask about: `place` names it, and its questions follow it. */
export function Prose(props: {
  session: ClientSession;
  place: string;
  content: string;
  after: JSX.Element;
}): JSX.Element {
  // One key for the prose's life; the render cache compares content itself.
  const key = {};
  return (
    <>
      <div class="walkthrough-prose" data-place={props.place}>
        <AgentMarkdown
          attachable={false}
          cacheKey={key}
          content={props.content}
          flavor="agent"
          renderMermaid={true}
          session={props.session}
        />
      </div>
      {props.after}
    </>
  );
}

export interface StopContext {
  session: ClientSession;
  /** The worktree the cited paths are relative to. */
  root: string;
  files: readonly WalkthroughFile[];
  source: (hash: string) => Promise<string>;
  open: (code: WalkthroughCode, copy: string, asCopy: boolean) => Promise<BlockModel>;
  /** The questions asked at `place`, as cards. */
  questionsAt: (place: string) => JSX.Element;
  /** The question cards for code block `index` of stop `stopId`, by the copy's line. */
  codeQuestions: (stopId: string, index: number) => QuestionCard[];
  openFolds: () => ReadonlySet<string>;
  toggleFold: (key: string) => void;
  /** The lines loaded around code block `key`. */
  more: (key: string) => MoreLines;
  showMore: (key: string, side: keyof MoreLines) => void;
  revealed: (stopId: string) => boolean;
  reveal: (stopId: string) => void;
  actions: Pick<SelectionActions, "clear" | "moved">;
  onCodeSelect: (
    place: string,
    text: string,
    quote: string,
    point: { x: number; y: number },
  ) => void;
}

/** One stop: its heading, lead, code, the example after it, why, and a prediction. */
export function WalkthroughStop(props: {
  stop: Stop;
  index: number;
  count: number;
  context: StopContext;
}): JSX.Element {
  const place = (part: string) => `${props.stop.id}/${part}`;
  const prose = (part: string, content: string) => (
    <Prose
      session={props.context.session}
      place={place(part)}
      content={content}
      after={props.context.questionsAt(place(part))}
    />
  );
  return (
    <section class="walkthrough-stop" data-stop={props.stop.id}>
      <div class="walkthrough-stop-number">
        Stop {props.index + 1} of {props.count}
      </div>
      <h2 class="walkthrough-stop-title">{props.stop.title}</h2>
      <Show when={props.stop.effect}>
        <p class="walkthrough-changed">
          <EffectTag effect={props.stop.effect ?? null} />
          {props.stop.note}
        </p>
      </Show>
      {prose("lead", props.stop.lead)}
      <For each={props.stop.code}>
        {(code, index) => (
          <CodeBlock code={code} index={index()} stopId={props.stop.id} context={props.context} />
        )}
      </For>
      <Show when={props.stop.state}>
        {(state) => (
          <>
            <div class="ui-card walkthrough-state" data-place={place("state")}>
              <div class="ui-section-label ui-card-tag">After this stop</div>
              <div class="walkthrough-state-cells">
                <For each={state().cells}>
                  {(cell) => (
                    <div>
                      <div class="ui-row-note">{cell.label}</div>
                      <div class="walkthrough-state-value">
                        {cell.value === "" ? "nothing" : cell.value}
                      </div>
                    </div>
                  )}
                </For>
              </div>
              <Show when={state().note}>{(note) => <p class="ui-row-note">{note()}</p>}</Show>
            </div>
            {props.context.questionsAt(place("state"))}
          </>
        )}
      </Show>
      <Show when={props.stop.why}>
        {(why) => (
          <aside class="ui-card walkthrough-why">
            <div class="walkthrough-why-title">{why().title}</div>
            {prose("why", why().text)}
            <div class="ui-row-note">
              {why().source.kind === "reading"
                ? "The agent's own reading of the code"
                : `Source: ${why().source.ref}`}
            </div>
          </aside>
        )}
      </Show>
      <Show when={props.stop.predict}>
        {(predict) => (
          <div class="ui-card walkthrough-predict" data-place={place("predict")}>
            <div class="ui-section-label ui-card-tag">Before you read on</div>
            <p>{predict().question}</p>
            <Show
              when={props.context.revealed(props.stop.id)}
              fallback={
                <button
                  type="button"
                  class="ui-button"
                  onClick={() => props.context.reveal(props.stop.id)}
                >
                  Show the Answer
                </button>
              }
            >
              <p class="walkthrough-answer">{predict().answer}</p>
            </Show>
          </div>
        )}
      </Show>
      {props.context.questionsAt(place("predict"))}
    </section>
  );
}

// A block becomes an editor only as it nears the screen; until then it holds its place at its lines' height.
function CodeBlock(props: {
  code: WalkthroughCode;
  index: number;
  stopId: string;
  context: StopContext;
}): JSX.Element {
  let mount!: HTMLDivElement;
  let frame!: HTMLDivElement;
  const [notices, setNotices] = createSignal<readonly string[]>([]);
  const key = `${props.stopId}/${props.index}`;
  const foldKey = (from: number) => `${key}/${from}`;
  onMount(() => {
    let built: BuiltBlock | null = null;
    let builds = 0;
    let disposed = false;
    // Only the current load may mount an editor and take its keyboard context.
    const build = (): void => {
      const generation = ++builds;
      const current = (): boolean => !disposed && generation === builds;
      built?.dispose();
      built = null;
      const cited = props.context.files.find((file) => file.path === props.code.path);
      if (cited === undefined) return;
      void prepareWalkthroughCode({
        mount,
        code: props.code,
        file: cited,
        source: props.context.source,
        open: props.context.open,
        remount: () =>
          queueMicrotask(() => {
            if (current()) build();
          }),
        openFolds: () =>
          new Set(
            (props.code.folds ?? [])
              .filter((fold) => props.context.openFolds().has(foldKey(fold.from)))
              .map((fold) => fold.from),
          ),
        toggleFold: (from) => props.context.toggleFold(foldKey(from)),
        more: () => props.context.more(key),
        showMore: (side) => props.context.showMore(key, side),
        questions: () => props.context.codeQuestions(props.stopId, props.index),
        actions: props.context.actions,
        onSelect: (text, quote, line, point) =>
          props.context.onCodeSelect(
            codePlace(props.stopId, props.index, props.code, line),
            text,
            quote,
            point,
          ),
        onNotices: setNotices,
      })
        .then((mountBlock) => {
          if (current()) built = mountBlock();
        })
        .catch((error: unknown) => {
          if (current()) {
            setNotices([
              error instanceof Error ? error.message : `Couldn't show this code: ${String(error)}`,
            ]);
          }
        });
    };
    const observer = new IntersectionObserver(
      (records) => {
        if (!records.some((record) => record.isIntersecting) || builds > 0) return;
        observer.disconnect();
        build();
      },
      // The tab scrolls, not the window, so a block out of its view is clipped from the window's.
      { root: frame.closest(".editor-agent-view"), rootMargin: "100% 0px" },
    );
    observer.observe(frame);
    // A file deleted or restored switches the block between the file and the recorded copy; a build in flight may
    // have read either, so it starts again.
    const path = `${props.context.root}/${props.code.path}`;
    const unwatch = props.context.session
      .feature("files")
      .on<{ changes: { path: string; kind: string }[] }>("changed", ({ changes }) => {
        const switches = (kind: string): boolean =>
          kind !== "updated" && (built === null || (kind === "deleted") !== built.deleted);
        if (
          builds > 0 &&
          changes.some((change) => samePath(change.path, path) && switches(change.kind))
        ) {
          build();
        }
      });
    onCleanup(() => {
      disposed = true;
      observer.disconnect();
      unwatch();
      built?.dispose();
    });
  });
  return (
    <div class="walkthrough-code" ref={frame}>
      <div class="walkthrough-file">
        <AgentPathLink
          session={props.context.session}
          path={`${props.context.root}/${props.code.path}`}
          line={undefined}
          text={props.code.path}
        />
        <span class="ui-row-end ui-row-note">
          {props.code.from}–{props.code.to}
        </span>
      </div>
      <For each={notices()}>{(notice) => <div class="walkthrough-notice">{notice}</div>}</For>
      <div
        class="walkthrough-editor"
        ref={mount}
        style={{ height: `calc(${shownLines(props.code)} * var(--font-content-row-line))` }}
      />
    </div>
  );
}

const shownLines = (code: WalkthroughCode): number =>
  code.to - code.from + 1 - (code.folds ?? []).reduce((sum, fold) => sum + fold.to - fold.from, 0);
