import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ClientSession } from "../bridge";
import type { EditorSessionEntry } from "./session-types";

interface Posted {
  backendId: string;
  slot: string;
  feature: string;
  name: string;
  payload: Record<string, unknown>;
}

interface FakeSession {
  client: ClientSession;
  restore?: (restored: {
    session: { active: string | null; open: EditorSessionEntry[] };
    revision: number;
  }) => void;
  handlers: Map<string, (message: Record<string, unknown>) => unknown>;
}

const bridgeState = vi.hoisted(() => ({
  installer: undefined as ((session: ClientSession) => undefined | (() => void)) | undefined,
  seeded: null as ClientSession | null,
  sessions: new Map<string, FakeSession>(),
  posted: [] as Posted[],
}));

vi.mock("../bridge", () => ({
  registerSessionFeature: (installer: (session: ClientSession) => undefined | (() => void)) => {
    bridgeState.installer = installer;
    return () => {};
  },
}));

const store = await import("./session-store");
const seeded = (): ClientSession => bridgeState.seeded!;

type Entry = EditorSessionEntry;

function fakeSession(backendId: string, owner: string): FakeSession {
  const key = `${backendId}\u0000${owner}`;
  const existing = bridgeState.sessions.get(key);
  if (existing !== undefined) {
    return existing;
  }
  const fake = { handlers: new Map() } as FakeSession;
  const client = {
    signal: new AbortController().signal,
    connection: {
      id: backendId,
      reportError: (error: unknown) => {
        throw error;
      },
    },
    address: {
      slot: owner,
      incarnation: owner,
    },
    state: {
      editor: {
        subscribe: (listener: NonNullable<FakeSession["restore"]>) => {
          fake.restore = listener;
          return () => {};
        },
      },
    },
    feature: (feature: string) => ({
      publish: (name: string, payload: Record<string, unknown>) => {
        bridgeState.posted.push({ backendId, slot: owner, feature, name, payload });
      },
      on: (name: string, handler: (message: Record<string, unknown>) => unknown) => {
        fake.handlers.set(`${feature}.${name}`, handler);
        return () => fake.handlers.delete(`${feature}.${name}`);
      },
    }),
  } as unknown as ClientSession;
  fake.client = client;
  bridgeState.sessions.set(key, fake);
  bridgeState.installer?.(client);
  return fake;
}

// Restore one session-owned editor store; `seeded()` is the session it restored.
function seed(open: Entry[], active: string | null, owner = "sess-1", backendId = "local"): void {
  const fake = fakeSession(backendId, owner);
  bridgeState.seeded = fake.client;
  fake.restore?.({ session: { active, open }, revision: 1 });
  bridgeState.posted.length = 0;
}

const openEditorsPushes = (): Posted[] =>
  bridgeState.posted.filter(
    (message) => message.feature === "editor" && message.name === "openEditorsChanged",
  );
const paths = (): string[] => store.openTabsFor(seeded()).map((entry) => entry.path);

beforeEach(() => {
  vi.useFakeTimers();
});
afterEach(() => {
  vi.runOnlyPendingTimers();
  vi.useRealTimers();
});

const sentEntry = (): unknown => {
  const sent = bridgeState.posted.filter((message) => message.name === "sessionChanged").at(-1);
  return (sent?.payload.session as { open: unknown[] }).open[0];
};

describe("openTab", () => {
  it("an open that keeps the user in place leaves their preview tab and adds beside it", () => {
    seed([], null);
    store.openTabFor(seeded(), "/mine.md", { preview: true });
    store.openTabFor(seeded(), "/agent.md", { preview: true, activate: false });
    expect(store.activePathFor(seeded())).toBe("/mine.md");
    expect(store.openTabsFor(seeded()).map((tab) => [tab.path, tab.preview === true])).toEqual([
      ["/mine.md", false],
      ["/agent.md", true],
    ]);
  });

  it("opens a fresh persistent tab, activates it, and pushes the new tab set", () => {
    seed([], null);
    const res = store.openTabFor(seeded(), "/a.ts", { line: 5 });
    expect(res).toEqual({ path: "/a.ts", placement: { line: 5 } });
    expect(store.activePathFor(seeded())).toBe("/a.ts");
    expect(openEditorsPushes()).toHaveLength(1);
  });

  it("reuses the single preview slot instead of stacking preview tabs", () => {
    seed([], null);
    store.openTabFor(seeded(), "/p1.ts", { preview: true });
    store.openTabFor(seeded(), "/p2.ts", { preview: true });
    expect(paths()).toEqual(["/p2.ts"]);
    expect(store.openTabsFor(seeded())[0]?.preview).toBe(true);
  });

  it("restores an unshown tab's target without replaying a background focus request", () => {
    seed([], null);
    store.openTabFor(seeded(), "/guide.md", { fragment: "setup", focus: false });
    expect(store.activateTabFor(seeded(), "/guide.md")?.placement).toEqual({ fragment: "setup" });
    store.captureViewStateFor(seeded(), "/guide.md", { scroll: 9 });
    expect(store.activateTabFor(seeded(), "/guide.md")?.placement).toEqual({
      viewState: { scroll: 9 },
    });
  });

  it("a target set while an open tab is off screen wins over its older place until it is shown", () => {
    const older = { scroll: 9 };
    seed([{ path: "/a.ts", viewState: older }], "/a.ts");
    store.openTabFor(seeded(), "/a.ts", { line: 150 });
    // Leaving before the tab is shown reports the state it already had.
    store.captureViewStateFor(seeded(), "/a.ts", older);
    expect(store.activateTabFor(seeded(), "/a.ts")?.placement).toEqual({ line: 150 });
    vi.advanceTimersByTime(300);
    expect(sentEntry()).toMatchObject({ viewState: older, target: { line: 150 } });

    store.captureViewStateFor(seeded(), "/a.ts", { scroll: 20 });
    vi.advanceTimersByTime(300);
    expect(sentEntry()).toEqual({ path: "/a.ts", viewState: { scroll: 20 } });
  });

  it("a restored tab opens at the target it was saved with", () => {
    seed([{ path: "/a.ts", viewState: null, target: { line: 150 } }], "/a.ts");
    expect(store.activateTabFor(seeded(), "/a.ts")?.placement).toEqual({ line: 150 });
  });

  it("promotes a preview tab to persistent on a non-preview open", () => {
    seed([{ path: "/p.ts", viewState: null, preview: true }], "/p.ts");
    store.openTabFor(seeded(), "/p.ts");
    expect(store.openTabsFor(seeded())[0]?.preview).toBeFalsy();
  });

  it("activates an already-open tab, restoring its view state when no line is given", () => {
    seed([{ path: "/a.ts", viewState: { scroll: 9 } }], "/a.ts");
    const res = store.openTabFor(seeded(), "/a.ts");
    expect(res).toEqual({ path: "/a.ts", placement: { viewState: { scroll: 9 } } });
  });

  it("reveals an explicit line 1 in an already-open tab (a created file's whole diff)", () => {
    seed([{ path: "/new.ts", viewState: { scroll: 9 } }], "/new.ts");
    const res = store.openTabFor(seeded(), "/new.ts", { line: 1 });
    expect(res).toEqual({ path: "/new.ts", placement: { line: 1 } });
  });

  it("keeps a scratch buffer as a persistent tab, never a preview", () => {
    seed([], null);
    store.openTabFor(seeded(), "/tmp/Untitled-1", { preview: true, scratch: true });
    expect(store.openTabsFor(seeded())[0]).toMatchObject({ scratch: true });
    expect(store.openTabsFor(seeded())[0]?.preview).toBeFalsy();
  });

  it("keeps a plan out of agent file context while preserving it in the session snapshot", () => {
    seed([], null);
    store.openTabFor(seeded(), "agent-plan:1", { kind: "plan" });

    expect(store.openTabsFor(seeded())[0]).toMatchObject({ path: "agent-plan:1", kind: "plan" });
    expect(openEditorsPushes().at(-1)?.payload.editors).toEqual([]);

    vi.advanceTimersByTime(300);
    const changed = bridgeState.posted.find((message) => message.name === "sessionChanged");
    expect(changed?.payload.session).toEqual({
      active: "agent-plan:1",
      open: [{ path: "agent-plan:1", kind: "plan", viewState: null }],
      review: null,
    });
  });
});

describe("host edits", () => {
  const lastSnapshot = (): Record<string, unknown> | undefined =>
    bridgeState.posted.findLast((message) => message.name === "sessionChanged")?.payload;

  it("adds a tab without activating it when asked", () => {
    seed([{ path: "/a.ts", viewState: null }], "/a.ts");
    const fake = fakeSession("local", "sess-1");
    store.onHostEditorEdit<{ path: string }>(fake.client, "openFile", ({ path }) =>
      store.openTabFor(fake.client, path, { activate: false }),
    );
    fake.handlers.get("editor.openFile")?.({ path: "/plan.md", revision: 6 });
    vi.advanceTimersByTime(300);

    expect(lastSnapshot()).toMatchObject({
      basis: 6,
      session: { active: "/a.ts", open: [{ path: "/a.ts" }, { path: "/plan.md" }] },
    });
  });

  it("reports the edit with its revision as the snapshot's basis", () => {
    seed([], null);
    const fake = fakeSession("local", "sess-1");
    store.onHostEditorEdit<{ path: string }>(fake.client, "openOverlay", ({ path }) =>
      store.openTabFor(fake.client, path, { kind: "plan" }),
    );
    fake.handlers.get("editor.openOverlay")?.({ path: "agent-plan:1", revision: 5 });
    vi.advanceTimersByTime(300);

    expect(lastSnapshot()).toMatchObject({
      basis: 5,
      session: { active: "agent-plan:1", open: [{ path: "agent-plan:1", kind: "plan" }] },
    });
  });

  it("reports a host edit that changes nothing, so a refused snapshot is replaced", () => {
    seed([{ path: "/a.ts", viewState: null }], "/a.ts");
    const fake = fakeSession("local", "sess-1");
    store.onHostEditorEdit<{ path: string }>(fake.client, "closeTab", ({ path }) =>
      store.closeTabFor(fake.client, path),
    );
    fake.handlers.get("editor.closeTab")?.({ path: "/missing.ts", revision: 6 });
    vi.advanceTimersByTime(300);

    expect(lastSnapshot()).toMatchObject({ basis: 6, session: { active: "/a.ts" } });
  });

  it("advances the basis only once an asynchronous edit settles", async () => {
    seed([{ path: "/a.ts", viewState: null }], "/a.ts");
    const fake = fakeSession("local", "sess-1");
    const confirmed = Promise.withResolvers<void>();
    store.onHostEditorEdit<{ path: string }>(fake.client, "closeTab", () => confirmed.promise);
    const pending = fake.handlers.get("editor.closeTab")?.({ path: "/a.ts", revision: 7 });
    store.togglePinFor(fake.client, "/a.ts");
    vi.advanceTimersByTime(300);
    expect(lastSnapshot()).toMatchObject({ basis: 1 });
    expect(pending).toBeInstanceOf(Promise);

    confirmed.resolve();
    await pending;
    vi.advanceTimersByTime(300);
    expect(lastSnapshot()).toMatchObject({ basis: 7 });
    expect(store.editorSnapshotFor(fake.client)?.basis).toBe(7);
  });
});

describe("closeTab", () => {
  it("prefers the right neighbour as the next active tab", () => {
    seed(
      [
        { path: "/a.ts", viewState: null },
        { path: "/b.ts", viewState: null },
        { path: "/c.ts", viewState: null },
      ],
      "/b.ts",
    );
    const res = store.closeTabFor(seeded(), "/b.ts");
    expect(res?.disposed).toBe("/b.ts");
    expect(res?.next?.path).toBe("/c.ts");
    expect(paths()).toEqual(["/a.ts", "/c.ts"]);
  });

  it("falls back to the left neighbour when closing the last tab", () => {
    seed(
      [
        { path: "/a.ts", viewState: null },
        { path: "/b.ts", viewState: null },
      ],
      "/b.ts",
    );
    expect(store.closeTabFor(seeded(), "/b.ts")?.next?.path).toBe("/a.ts");
  });

  it("returns null next when the last open tab is closed", () => {
    seed([{ path: "/only.ts", viewState: null }], "/only.ts");
    expect(store.closeTabFor(seeded(), "/only.ts")).toEqual({ disposed: "/only.ts", next: null });
  });

  it("returns null for a tab that isn't open", () => {
    seed([{ path: "/a.ts", viewState: null }], "/a.ts");
    expect(store.closeTabFor(seeded(), "/missing.ts")).toBeNull();
  });
});

describe("closeMany", () => {
  it("never closes pinned tabs", () => {
    seed(
      [
        { path: "/pin.ts", viewState: null, pinned: true },
        { path: "/b.ts", viewState: null },
        { path: "/c.ts", viewState: null },
      ],
      "/c.ts",
    );
    const res = store.closeManyFor(seeded(), () => true);
    expect(res.disposed.sort()).toEqual(["/b.ts", "/c.ts"]);
    expect(paths()).toEqual(["/pin.ts"]);
    expect(res.next?.path).toBe("/pin.ts");
  });

  it("is a no-op when nothing matches", () => {
    seed([{ path: "/a.ts", viewState: null }], "/a.ts");
    expect(store.closeManyFor(seeded(), (e) => e.path === "/nope")).toEqual({
      disposed: [],
      next: null,
    });
  });
});

describe("togglePin", () => {
  it("pins a tab, sorting pinned tabs furthest-left and promoting a preview", () => {
    seed(
      [
        { path: "/a.ts", viewState: null },
        { path: "/b.ts", viewState: null, preview: true },
      ],
      "/a.ts",
    );
    store.togglePinFor(seeded(), "/b.ts");
    expect(paths()).toEqual(["/b.ts", "/a.ts"]);
    expect(store.openTabsFor(seeded())[0]).toMatchObject({ pinned: true });
    expect(store.openTabsFor(seeded())[0]?.preview).toBeFalsy();
    expect(store.activePathFor(seeded())).toBe("/a.ts");
  });

  it("unpins without touching preview", () => {
    seed([{ path: "/a.ts", viewState: null, pinned: true }], "/a.ts");
    store.togglePinFor(seeded(), "/a.ts");
    expect(store.openTabsFor(seeded())[0]?.pinned).toBeFalsy();
  });
});

describe("convertScratch", () => {
  it("renames the scratch tab in place, keeping its position", () => {
    seed(
      [
        { path: "/x.ts", viewState: null },
        { path: "/tmp/U1", viewState: null, scratch: true },
      ],
      "/tmp/U1",
    );
    const res = store.convertScratchFor(seeded(), "/tmp/U1", "/proj/real.ts");
    expect(res).toEqual({ path: "/proj/real.ts", placement: { line: 1 } });
    expect(paths()).toEqual(["/x.ts", "/proj/real.ts"]);
    expect(store.openTabsFor(seeded())[1]?.scratch).toBeFalsy();
  });

  it("drops the scratch and activates the existing tab when the save target is already open", () => {
    seed(
      [
        { path: "/proj/real.ts", viewState: { v: 1 } },
        { path: "/tmp/U1", viewState: null, scratch: true },
      ],
      "/tmp/U1",
    );
    const res = store.convertScratchFor(seeded(), "/tmp/U1", "/proj/real.ts");
    expect(res).toEqual({ path: "/proj/real.ts", placement: { viewState: { v: 1 } } });
    expect(paths()).toEqual(["/proj/real.ts"]);
  });

  it("returns null when the scratch tab isn't open", () => {
    seed([], null);
    expect(store.convertScratchFor(seeded(), "/tmp/U1", "/proj/real.ts")).toBeNull();
  });
});

describe("dropReviewTab", () => {
  it("removes the review tab and restores the fallback as active", () => {
    seed(
      [
        { path: "weavie-review:1", viewState: null },
        { path: "/a.ts", viewState: null },
      ],
      "weavie-review:1",
    );
    store.dropReviewTabFor(seeded(), "weavie-review:1", "/a.ts");
    expect(paths()).toEqual(["/a.ts"]);
    expect(store.activePathFor(seeded())).toBe("/a.ts");
  });
});

describe("captureViewState", () => {
  it("records view state without re-pushing the tab set (no structure change)", () => {
    seed([{ path: "/a.ts", viewState: null }], "/a.ts");
    store.captureViewStateFor(seeded(), "/a.ts", { scroll: 3 });
    expect(openEditorsPushes()).toHaveLength(0);
    // The data-only change still reaches the host as a debounced editor-session-changed.
    vi.advanceTimersByTime(300);
    const changed = bridgeState.posted.find((message) => message.name === "sessionChanged");
    const session = changed?.payload.session as
      | { open?: Array<{ viewState?: unknown }> }
      | undefined;
    expect(session?.open?.[0]?.viewState).toEqual({ scroll: 3 });
  });
});

describe("session ownership", () => {
  it("flushEditorSessionFor drains the exact owner after another session opens", () => {
    seed([], null, "sess-A");
    const first = seeded();
    store.openTabFor(seeded(), "/a.ts");
    seed([{ path: "/b.ts", viewState: null }], "/b.ts", "sess-B");
    bridgeState.posted.length = 0;

    store.flushEditorSessionFor(first);

    expect(bridgeState.posted.find((message) => message.name === "sessionChanged")).toMatchObject({
      backendId: "local",
      slot: "sess-A",
    });
  });

  it("keeps a pending debounced send on its owner when another session opens", () => {
    seed([], null, "sess-A");
    store.openTabFor(seeded(), "/a.ts"); // schedules a debounced send for sess-A
    seed([{ path: "/b.ts", viewState: null }], "/b.ts", "sess-B");
    vi.advanceTimersByTime(300);
    expect(bridgeState.posted.find((message) => message.name === "sessionChanged")).toMatchObject({
      backendId: "local",
      slot: "sess-A",
    });
  });

  it("keeps a debounced session update on its editor owner during cross-host selection", () => {
    seed([], null, "sess-remote", "remote:devbox");

    store.openTabFor(seeded(), "/remote/a.ts");
    vi.advanceTimersByTime(300);

    expect(bridgeState.posted.find((message) => message.name === "sessionChanged")).toMatchObject({
      backendId: "remote:devbox",
      slot: "sess-remote",
    });
  });
});

it("preserves the tab owner through metadata changes and retires it on close or kind replacement", () => {
  seed([], null);
  const session = seeded();
  store.openTabFor(seeded(), "https://example.test", { kind: "web", preview: true });
  const first = store.activeTabFor(session)!;
  store.captureViewStateFor(session, first.entry.path, { reading: 12 });
  store.togglePinFor(session, first.entry.path);
  expect(store.activeTabFor(session)).toBe(first);
  expect(first.signal.aborted).toBe(false);
  store.openTabFor(seeded(), first.entry.path, { kind: "source" });
  const replacement = store.activeTabFor(session)!;
  expect(replacement).not.toBe(first);
  expect(first.signal.aborted).toBe(true);
  expect(store.openTabsFor(seeded())).toHaveLength(1);
  expect(replacement.entry.kind).toBe("source");
  store.closeTabFor(session, replacement.entry.path);
  store.openTabFor(seeded(), replacement.entry.path, { kind: "source" });
  expect(store.activeTabFor(session)).not.toBe(replacement);
  expect(replacement.signal.aborted).toBe(true);
});

it("closing a captured batch never adopts tabs opened or reopened during its confirmation", async () => {
  const { createTabActions } = await import("./tab-actions");
  seed(
    [
      { path: "/scratch", scratch: true, viewState: null },
      { path: "/old", viewState: null },
    ],
    "/scratch",
  );
  const session = seeded();
  let confirm!: (accepted: boolean) => void;
  const pending = new Promise<boolean>((resolve) => {
    confirm = resolve;
  });
  const present = vi.fn();
  const release = vi.fn();
  const actions = createTabActions({
    depart: () => {},
    present,
    capture: () => {},
    content: () => "unsaved",
    release,
    confirmDiscard: () => pending,
  });
  const captured = actions.capture(session, undefined);
  const closing = captured.closeAll();
  store.closeTabFor(session, "/old");
  store.openTabFor(session, "/old", {});
  const reopened = store.activeTabFor(session)!;
  store.openTabFor(session, "/new", {});
  confirm(true);
  await closing;
  expect(store.openTabsFor(session).map((entry) => entry.path)).toEqual(["/old", "/new"]);
  expect(reopened.signal.aborted).toBe(false);
  expect(release).toHaveBeenCalledOnce();
  expect(present).not.toHaveBeenCalled();
});

it("a tab menu retains its owner across selection and rejects pinning a reopened resource", () => {
  seed(
    [
      { path: "/a", viewState: null },
      { path: "/b", viewState: null },
    ],
    "/a",
  );
  const session = seeded();
  const first = store.activeTabFor(session)!;
  store.activateTabFor(session, "/b");
  first.assertLive();
  store.closeTabFor(session, "/a");
  store.openTabFor(session, "/a", {});
  expect(() => first.assertLive()).toThrow("closed");
});
