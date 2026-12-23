import { createSignal } from "solid-js";
import { beforeEach, describe, expect, it, onTestFinished, vi } from "vitest";
import type { ClientSession, HostConnection, SessionRun, SessionRunProgress } from "../bridge";
import type { SessionCatalogEntry } from "../messaging/host-connection";
import type { RailSession } from "./session-store";

vi.mock("solid-js", () => import(["solid-js", "dist/solid.js"].join("/")));

// NOTE: the store's session views (`sessions`, `railSessions`, `remoteAgentRows`) are module-scope Solid
// memos, exercised here by delivering catalogs and reading them back. What this env can't reach is the app's
// side of a switch (focus, panes, the host round-trip) — that lives in the Playwright suite
// (e2e/functional/session.spec.ts).

const harness = vi.hoisted(() => ({
  hostInstallers: [] as Array<(connection: HostConnection) => undefined | (() => void)>,
  // Backends whose connection is down: their catalog is emptied without a session having left.
  disconnected: new Set<string>(),
  sessionInstallers: [] as Array<(session: ClientSession) => undefined | (() => void)>,
  connections: new Map<
    string,
    {
      connection: HostConnection;
      catalogs: Array<(catalog: SessionCatalogEntry[]) => void>;
    }
  >(),
  sessions: new Map<
    string,
    {
      client: ClientSession;
      status?: (payload: { status: string }) => void;
      activity?: (payload: { activity: string | null }) => void;
      run?: (payload: {
        run: SessionRun | null;
        progress: SessionRunProgress | null;
        problem: string;
      }) => void;
    }
  >(),
  selectionListeners: [] as Array<(session: ClientSession | null) => void>,
  setSelected: (_session: ClientSession | null): void => {},
  published: [] as string[],
  setFocused: (_focused: boolean): void => {},
}));

vi.stubGlobal("window", { sessionStorage: {} });

vi.mock("./window-state", () => {
  const [focused, setFocused] = createSignal(true);
  harness.setFocused = setFocused;
  return { windowFocused: focused };
});

vi.mock("../bridge", () => {
  const [selectedSession, setSelected] = createSignal<ClientSession | null>(null);
  harness.setSelected = (session) => {
    setSelected(session);
    for (const listener of harness.selectionListeners) {
      listener(session);
    }
  };
  return {
    backendName: (id: string) => id,
    backendPhase: () => "online",
    connectBackend: () => {},
    connectedBackends: () =>
      [...harness.connections.keys()].map((id) => ({
        id,
        name: id,
        isLocal: id === "local",
      })),
    disconnectBackend: () => {},
    hostConnection: (id: string) => connection(id).connection,
    isSelected: (session: ClientSession) => selectedSession() === session,
    log: () => {},
    onBackendDisconnected: () => () => {},
    onBackendPhase: () => () => {},
    onSelectedSession: (listener: (session: ClientSession | null) => void) => {
      harness.selectionListeners.push(listener);
      listener(selectedSession());
      return () => {};
    },
    registerHostFeature: (installer: (connection: HostConnection) => undefined | (() => void)) => {
      harness.hostInstallers.push(installer);
      return () => {};
    },
    registerHomeFeature: (installer: (connection: HostConnection) => undefined | (() => void)) => {
      harness.hostInstallers.push((connection) =>
        connection.isLocal ? installer(connection) : undefined,
      );
      return () => {};
    },
    registerSessionFeature: (installer: (session: ClientSession) => undefined | (() => void)) => {
      harness.sessionInstallers.push(installer);
      return () => {};
    },
    registerViewFeature: (installer: (session: ClientSession) => () => void) => {
      let cleanup = (): void => {};
      harness.selectionListeners.push((session) => {
        cleanup();
        cleanup = session === null ? () => {} : installer(session);
      });
      return () => {};
    },
    LOCAL_BACKEND_ID: "local",
  };
});

const store = await import("./session-store");

function connection(backendId: string): {
  connection: HostConnection;
  catalogs: Array<(catalog: SessionCatalogEntry[]) => void>;
} {
  const existing = harness.connections.get(backendId);
  if (existing !== undefined) {
    return existing;
  }
  const catalogs: Array<(catalog: SessionCatalogEntry[]) => void> = [];
  const created = {
    connection: {
      id: backendId,
      isLocal: backendId === "local",
      onCatalog: (handler: (catalog: SessionCatalogEntry[]) => void) => {
        catalogs.push(handler);
        return () => {};
      },
      session: (address: { slot: string }) =>
        harness.sessions.get(`${backendId}\u0000${address.slot}`)?.client,
      onHello: () => () => {},
      get currentHello() {
        return harness.disconnected.has(backendId) ? null : {};
      },
      host: {
        feature: () => ({
          on: () => () => {},
          publish: () => {},
        }),
      },
    } as unknown as HostConnection,
    catalogs,
  };
  harness.connections.set(backendId, created);
  for (const installer of harness.hostInstallers) {
    installer(created.connection);
  }
  return created;
}

function session(
  backendId: string,
  slot: string,
): {
  client: ClientSession;
  status?: (payload: { status: string }) => void;
  activity?: (payload: { activity: string | null }) => void;
  run?: (payload: {
    run: SessionRun | null;
    progress: SessionRunProgress | null;
    problem: string;
  }) => void;
} {
  const key = `${backendId}\u0000${slot}`;
  const existing = harness.sessions.get(key);
  if (existing !== undefined) {
    return existing;
  }
  const created = {} as {
    client: ClientSession;
    status?: (payload: { status: string }) => void;
    activity?: (payload: { activity: string | null }) => void;
    run?: (payload: {
      run: SessionRun | null;
      progress: SessionRunProgress | null;
      problem: string;
    }) => void;
  };
  created.client = {
    connection: connection(backendId).connection,
    address: { slot, incarnation: `${slot}-incarnation` },
    feature: (feature: string) => ({
      on: (name: string, handler: (payload: unknown) => void) => {
        if (feature === "status" && name === "changed") {
          created.status = handler as (payload: { status: string }) => void;
        } else if (feature === "status" && name === "activity") {
          created.activity = handler as (payload: { activity: string | null }) => void;
        } else if (feature === "status" && name === "run") {
          created.run = handler as (payload: {
            run: SessionRun | null;
            progress: SessionRunProgress | null;
            problem: string;
          }) => void;
        }
        return () => {};
      },
      publish: (name: string) => harness.published.push(`${slot}:${feature}.${name}`),
    }),
  } as unknown as ClientSession;
  harness.sessions.set(key, created);
  for (const installer of harness.sessionInstallers) {
    installer(created.client);
  }
  return created;
}

function deliverCatalog(
  backendId: string,
  slots: string[],
  parked: readonly string[] = [],
  unseen: readonly string[] = [],
): void {
  const catalog = slots.map(
    (slot) =>
      ({
        id: slot,
        label: slot,
        address: { slot, incarnation: `${slot}-incarnation` },
        loaded: !parked.includes(slot),
        providerId: "claude",
        status: "starting",
        title: slot,
        branch: slot,
        branchTitle: slot,
        agentSurface: "terminal",
        agentInputProtocol: 0,
        lastActiveAt: null,
        unseen: unseen.includes(slot),
        reloadRequired: null,
        external: false,
        // A slot named `infra/…` lives in the infra repo; every other slot in the home repo.
        repo: slot.startsWith("infra/") ? "/code/infra" : "/code/repo",
        repoLabel: slot.startsWith("infra/") ? "infra" : "repo",
      }) as SessionCatalogEntry,
  );
  for (const handler of connection(backendId).catalogs) {
    handler(catalog);
  }
}

const deliverStatus = (backendId: string, slot: string, status: string): void =>
  session(backendId, slot).status?.({ status });

beforeEach(() => {
  const primary = session("local", "main");
  harness.setSelected(primary.client);
  deliverCatalog("local", ["main"]);
  deliverStatus("local", "main", "starting");
});

describe("rail order", () => {
  it("lists loaded before parked and local before remote, keeping each catalog's order", () => {
    deliverCatalog("remote:order", ["r1", "r2"], ["r2"]);
    deliverCatalog("local", ["main", "l2"], ["l2"]);
    const order = store
      .railSessions()
      .filter((s) => s.backendId === "local" || s.backendId === "remote:order")
      .map((s) => `${s.backendId}/${s.id}`);
    expect(order).toEqual(["local/main", "remote:order/r1", "local/l2", "remote:order/r2"]);
  });
});

describe("repo labels", () => {
  const labels = () =>
    store
      .sessions()
      .filter((s) => s.backendId === "local")
      .map((s) => s.repoLabel);

  it("label every chip once a backend's sessions span repos, and none while they share one", () => {
    deliverCatalog("local", ["main", "feature"]);
    expect(labels()).toEqual(["", ""]);
    deliverCatalog("local", ["main", "infra/deploy"]);
    expect(labels()).toEqual(["repo", "infra"]);
  });
});

describe("session activity", () => {
  it("patches the owning chip and survives a catalog re-push", () => {
    session("local", "main").activity?.({ activity: "running pnpm test" });
    deliverCatalog("local", ["main"]);
    expect(store.sessions().find((s) => s.id === "main")?.activity).toBe("running pnpm test");
  });
});

describe("session run", () => {
  it("patches the owning chip, survives a catalog re-push, and clears when the run ends", () => {
    const run: SessionRun = {
      id: "r-1",
      workflow: "basic-task",
      stage: "pr",
      state: "needsAnswer",
      reason: "",
      agent: "",
    };
    session("local", "main").run?.({ run, progress: null, problem: "" });
    deliverCatalog("local", ["main"]);
    expect(store.sessions().find((s) => s.id === "main")?.run).toEqual(run);
    session("local", "main").run?.({ run: null, progress: null, problem: "" });
    expect(store.sessions().find((s) => s.id === "main")?.run).toBeNull();
  });

  it("keeps a finished run's progress, with no live run, until the next run's arrives", () => {
    const done: SessionRunProgress = {
      run: "r-1",
      workflow: "basic-task",
      ended: "done",
      blocks: [{ stage: "change", state: "done", outcome: "Fixed it.", visit: 1, tasks: [] }],
    };
    session("local", "main").run?.({ run: null, progress: done, problem: "" });
    deliverCatalog("local", ["main"]);
    const main = () => store.sessions().find((s) => s.id === "main");
    expect([main()?.run, main()?.runProgress]).toEqual([null, done]);

    const next: SessionRunProgress = { ...done, run: "r-2", ended: "", blocks: [] };
    session("local", "main").run?.({ run: null, progress: next, problem: "" });
    expect(main()?.runProgress).toEqual(next);
  });

  it("answers sessionInfo only for the session that owns it", () => {
    const run: SessionRun = {
      id: "r-1",
      workflow: "basic-task",
      stage: "pr",
      state: "working",
      reason: "",
      agent: "",
    };
    session("local", "other");
    deliverCatalog("local", ["main", "other"]);
    session("local", "main").run?.({ run, progress: null, problem: "" });
    expect(store.sessionInfo(session("local", "main").client)?.run).toEqual(run);
    expect(store.sessionInfo(session("local", "other").client)?.run).toBeNull();
    expect(store.sessionInfo(null)).toBeUndefined();
    session("local", "main").run?.({ run: null, progress: null, problem: "" });
  });
});

describe("unseen finished turns", () => {
  const unseenOf = (id: string) => store.sessions().find((s) => s.id === id)?.unseen;

  it("marks the watched session seen and never shows it unseen, leaving background ones flagged", () => {
    harness.published.length = 0;
    session("local", "bg");
    deliverCatalog("local", ["main", "bg"], [], ["main", "bg"]);
    expect(harness.published).toEqual(["main:attention.seen"]);
    expect(unseenOf("main")).toBe(false);
    expect(unseenOf("bg")).toBe(true);
  });

  it("waits until the window is focused to mark the selected session seen", () => {
    harness.published.length = 0;
    harness.setFocused(false);
    deliverCatalog("local", ["main"], [], ["main"]);
    expect(harness.published).toEqual([]);
    harness.setFocused(true);
    expect(harness.published).toEqual(["main:attention.seen"]);
  });
});

describe("selected session status", () => {
  it("adopts the selected session's status", () => {
    deliverStatus("local", "main", "working");
    expect(store.sessionInfo(session("local", "main").client)?.status).toBe("working");
  });

  it("retains background status without leaking it into the selected session", () => {
    deliverStatus("local", "main", "working");
    session("remote:r", "feature");
    deliverCatalog("remote:r", ["feature"]);
    deliverStatus("remote:r", "feature", "idle");
    expect(store.sessionInfo(session("local", "main").client)?.status).toBe("working");
  });

  it("adopts the waiting status (idle but resuming on a scheduled task)", () => {
    deliverStatus("local", "main", "waiting");
    expect(store.sessionInfo(session("local", "main").client)?.status).toBe("waiting");
  });
});

const chip = (id: string, active: boolean): RailSession => ({
  owner: null,
  id,
  label: id,
  active,
  loaded: true,
  providerId: "claude",
  agentSurface: "terminal",
  agentInputProtocol: 0,
  status: "idle",
  title: id,
  branch: id,
  branchTitle: id,
  activity: null,
  run: null,
  runProgress: null,
  workflowProblem: "",
  lastActiveAt: null,
  unseen: false,
  reloadRequired: null,
  external: false,
  repo: "/code/repo",
  repoLabel: "",
  backendId: "local",
  locationName: "default",
  isLocal: true,
  pending: false,
  offline: false,
});

describe("session drafts", () => {
  const drafts = (): string[] => {
    const cleared: string[] = [];
    onTestFinished(() => {
      vi.stubGlobal("window", { sessionStorage: {} });
    });
    vi.stubGlobal("window", {
      sessionStorage: Object.create(
        { removeItem: (key: string) => cleared.push(key) },
        {
          "weavie-session-draft:composer:drafts:gone": { value: "x", enumerable: true },
          "weavie-session-draft:composer:drafts:kept": { value: "x", enumerable: true },
        },
      ),
    });
    return cleared;
  };

  it("survive the empty catalog of a disconnect, and go with their slot, the last one included", () => {
    const cleared = drafts();
    onTestFinished(() => harness.disconnected.clear());
    deliverCatalog("drafts", ["gone", "kept"]);
    harness.disconnected.add("drafts");
    deliverCatalog("drafts", []);
    expect(cleared).toEqual([]);
    harness.disconnected.clear();
    deliverCatalog("drafts", ["gone", "kept"]);
    deliverCatalog("drafts", ["kept"]);
    expect(cleared).toEqual(["weavie-session-draft:composer:drafts:gone"]);
    deliverCatalog("drafts", []);
    expect(cleared).toEqual([
      "weavie-session-draft:composer:drafts:gone",
      "weavie-session-draft:composer:drafts:kept",
    ]);
  });
});

describe("stepRailTarget", () => {
  it("returns null when there's nothing to move to", () => {
    expect(store.stepRailTarget([], 1)).toBeNull();
    expect(store.stepRailTarget([], -1)).toBeNull();
    // A lone active chip has no sibling to cycle to, so the keystroke falls through.
    expect(store.stepRailTarget([chip("a", true)], 1)).toBeNull();
    expect(store.stepRailTarget([chip("a", true)], -1)).toBeNull();
  });

  it("steps to the next/prev chip from the active one, wrapping the ends", () => {
    const list = [chip("a", false), chip("b", true), chip("c", false)];
    expect(store.stepRailTarget(list, 1)?.id).toBe("c");
    expect(store.stepRailTarget(list, -1)?.id).toBe("a");
    expect(store.stepRailTarget([chip("a", true), chip("b", false)], -1)?.id).toBe("b");
    expect(store.stepRailTarget([chip("a", false), chip("b", true)], 1)?.id).toBe("a");
  });

  // The regression: after deleting the focused session the page can be left with no active rail chip. Cycling
  // must then recover focus to the near end (first for next, last for prev) rather than dead-key.
  it("recovers focus to the near end when no chip is active", () => {
    expect(store.stepRailTarget([chip("a", false)], 1)?.id).toBe("a");
    expect(store.stepRailTarget([chip("a", false)], -1)?.id).toBe("a");
    const list = [chip("a", false), chip("b", false), chip("c", false)];
    expect(store.stepRailTarget(list, 1)?.id).toBe("a");
    expect(store.stepRailTarget(list, -1)?.id).toBe("c");
  });

  // The double-press: with the highlight off the cycle list (a switch to a dormant chip mid-flight), the step
  // used to start at the near end — handing back the session already on screen, or stepping away from it
  // backwards. It starts at the session on screen instead, so every press moves one chip the way it was asked.
  it("steps from the session on screen when no chip is highlighted", () => {
    const onScreen = { ...chip("main", false), owner: session("local", "main").client };
    expect(store.stepRailTarget([onScreen, chip("b", false), chip("c", false)], 1)?.id).toBe("b");
    expect(store.stepRailTarget([chip("b", false), onScreen, chip("c", false)], 1)?.id).toBe("c");
    expect(store.stepRailTarget([chip("b", false), onScreen, chip("c", false)], -1)?.id).toBe("b");
    expect(store.stepRailTarget([chip("b", false), chip("c", false), onScreen], 1)?.id).toBe("b");
    expect(store.stepRailTarget([onScreen], 1)).toBeNull();
    expect(store.stepRailTarget([onScreen], -1)).toBeNull();
  });
});

describe("beginSessionSelection", () => {
  it("drops the optimistic highlight when its switch settles, leaving a newer one alone", () => {
    deliverCatalog("local", ["main", "second", "third"]);
    const endSecond = store.beginSessionSelection("local", "second");
    expect(store.railSessions().find((s) => s.active)?.id).toBe("second");

    const endThird = store.beginSessionSelection("local", "third");
    endSecond();
    expect(store.railSessions().find((s) => s.active)?.id).toBe("third");

    endThird();
    expect(store.railSessions().find((s) => s.active)?.id).toBe("main");
  });
});
