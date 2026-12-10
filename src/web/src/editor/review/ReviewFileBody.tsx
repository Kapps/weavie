import {
  type Accessor,
  batch,
  createEffect,
  createMemo,
  createSignal,
  type JSX,
  on,
  onCleanup,
  Show,
  untrack,
} from "solid-js";
import type { ClientSession } from "../../bridge";
import type { ReviewCopy } from "../editor-host";
import { samePath } from "../fs-path";
import type { InlineDiff, ReviewScopeState } from "../inline-diff";
import { reviewItems } from "../review-items/review-items";
import type { TabOwner } from "../tab-owner";
import { createReviewEditor, type ReviewEditor } from "./review-editor";
import type { ReviewScroll } from "./review-scroll";
import {
  hasReviewChanges,
  type LineSpan,
  type ReviewFileDiff,
  type ReviewFileView,
  type ReviewTest,
} from "./review-store";
import type { ReviewSectionRegistry } from "./review-surface";

export function ReviewFileBody(props: {
  session: ClientSession;
  tab: TabOwner;
  onEditor(editor: ReviewEditor | undefined): void;
  header: () => HTMLElement;
  scope: ReviewScopeState;
  active: () => boolean;
  toolbarHost: () => HTMLElement | null;
  configureDiff: (
    inline: InlineDiff,
    uri: string,
    diff: ReviewFileDiff,
    fail: (error: unknown) => void,
  ) => void;
  onCursor: (line: number) => void;
  revealContext: (span: LineSpan) => void;
  setTests: (tests: readonly ReviewTest[]) => void;
  file: Accessor<ReviewFileView>;
  scroller: () => ReviewScroll;
  editorHeight: () => number;
  onEditorHeight: (height: number) => boolean;
  measure: () => void;
  openCopy: (diff: ReviewFileDiff) => Promise<ReviewCopy>;
  register: ReviewSectionRegistry;
}): JSX.Element {
  const summary = () => props.file().summary();
  const diff = () => props.file().diff();
  const [openError, setOpenError] = createSignal("");
  const fail = (error: unknown): void => {
    if (dropped) return;
    setOpenError(String(error));
    props.register.failed(path, error);
  };

  let mount: HTMLDivElement | undefined;
  let live: ReviewEditor | undefined;
  const [mounted, setMounted] = createSignal<ReviewEditor>();
  let liveExists: boolean | undefined;
  let resolution = 0;
  let dropped = false;

  // The row this body belongs to is keyed by path, so it is fixed for the body's life — and reading it back out
  // of the virtualized <Show> during teardown would be a stale read.
  const path = summary().path;
  // A paint means the section rendered, so an earlier failure (a fetch cut off by a reconnect) no longer applies.
  const publish = (): void => {
    setOpenError("");
    if (live !== undefined) props.register.set(path, live);
  };
  const disposeEditor = (): void => {
    if (live === undefined) return;
    props.register.clear(path, live);
    live.dispose();
    live = undefined;
    setMounted(undefined);
    props.onEditor(undefined);
    liveExists = undefined;
  };
  createEffect(() => {
    props.active();
    const editor = mounted();
    untrack(() => editor?.inline.refreshPresentation());
  });
  // Which tests the reader opened: the tests on show changing alone moves no line.
  const openTests = (tests: readonly ReviewTest[]): string =>
    tests
      .filter((test) => test.open)
      .map((test) => test.name)
      .join("\0");
  // The lines this file's hints and comments sit on, as one key so an unrelated sequence change moves nothing.
  const pointed = createMemo(
    () =>
      reviewItems
        .sequence(props.session)
        .filter((item) => samePath(item.path, props.file().summary().path))
        .map((item) => item.line),
    [],
    { equals: (a, b) => a.length === b.length && a.every((line, index) => line === b[index]) },
  );
  // A remounted editor applies the context itself; only a change to the same file's context while mounted needs a
  // refresh. While the review reorders, a row can briefly read another file, which is no change to this one.
  createEffect(
    on(
      () => [props.file(), props.file().context(), props.file().tests(), pointed()] as const,
      ([file, context, tests, lines], previous) => {
        if (
          previous !== undefined &&
          previous[0] === file &&
          (previous[1] !== context ||
            openTests(previous[2]) !== openTests(tests) ||
            previous[3] !== lines)
        )
          untrack(mounted)?.refreshContext();
      },
    ),
  );
  createEffect(() => {
    const editor = mounted();
    const value = diff();
    if (editor !== undefined && value !== null) editor.update(value);
  });
  // A file whose diff has landed and holds nothing to show — including one kept all the way through, whose
  // diff is null precisely because it is done.
  const nothingLeft = (): boolean => {
    const value = diff();
    return props.file().loaded() && (value === null || !hasReviewChanges(value));
  };

  createEffect(() => {
    const value = diff();
    if (value === null || !hasReviewChanges(value)) {
      if (props.file().loaded()) props.register.empty(path);
      resolution += 1;
      if (live !== undefined) {
        disposeEditor();
        mount?.style.removeProperty("height");
        props.measure();
      }
      return;
    }
    if (live !== undefined && liveExists !== (value.revision !== null)) {
      resolution += 1;
      disposeEditor();
      if (mount !== undefined) {
        mount.style.height = `${props.editorHeight()}px`;
      }
    }
    if (live !== undefined) {
      return;
    }
    const token = ++resolution;
    void props.openCopy(value).then(
      (copy) => {
        if (dropped || token !== resolution || mount === undefined) return;
        const latest = diff();
        if (latest === null || !hasReviewChanges(latest)) return;
        const container = mount;
        batch(() => {
          liveExists = latest.revision !== null;
          live = createReviewEditor({
            session: props.session,
            tab: props.tab,
            scope: props.scope,
            container,
            scroller: props.scroller(),
            header: props.header(),
            model: copy.model,
            editable: copy.editable,
            diff: latest,
            onHeight: (height) => {
              if (props.onEditorHeight(height)) props.measure();
            },
            onPainted: publish,
            active: props.active,
            toolbarHost: () => (props.active() ? props.toolbarHost() : null),
            configure: (inline, uri, value) => props.configureDiff(inline, uri, value, fail),
            context: props.file().context,
            revealContext: props.revealContext,
            tests: props.file().tests,
            setTests: props.setTests,
            pointed,
            onCursor: props.onCursor,
          });
          setMounted(live);
          props.onEditor(live);
        });
      },
      (error: unknown) => {
        if (token === resolution) fail(error);
      },
    );
  });

  onCleanup(() => {
    dropped = true;
    resolution += 1;
    disposeEditor();
  });

  return (
    <>
      <Show when={openError() !== ""}>
        <div class="unified-review-notice">Couldn't open this file: {openError()}</div>
      </Show>
      <Show when={!props.file().loaded()}>
        <div class="unified-review-notice">Loading diff…</div>
      </Show>
      <Show when={nothingLeft()}>
        <div class="unified-review-notice">No changes remain in this file.</div>
      </Show>
      <div
        class="unified-review-editor"
        ref={(element) => {
          mount = element;
          element.style.height = `${props.editorHeight()}px`;
        }}
      />
    </>
  );
}
