import { createSignal } from "solid-js";
import { beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("solid-js", () => import(["solid-js", "dist/solid.js"].join("/")));
const [windowFocused, setWindowFocused] = createSignal(false);
vi.mock("../chrome/window-state", () => ({ windowFocused }));

const state = vi.hoisted(() => ({
  browserShell: false,
  activation: undefined as ((payload: unknown) => void) | undefined,
}));
const request = vi.hoisted(() => vi.fn());
const dispatchCommand = vi.hoisted(() => vi.fn());
const notify = vi.hoisted(() => vi.fn());

vi.mock("../bridge", () => ({
  hostConnection: () => ({
    host: {
      feature: () => ({
        request,
        on: (_name: string, handler: (payload: unknown) => void) => {
          state.activation = handler;
          return () => {};
        },
      }),
    },
  }),
  isBrowserHostedShell: () => state.browserShell,
  LOCAL_BACKEND_ID: "local",
  registerHomeFeature: (register: (connection: unknown) => void) =>
    register({
      host: {
        feature: () => ({
          request,
          on: (_name: string, handler: (payload: unknown) => void) => {
            state.activation = handler;
            return () => {};
          },
        }),
      },
    }),
}));
vi.mock("../commands/registry", () => ({ dispatchCommand }));
vi.mock("../commands/types", () => ({ CommandIds: { focusSession: "weavie.session.focus" } }));
vi.mock("../notify/notify", () => ({ notify }));

const focused = vi.fn();
vi.stubGlobal("document", { title: "Weavie" });
vi.stubGlobal("window", { isSecureContext: true, focus: focused });
const storage = new Map<string, string>();
vi.stubGlobal("localStorage", {
  getItem: (key: string) => storage.get(key) ?? null,
  setItem: (key: string, value: string) => storage.set(key, value),
  removeItem: (key: string) => storage.delete(key),
});
const requestLock = vi.fn(
  async (_key: string, _options: LockOptions, run: (lock: object) => unknown) => run({}),
);
vi.stubGlobal("navigator", { locks: { request: requestLock } });

class FakeNotification {
  static permission: NotificationPermission = "granted";
  static readonly instances: FakeNotification[] = [];
  static readonly requestPermission = vi.fn();

  readonly close = vi.fn();
  onclick: (() => void) | null = null;

  constructor(
    readonly title: string,
    readonly options: NotificationOptions,
  ) {
    FakeNotification.instances.push(this);
  }
}
vi.stubGlobal("Notification", FakeNotification);

const { presentOsNotification } = await import("./presenter");

const event = {
  backendId: "runner-a",
  slot: "feature-a",
  incarnation: "incarnation-a",
  label: "Feature A",
  kind: "needsInput" as const,
  body: "Needs your input.",
};

beforeEach(() => {
  storage.clear();
  setWindowFocused(true);
  setWindowFocused(false);
  state.browserShell = false;
  request.mockReset();
  dispatchCommand.mockReset();
  notify.mockReset();
  focused.mockReset();
  FakeNotification.instances.length = 0;
  FakeNotification.permission = "granted";
});

describe("OS notification presenter", () => {
  it("admits one native notification across sessions until the window regains focus", async () => {
    const permission = Promise.withResolvers<{ permission: string }>();
    request.mockReturnValueOnce(permission.promise).mockResolvedValue({ shown: true });
    const other = { ...event, backendId: "local", slot: "other" };

    presentOsNotification(event);
    presentOsNotification(other);
    expect(request).toHaveBeenCalledTimes(1);

    permission.resolve({ permission: "granted" });
    await vi.waitFor(() => expect(request).toHaveBeenCalledTimes(2));
    presentOsNotification(other);
    expect(request).toHaveBeenCalledTimes(2);

    setWindowFocused(true);
    setWindowFocused(false);
    request.mockResolvedValueOnce({ permission: "granted" });
    presentOsNotification(other);
    await vi.waitFor(() =>
      expect(request).toHaveBeenLastCalledWith(
        "show",
        expect.objectContaining({ backendId: "local" }),
      ),
    );
  });

  it("can deliver during the same absence after the notification service recovers", async () => {
    request.mockResolvedValueOnce({ permission: "unavailable" });
    presentOsNotification(event);
    await vi.waitFor(() =>
      expect(notify).toHaveBeenCalledWith(
        "error",
        expect.stringContaining("no native notification service"),
        "attention-os-error",
      ),
    );

    request.mockResolvedValueOnce({ permission: "granted" }).mockResolvedValueOnce({ shown: true });
    presentOsNotification({ ...event, label: "After recovery" });
    await vi.waitFor(() =>
      expect(request).toHaveBeenLastCalledWith(
        "show",
        expect.objectContaining({ label: "After recovery" }),
      ),
    );
  });

  it("keeps the reservation when delivery was submitted but its reply was lost", async () => {
    request
      .mockResolvedValueOnce({ permission: "granted" })
      .mockRejectedValueOnce(new Error("Lost reply"));
    presentOsNotification(event);
    await vi.waitFor(() => expect(notify).toHaveBeenCalledOnce());
    presentOsNotification({ ...event });
    expect(request).toHaveBeenCalledTimes(2);
  });

  it("keeps a newer reservation when an earlier permission check fails", async () => {
    const pending = Promise.withResolvers<never>();
    request
      .mockReturnValueOnce(pending.promise)
      .mockResolvedValueOnce({ permission: "granted" })
      .mockResolvedValueOnce({ shown: true });
    presentOsNotification(event);
    setWindowFocused(true);
    setWindowFocused(false);
    presentOsNotification({ ...event });
    pending.reject(new Error("Disconnected"));
    await vi.waitFor(() => expect(notify).toHaveBeenCalledOnce());
    presentOsNotification({ ...event });
    expect(request).toHaveBeenCalledTimes(3);
  });

  it("discards a delayed native permission reply after the user returns and leaves again", async () => {
    const permission = Promise.withResolvers<{ permission: string }>();
    request.mockReturnValueOnce(permission.promise);
    presentOsNotification(event);
    setWindowFocused(true);
    setWindowFocused(false);
    permission.resolve({ permission: "granted" });
    await permission.promise;
    expect(request).toHaveBeenCalledTimes(1);
  });

  it("uses the local native host while preserving the remote session's exact address", async () => {
    request.mockImplementation(async (name: string) =>
      name === "permission" ? { permission: "granted" } : { shown: true },
    );

    presentOsNotification(event);

    await vi.waitFor(() => expect(request).toHaveBeenCalledTimes(2));
    expect(request).toHaveBeenNthCalledWith(1, "permission", {});
    expect(request).toHaveBeenNthCalledWith(2, "show", {
      backendId: "runner-a",
      address: { slot: "feature-a", incarnation: "incarnation-a" },
      label: "Feature A",
      kind: "needsInput",
    });
  });

  it("focuses the exact backend and incarnation from a native activation", () => {
    state.activation?.({
      backendId: "runner-b",
      address: { slot: "feature-b", incarnation: "incarnation-b" },
    });

    expect(dispatchCommand).toHaveBeenCalledWith("weavie.session.focus", {
      id: "feature-b",
      backendId: "runner-b",
      incarnation: "incarnation-b",
    });
  });

  it("uses the canonical body and exact incarnation for browser notifications", () => {
    state.browserShell = true;

    presentOsNotification(event);

    expect(FakeNotification.instances).toHaveLength(1);
    const notification = FakeNotification.instances[0];
    expect(notification?.title).toBe("Feature A");
    expect(notification?.options).toMatchObject({
      body: "Needs your input.",
      tag: "runner-a:feature-a",
      silent: true,
      renotify: true,
    });
    notification?.onclick?.();
    expect(focused).toHaveBeenCalledOnce();
    expect(dispatchCommand).toHaveBeenCalledWith("weavie.session.focus", {
      id: "feature-a",
      backendId: "runner-a",
      incarnation: "incarnation-a",
    });
    expect(notification?.close).toHaveBeenCalledOnce();
  });

  it("shows a browser notification once per absence", () => {
    state.browserShell = true;
    presentOsNotification(event);
    presentOsNotification({ ...event, kind: "turnComplete" });
    expect(FakeNotification.instances).toHaveLength(1);

    setWindowFocused(true);
    setWindowFocused(false);
    presentOsNotification(event);
    expect(FakeNotification.instances).toHaveLength(2);
  });

  it("discards a browser delivery queued before a return and a second departure", async () => {
    state.browserShell = true;
    const grant = Promise.withResolvers<void>();
    requestLock.mockImplementationOnce(async (_key, _options, run) => {
      await grant.promise;
      return run({});
    });

    presentOsNotification(event);
    setWindowFocused(true);
    setWindowFocused(false);
    grant.resolve();
    await grant.promise;
    expect(FakeNotification.instances).toHaveLength(0);

    presentOsNotification({ ...event, label: "New turn" });
    expect(FakeNotification.instances.map((notification) => notification.title)).toEqual([
      "New turn",
    ]);
  });
});
