import { beforeEach, expect, it, vi } from "vitest";
import type { HostConnection } from "../bridge";
import type { DesktopUpdate } from "./desktop-update-store";

vi.mock("solid-js", () => import(["solid-js", "dist/solid.js"].join("/")));

const bridge = vi.hoisted(() => ({
  installers: [] as Array<(connection: HostConnection) => undefined | (() => void)>,
  publish: vi.fn(),
  request: vi.fn(),
}));
vi.mock("../bridge", () => ({
  LOCAL_BACKEND_ID: "local",
  backendName: (id: string) => id.replace("remote:", ""),
  isBrowserHostedShell: () => false,
  homeFeature: () => bridge,
  registerHostFeature: (installer: (connection: HostConnection) => undefined | (() => void)) =>
    void bridge.installers.push(installer),
}));
const commands = vi.hoisted(() => new Map<string, (args?: unknown) => unknown>());
vi.mock("../commands/registry", () => ({
  registerCommand: (id: string, run: (args?: unknown) => unknown) => void commands.set(id, run),
}));
vi.mock("../commands/context", () => ({ setContext: vi.fn() }));
vi.mock("../notify/notify", () => ({ notify: vi.fn() }));

const store = await import("./desktop-update-store");
const { updateRestartRequest } = await import("./update-store");

const idle: DesktopUpdate = {
  installed: { version: "0.1.1", build: 104 },
  mode: "ask",
  channel: "stable",
  blocked: null,
  work: "idle",
  checked: true,
  available: null,
  ready: null,
  held: null,
  servers: [],
  failure: null,
  onQuit: false,
};
const next = { version: "0.1.2", build: 107 };

beforeEach(() => vi.resetAllMocks());

it.each<[Partial<DesktopUpdate>, string, "update" | "failed" | undefined]>([
  [{}, "Up to date", undefined],
  [{ checked: false }, "Not checked yet", undefined],
  [{ checked: false, mode: "off" }, "Automatic updates off", undefined],
  [{ work: "checking" }, "Checking for updates", undefined],
  [{ available: next }, "Update available", "update"],
  [{ available: next, work: "downloading" }, "Downloading update", undefined],
  [{ available: next, failure: "offline" }, "Update failed", "failed"],
  [{ failure: "offline" }, "Check failed", undefined],
  [{ available: next, ready: next }, "Update ready", "update"],
  [{ available: next, ready: next, failure: "offline" }, "Update ready", "update"],
  [{ available: next, ready: next, work: "downloading" }, "Update ready", "update"],
  [{ ready: next, onQuit: true }, "Installs on next restart", "update"],
  [{ ready: next, mode: "always" }, "Installs on next restart", "update"],
  [{ ready: next, work: "preparing" }, "Preparing restart", "update"],
  [{ held: next }, "Update waiting", undefined],
])("names the state %o and stands out only when there is something to act on", (change, title, attention) => {
  const state = { ...idle, ...change };
  expect(store.desktopUpdateTitle(state)).toBe(title);
  expect(store.desktopUpdateAttention(state)).toBe(attention);
});

it("names the servers only for a build that waits for them", () => {
  const waitsFor = (change: Partial<DesktopUpdate>) =>
    store.desktopUpdateWaitsFor({ ...idle, servers: ["devbox"], ...change });
  expect(waitsFor({ held: next })).toEqual(["devbox"]);
  expect(waitsFor({})).toEqual([]);
  expect(waitsFor({ held: next, available: next })).toEqual([]);
  expect(waitsFor({ held: next, ready: next })).toEqual([]);
});

it("reports a server's build while it has loaded sessions, keeping it over a dropped connection", () => {
  let catalog: (sessions: Array<{ loaded: boolean }>) => void = () => {};
  const connection = {
    id: "remote:devbox",
    isLocal: false,
    currentHello: { buildNumber: "0.1.3.106" } as { buildNumber: string } | null,
    onCatalog: (listener: typeof catalog) => {
      catalog = listener;
      return () => {};
    },
  };
  // The store under test registers after the runner's update-store, which it imports.
  const removed = bridge.installers.at(-1)?.(connection as never);
  const reported = () => bridge.publish.mock.calls.map(([, server]) => server.build);

  catalog([{ loaded: false }, { loaded: true }]);
  connection.currentHello = null;
  catalog([]);
  expect(reported()).toEqual([106]);
  expect(bridge.publish).toHaveBeenCalledWith("server", {
    server: "remote:devbox",
    name: "devbox",
    build: 106,
  });

  connection.currentHello = { buildNumber: "0.1.3.108" };
  catalog([{ loaded: true }]);
  catalog([{ loaded: false }]);
  removed?.();
  expect(reported()).toEqual([106, 108, null, null]);
});

it("asks again when the update or the work it would end changed since the user confirmed", async () => {
  bridge.request.mockResolvedValueOnce({ state: { ...idle, ready: next }, outcome: null });
  store.startDesktopUpdates();
  await vi.waitFor(() => expect(store.desktopUpdate()).not.toBeNull());
  const risk = { window: "weavie", session: "main", reason: "terminal" };
  const newer = { version: "0.1.3", build: 108 };
  bridge.request
    .mockResolvedValueOnce({ restarting: false, target: next, risks: [risk] })
    .mockResolvedValueOnce({ restarting: false, target: newer, risks: [] })
    .mockResolvedValueOnce({ restarting: true, target: newer, risks: [] });

  store.setDesktopUpdateOpen(true);
  const restarted = commands.get("weavie.desktop.restartToUpdate")?.();
  await vi.waitFor(() => expect(updateRestartRequest()?.title).toBe("Update to 0.1.2.107?"));
  expect(store.desktopUpdateOpen()).toBe(false);
  expect(updateRestartRequest()?.ending()).toEqual(["weavie · main: terminal open"]);
  updateRestartRequest()?.settle(true);
  await vi.waitFor(() => expect(updateRestartRequest()?.title).toBe("Update to 0.1.3.108?"));
  updateRestartRequest()?.settle(true);

  expect(await restarted).toBe(true);
  expect(bridge.request.mock.calls.slice(1)).toEqual([
    ["restart", { build: 107, accepted: [] }],
    ["restart", { build: 107, accepted: [risk] }],
    ["restart", { build: 108, accepted: [] }],
  ]);
});
