import { expect, it, vi } from "vitest";
import type { ClientSession } from "../bridge";
import { DeferredFocus } from "../chrome/deferred-focus";
import { type RestoredEditor, SessionValue } from "../messaging/client-session-state";
import { LinkDroppedError } from "../messaging/message-bus";
import type { EditorControllerDeps } from "./editor-controller";
import type { InlineDiff } from "./inline-diff";
import type { TabOwner } from "./tab-owner";

const env = vi.hoisted(() => ({
  selected: null as ClientSession | null,
  installers: [] as Array<(session: ClientSession) => undefined | (() => void)>,
  reviewHistoryBinds: 0,
  restoreEdits: vi.fn<(_session: ClientSession) => Promise<void>>().mockResolvedValue(undefined),
  inlineSets: [] as Array<{ original: string }>,
  pathComparisons: 0,
}));

// Every path lookup or comparison counts, so a pass over the whole review per file shows as N² of them.
vi.mock("./fs-path", async (importOriginal) => {
  const real = await importOriginal<typeof import("./fs-path")>();
  const counted = <A extends unknown[], R>(fn: (...args: A) => R) => {
    return (...args: A): R => {
      env.pathComparisons++;
      return fn(...args);
    };
  };
  return { ...real, normalizePath: counted(real.normalizePath), samePath: counted(real.samePath) };
});

vi.mock("../bridge", () => ({
  LOCAL_BACKEND_ID: "local",
  hostConnection: () => undefined,
  clientSessionAt: () => null,
  isBrowserHostedShell: () => false,
  log: () => {},
  onSelectedSession: (listener: (session: ClientSession | null) => void) => {
    listener(env.selected);
    return () => {};
  },
  registerSessionFeature: (installer: (session: ClientSession) => undefined | (() => void)) => {
    env.installers.push(installer);
    return () => env.installers.splice(env.installers.indexOf(installer), 1);
  },
  isSelected: (session: ClientSession) => session === env.selected,
}));

// Any member is a no-op returning another stub: the editor chunk's Monaco objects, reduced to what init touches.
const stub = (fixed: object = {}): unknown =>
  new Proxy(
    Object.assign(() => {}, fixed),
    {
      get: (target, key) =>
        key in fixed ? Reflect.get(target, key) : key === "then" ? undefined : stub(),
      apply: () => stub(),
    },
  );
vi.mock("./editor-host", () => ({
  createEditorHost: () =>
    Promise.resolve(
      stub({ editor: stub({ getModel: () => null }), restoreEdits: env.restoreEdits }),
    ),
}));
vi.mock("./inline-diff", () => ({
  createInlineDiff: () =>
    stub({
      bindHistory: () => env.reviewHistoryBinds++,
      set: (_session: unknown, _path: unknown, options: { original: string }) =>
        env.inlineSets.push(options),
    }),
  inlineReviewLine: stub,
}));
vi.mock("./comment-prose", () => ({ createCommentProse: stub }));
vi.mock("./revise-marks", () => ({ sharedReviseMarks: stub() }));
vi.mock("../editor-options", () => ({
  currentEditorOptions: () => ({ markdownView: "source" }),
  onEditorOptionsChanged: () => () => {},
}));
vi.mock("../splash", () => ({ dismissSplash: () => {} }));

vi.stubGlobal("location", { search: "" });
vi.stubGlobal("window", { setTimeout, clearTimeout, addEventListener: vi.fn() });
const { activePathFor, openTabFor, openTabsFor, tabOwnerFor } = await import("./session-store");
const { createEditorController } = await import("./editor-controller");
const { isPreviewMode } = await import("./view-mode-store");

interface FakeFeature {
  handlers: Map<string, Array<(message: unknown) => void>>;
  published: Array<{ name: string; payload: unknown }>;
  requests: Array<{ name: string; payload: unknown; resolve: (value: unknown) => void }>;
  emit(name: string, message: unknown): void;
  handle(name: string, handler: (message: unknown) => unknown): () => void;
  on(name: string, handler: (message: unknown) => void): () => void;
  publish(name: string, payload: unknown): void;
  request(name: string, payload: unknown): Promise<unknown>;
}

function fakeSession(slot: string): ClientSession {
  const features = new Map<string, FakeFeature>();
  const feature = (name: string): FakeFeature => {
    let current = features.get(name);
    if (current !== undefined) {
      return current;
    }
    const handlers = new Map<string, Array<(message: unknown) => void>>();
    current = {
      handlers,
      published: [],
      requests: [],
      emit(event, message) {
        for (const handler of handlers.get(event) ?? []) {
          handler(message);
        }
      },
      handle: () => () => {},
      on(event, handler) {
        const listeners = handlers.get(event) ?? [];
        listeners.push(handler);
        handlers.set(event, listeners);
        return () => {};
      },
      publish(event, payload) {
        current?.published.push({ name: event, payload });
      },
      request(event, payload) {
        return new Promise((resolve) => current?.requests.push({ name: event, payload, resolve }));
      },
    };
    features.set(name, current);
    return current;
  };
  return {
    signal: new AbortController().signal,
    address: { slot, incarnation: "1" },
    connection: { id: "local", isLocal: true, reportError: () => {} },
    feature,
    state: {
      editor: new SessionValue<RestoredEditor | null>(null),
    },
  } as unknown as ClientSession;
}

function dependencies(confirm: EditorControllerDeps["confirm"]): EditorControllerDeps {
  return {
    captureFocus: () => (focus) => focus(),
    confirm,
    confirmDiscard: () => Promise.resolve(true),
    onEditorContextMenu: () => {},
    onCurrentFileChanged: () => {},
    onDestinationActivated: () => {},
    fullscreenPane: () => null,
    showPane: () => {},
    onOpenError: () => {},
    onSaveError: () => {},
    promptRevision: () => Promise.resolve(null),
    promptScratchName: () => Promise.resolve(null),
  };
}

it("restores carried edits on session sync and orders a new sync behind an unfinished restore", async () => {
  const session = fakeSession("carried-edits");
  env.selected = null;
  const controller = createEditorController(dependencies(() => Promise.resolve(true)));
  for (const install of env.installers) install(session);
  const first = Promise.withResolvers<void>();
  env.restoreEdits.mockClear().mockReturnValueOnce(first.promise);
  try {
    const container = { setAttribute: vi.fn() } as unknown as HTMLElement;
    controller.start(container);
    await controller.hostReady;
    expect(env.restoreEdits).not.toHaveBeenCalled();
    const snapshot = { revision: 1, session: { open: [], active: null } };
    session.state.editor.set(snapshot);
    await vi.waitFor(() => expect(env.restoreEdits).toHaveBeenCalledExactlyOnceWith(session));
    session.state.editor.set(snapshot);
    await new Promise((resolve) => setTimeout(resolve, 0));
    expect(env.restoreEdits).toHaveBeenCalledTimes(1);
    first.resolve();
    await vi.waitFor(() => expect(env.restoreEdits).toHaveBeenCalledTimes(2));
  } finally {
    first.resolve();
    controller.dispose();
  }
});

it("the latest reveal retains its placement while the editor has not initialized", async () => {
  const session = fakeSession("pending-reveal");
  env.selected = session;
  const onOpenError = vi.fn();
  const controller = createEditorController({
    ...dependencies(() => Promise.resolve(true)),
    onOpenError,
  });
  for (const install of env.installers) install(session);

  controller.openFile(session, "/work/sample.txt", 7);
  controller.openFile(session, "/work/sample.txt", 3);
  const restore = vi.fn(async () => {});
  const tab = tabOwnerFor(session, "/work/sample.txt");
  if (tab === undefined) throw new Error("The reveal must open a tab.");
  tab.mount({
    text: true,
    capture: () => ({ state: null, text: null }),
    restore,
    focus: () => {},
    actions: () => undefined,
  });

  await vi.waitFor(() =>
    expect(restore).toHaveBeenCalledExactlyOnceWith({ line: 3 }, expect.any(AbortSignal)),
  );
  expect(onOpenError).not.toHaveBeenCalled();
});

it.each([false, true])("tab restoration respects intervening focus (%s)", async (moveFocus) => {
  const session = fakeSession("tab-focus");
  env.selected = session;
  const input = new EventTarget();
  const focus = new DeferredFocus(() => env.selected, { request: vi.fn(), cancel: vi.fn() }, input);
  const restored = Promise.withResolvers<void>();
  const completed = Promise.withResolvers<void>();
  const controller = createEditorController({
    ...dependencies(() => Promise.resolve(true)),
    captureFocus: (owner) => {
      const finish = focus.capture(owner);
      return (action) => {
        finish(action);
        completed.resolve();
      };
    },
  });
  try {
    for (const install of env.installers) install(session);
    controller.openFile(session, "/work/notes.txt", 2);
    const restore = vi.fn(() => restored.promise);
    const focusEditor = vi.fn();
    tabOwnerFor(session, "/work/notes.txt")!.mount({
      text: true,
      capture: () => ({ state: null, text: null }),
      restore,
      focus: focusEditor,
      actions: () => undefined,
    });
    await vi.waitFor(() => expect(restore).toHaveBeenCalledOnce());
    if (moveFocus) input.dispatchEvent(new Event("focusin"));
    restored.resolve();
    await completed.promise;
    expect(focusEditor).toHaveBeenCalledTimes(moveFocus ? 0 : 1);
  } finally {
    focus.dispose();
    controller.dispose();
  }
});

it("a restored tab superseded during editor init still renders review state, without a load failure", async () => {
  const session = fakeSession("superseded-restore");
  env.selected = session;
  const onOpenError = vi.fn();
  const controller = createEditorController({
    ...dependencies(() => Promise.resolve(true)),
    onOpenError,
  });
  for (const install of env.installers) install(session);
  openTabFor(session, "/work/restored.ts");
  const restore = vi.fn(() =>
    Promise.reject(new DOMException("Review navigation cancelled", "AbortError")),
  );
  tabOwnerFor(session, "/work/restored.ts")?.mount({
    text: true,
    capture: () => ({ state: null, text: null }),
    restore,
    focus: () => {},
    actions: () => undefined,
  });

  const container = { setAttribute: vi.fn() } as unknown as HTMLElement;
  controller.start(container);

  await vi.waitFor(() => expect(container.setAttribute).toHaveBeenCalledWith("data-ready", "true"));
  await vi.waitFor(() => expect(restore).toHaveBeenCalledOnce());
  await new Promise((resolve) => setTimeout(resolve, 0));
  expect(onOpenError).not.toHaveBeenCalled();
  expect(env.reviewHistoryBinds).toBe(1);
  controller.dispose();
});

it("an agent open in an unselected session waits there without taking the selected one", () => {
  const selected = fakeSession("reveal-selected");
  const owner = fakeSession("reveal-owner");
  env.selected = selected;
  const onDestinationActivated = vi.fn();
  const onCurrentFileChanged = vi.fn();
  const controller = createEditorController({
    ...dependencies(() => Promise.resolve(true)),
    onDestinationActivated,
    onCurrentFileChanged,
  });
  for (const install of env.installers) install(selected);
  for (const install of env.installers) install(owner);
  openTabFor(selected, "/selected/current.ts");
  const editor = owner.feature("editor") as unknown as FakeFeature;

  for (const path of ["/owner/one.md", "/owner/two.md"]) {
    editor.emit("openFile", {
      path,
      line: null,
      preview: true,
      rendered: true,
      intent: "background",
    });
  }

  expect(activePathFor(owner)).toBe("/owner/two.md");
  expect(openTabsFor(owner).map((tab) => tab.path)).toEqual(["/owner/two.md"]);
  expect(isPreviewMode(owner, "/owner/two.md")).toBe(true);
  expect(isPreviewMode(selected, "/owner/two.md")).toBe(false);
  expect(activePathFor(selected)).toBe("/selected/current.ts");
  expect(onDestinationActivated).not.toHaveBeenCalled();
  expect(onCurrentFileChanged).not.toHaveBeenCalled();
  controller.dispose();
});

it("reverts an unfocused review board through its exact session", async () => {
  const selected = fakeSession("selected");
  const owner = fakeSession("owner");
  env.selected = selected;
  const confirm = vi.fn(() => Promise.resolve(true));
  const controller = createEditorController(dependencies(confirm));
  for (const install of env.installers) {
    install(owner);
  }
  const review = owner.feature("review") as unknown as FakeFeature;
  const file = {
    path: "/owner/change.ts",
    name: "change.ts",
    added: 1,
    removed: 1,
    line: 1,
    currentExists: true,
  };
  const unloaded = {
    path: "/owner/lazy.ts",
    name: "lazy.ts",
    added: 1,
    removed: 0,
    line: 2,
    currentExists: true,
  };
  review.emit("changes", {
    label: "owner",
    files: [file, unloaded],
    diffs: [
      {
        path: file.path,
        name: file.name,
        rejected: [],
        acceptedBaselineRevision: "before",
        baselineRevision: "before",
        revision: "after",
      },
    ],
  });

  expect(controller.review.revert(owner)).toBe(true);
  await vi.waitFor(() =>
    expect(review.published).toContainEqual({ name: "revertAll", payload: {} }),
  );
  expect(confirm).toHaveBeenCalledWith(expect.objectContaining({ title: "Revert all changes?" }));
});

it("keeps a deleted ref entry until the authoritative review change list removes it", () => {
  const session = fakeSession("deleted-review");
  env.selected = session;
  const controller = createEditorController(dependencies(() => Promise.resolve(true)));
  for (const install of env.installers) {
    install(session);
  }
  const review = session.feature("review") as unknown as FakeFeature;
  const files = session.feature("files") as unknown as FakeFeature;
  const deleted = {
    path: "/owner/deleted.ts",
    name: "deleted.ts",
    added: 0,
    removed: 2,
    line: 1,
    currentExists: false,
  };
  review.emit("changes", { label: "vs HEAD", files: [deleted], diffs: [] });

  files.emit("changed", { changes: [{ path: deleted.path, kind: "deleted" }] });

  expect(controller.review.overview().files.map((file) => file.summary())).toEqual([deleted]);

  review.emit("changes", { label: "vs HEAD", files: [], diffs: [] });
  expect(controller.review.overview().files).toHaveLength(0);
});

it("opens unified review explicitly as a tab while files and proposals use normal file tabs", () => {
  const session = fakeSession("held-review");
  env.selected = session;
  createEditorController(dependencies(() => Promise.resolve(true)));
  for (const install of env.installers) {
    install(session);
  }
  const review = session.feature("review") as unknown as FakeFeature;
  const editor = session.feature("editor") as unknown as FakeFeature;
  const file = {
    path: "/work/held.ts",
    name: "held.ts",
    added: 2,
    removed: 0,
    line: 3,
    currentExists: true,
  };
  review.emit("changes", { label: "turn", files: [file], diffs: [] });
  expect(openTabsFor(session)).toHaveLength(0);
  const overlay = { path: "weavie:review", kind: "review", viewState: null };
  editor.emit("openOverlay", { ...overlay, intent: "navigation" });
  expect(activePathFor(session)).toBe("weavie:review");

  // Agent opens activate their own tab and retain Review in the strip.
  editor.emit("openFile", { path: "/work/other.ts", line: null, intent: "background" });
  expect(activePathFor(session)).toBe("/work/other.ts");
  expect(openTabsFor(session).some((tab) => tab.kind === "review")).toBe(true);

  // Rejecting a temporary proposal tab returns to the prior normal tab.
  editor.emit("showDiff", {
    id: "diff-1",
    path: "/work/held.ts",
    tabName: "held.ts",
    original: "before",
    proposed: "after",
  });
  expect(activePathFor(session)).toBe("/work/held.ts");
  editor.emit("closeDiff", { id: "diff-1" });
  expect(activePathFor(session)).toBe("/work/other.ts");
  expect(openTabsFor(session).some((tab) => tab.kind === "review")).toBe(true);

  // Explicit navigation follows the same selection path.
  editor.emit("openFile", { path: "/work/other.ts", line: null, intent: "navigation" });
  expect(activePathFor(session)).toBe("/work/other.ts");
});

it("opens a late review off screen only over the tab it was asked for on", () => {
  const session = fakeSession("late-review");
  env.selected = session;
  createEditorController(dependencies(() => Promise.resolve(true)));
  for (const install of env.installers) install(session);
  const editor = session.feature("editor") as unknown as FakeFeature;
  const ready = { path: "weavie:review", kind: "review", viewState: null, intent: "answer" };
  const open = (path: string) =>
    editor.emit("openFile", { path, line: null, intent: "navigation" });

  open("/work/asked.ts");
  editor.emit("reviewAsked", {});
  open("/work/later.ts");
  env.selected = null;
  editor.emit("openOverlay", ready);
  expect(activePathFor(session)).toBe("/work/later.ts");
  expect(openTabsFor(session).some((tab) => tab.kind === "review")).toBe(true);

  editor.emit("reviewAsked", {});
  editor.emit("openOverlay", ready);
  expect(activePathFor(session)).toBe("weavie:review");
});

it("never applies review texts resolved for a diff a newer push replaced", async () => {
  const session = fakeSession("stale-texts");
  env.selected = session;
  env.inlineSets.length = 0;
  const controller = createEditorController(dependencies(() => Promise.resolve(true)));
  for (const install of env.installers) install(session);
  const container = { setAttribute: vi.fn() } as unknown as HTMLElement;
  controller.start(container);
  await vi.waitFor(() => expect(container.setAttribute).toHaveBeenCalledWith("data-ready", "true"));
  const review = session.feature("review") as unknown as FakeFeature;
  const file = {
    path: "/work/a.ts",
    name: "a.ts",
    added: 1,
    removed: 0,
    line: 1,
    currentExists: true,
  };
  const diff = (baselineRevision: string) => ({
    path: file.path,
    name: file.name,
    rejected: [],
    acceptedBaselineRevision: baselineRevision,
    baselineRevision,
    revision: "current",
  });
  review.emit("changes", { label: "turn", files: [file], diffs: [diff("old")] });
  review.emit("changes", { label: "turn", files: [file], diffs: [diff("new")] });
  const answer = (revision: string, text: string): void => {
    for (const request of review.requests)
      if ((request.payload as { revision: string }).revision === revision)
        request.resolve({ text });
  };

  answer("old", "old text");
  await new Promise((resolve) => setTimeout(resolve, 0));
  expect(env.inlineSets).toEqual([]);

  answer("new", "new text");
  await vi.waitFor(() => expect(env.inlineSets.length).toBeGreaterThan(0));
  expect(env.inlineSets.map((options) => options.original)).toEqual(
    env.inlineSets.map(() => "new text"),
  );
  controller.dispose();
});

it.each([
  ["reports a review text that fails to load", new Error("the host went away"), true],
  // The reconnect re-sends the review state, so a fetch the drop cut off is not a failure.
  [
    "leaves a fetch cut off by a dropped link to the resync",
    new LinkDroppedError("link dropped"),
    false,
  ],
])("%s to the unified review section", async (_name, failure, reported) => {
  const session = fakeSession("failed-texts");
  env.selected = session;
  const onOpenError = vi.fn();
  const controller = createEditorController({
    ...dependencies(() => Promise.resolve(true)),
    onOpenError,
  });
  for (const install of env.installers) install(session);
  const review = session.feature("review") as unknown as FakeFeature;
  let requested = false;
  review.request = () => {
    requested = true;
    return Promise.reject(failure);
  };
  const fail = vi.fn();

  controller.review.configureDiff(
    { session } as TabOwner,
    {} as InlineDiff,
    "file:///work/a.ts",
    {
      path: "/work/a.ts",
      name: "a.ts",
      rejected: [],
      acceptedBaselineRevision: "base",
      baselineRevision: "base",
      revision: "current",
    },
    { reveal: () => {}, finished: () => {} },
    fail,
  );

  await vi.waitFor(() => expect(requested).toBe(true));
  await new Promise((resolve) => setTimeout(resolve, 0));
  if (reported) expect(fail).toHaveBeenCalledWith(failure);
  else expect(fail).not.toHaveBeenCalled();
  expect(onOpenError).not.toHaveBeenCalled();
});

// PERFORMANCE CONTRACT: opening a review costs the same number of path lookups per file, however many files it
// has. Lookups that more than double when the files double are a pass over the whole review per file.
it("opens a review with path lookups that grow in step with its files", async () => {
  const controller = createEditorController(dependencies(() => Promise.resolve(true)));
  const container = { setAttribute: vi.fn() } as unknown as HTMLElement;
  controller.start(container);
  await vi.waitFor(() => expect(container.setAttribute).toHaveBeenCalledWith("data-ready", "true"));
  const lookupsToOpen = async (count: number): Promise<number> => {
    const session = fakeSession(`files-${count}`);
    env.selected = session;
    env.inlineSets.length = 0;
    for (const install of env.installers) install(session);
    const review = session.feature("review") as unknown as FakeFeature;
    const files = Array.from({ length: count }, (_, index) => ({
      path: `/work/dir${index % 20}/file${index}.ts`,
      name: `file${index}.ts`,
      added: 1,
      removed: 1,
      pendingLines: 2,
      line: 1,
      currentExists: true,
    }));
    const diffs = files.map((file, index) => ({
      path: file.path,
      name: file.name,
      rejected: [],
      acceptedBaselineRevision: `base${index}`,
      baselineRevision: `base${index}`,
      revision: `current${index}`,
    }));
    env.pathComparisons = 0;
    review.emit("changes", { label: "vs main", files, diffs });
    for (const request of review.requests) request.resolve({ text: "before" });
    await vi.waitFor(() => expect(env.inlineSets).toHaveLength(count));
    return env.pathComparisons;
  };

  const small = await lookupsToOpen(200);
  const large = await lookupsToOpen(400);

  expect(small).toBeGreaterThan(0);
  expect(large).toBeLessThanOrEqual(2 * small);
  controller.dispose();
});
