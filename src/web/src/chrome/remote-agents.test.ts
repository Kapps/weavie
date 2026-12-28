import { beforeEach, describe, expect, it, vi } from "vitest";

const calls = vi.hoisted(() => ({
  connected: [] as Array<{ id: string; name: string; isLocal: boolean }>,
  resolvers: new Map<string, (signal: AbortSignal) => Promise<string | null>>(),
  log: [] as string[],
  answers: {} as Record<string, unknown>,
  phase: "unopened",
  recheckedPhase: "unopened",
}));
vi.mock("../bridge", () => ({
  backendPhase: () => calls.phase,
  backendSettled: async () => {},
  connectBackend: (
    id: string,
    name: string,
    resolve: (signal: AbortSignal) => Promise<string | null>,
  ) => {
    if (calls.connected.some((backend) => backend.id === id)) return;
    calls.connected.push({ id, name, isLocal: false });
    calls.resolvers.set(id, resolve);
    calls.log.push(`connect ${id}`);
  },
  connectedBackends: () => calls.connected,
  disconnectBackend: (id: string) => {
    calls.connected.splice(0, 99, ...calls.connected.filter((backend) => backend.id !== id));
    calls.log.push(`disconnect ${id}`);
  },
  homeFeature: () => ({
    publish: (name: string, payload: object) =>
      calls.log.push(`${name} ${JSON.stringify(payload)}`),
    request: async (name: string, payload: object) => {
      calls.log.push(`${name} ${JSON.stringify(payload)}`);
      const answer = calls.answers[name];
      if (answer instanceof Error) throw answer;
      return answer;
    },
  }),
  recheckBackend: (id: string) => {
    calls.phase = calls.recheckedPhase;
    calls.log.push(`recheck ${id}`);
  },
  registerHomeFeature: () => () => {},
  remoteBackendId: (name: string) => `remote:${name}`,
}));
const asked = vi.hoisted(() => ({ folder: vi.fn(async () => true) }));
vi.mock("./machine-dialogs", () => ({ askFolder: asked.folder }));
vi.stubGlobal("window", { __WEAVIE_SHELL__: { workspaceLabel: "game" } });

const agents = await import("./remote-agents");
const bob = { name: "bob", url: "http://runner:8800", token: "t" };
const resolve = () => calls.resolvers.get("remote:bob")!(new AbortController().signal);

beforeEach(() => {
  calls.connected.length = 0;
  calls.log.length = 0;
  calls.answers = {};
  calls.phase = calls.recheckedPhase = "unopened";
  asked.folder.mockClear();
});

describe("agentFromArgs", () => {
  it("names no agent without arguments", () => {
    expect(agents.agentFromArgs(undefined)).toBeNull();
    expect(agents.agentFromArgs({})).toBeNull();
  });

  it("trims a complete agent", () => {
    expect(agents.agentFromArgs({ name: " bob ", url: "http://r:8800", token: "t" })).toEqual({
      name: "bob",
      url: "http://r:8800",
      token: "t",
    });
  });

  it("rejects a partial agent", () => {
    expect(() => agents.agentFromArgs({ name: "bob", url: "http://r:8800" })).toThrow(/token/);
  });
});

describe("addAgent", () => {
  it("connects once the host has added it, asking where the workspace is on every attempt", async () => {
    await agents.addAgent(bob);
    expect(calls.log).toEqual([`add ${JSON.stringify(bob)}`, "connect remote:bob"]);

    calls.answers.connect = { address: "http://runner:8800/w/1/?token=old", recognisable: true };
    expect(await resolve()).toBe("http://runner:8800/w/1/?token=old");
    calls.answers.connect = { address: "http://runner:8800/w/1/?token=new", recognisable: true };
    expect(await resolve()).toBe("http://runner:8800/w/1/?token=new");
  });

  it("stays on the checkout it connected to until the agent is added again", async () => {
    await agents.addAgent(bob);
    calls.answers.connect = { address: "a", folder: "/src/game", recognisable: true };
    await resolve();
    const abandoned = new AbortController();
    abandoned.abort();
    calls.answers.connect = { address: "b", folder: "/src/game-2", recognisable: true };
    await calls.resolvers.get("remote:bob")!(abandoned.signal);
    calls.log.length = 0;
    await resolve();
    await agents.addAgent(bob);
    await resolve();

    expect(calls.log.filter((entry) => entry.startsWith("connect {"))).toEqual([
      'connect {"machine":"bob","connected":"/src/game"}',
      'connect {"machine":"bob","connected":null}',
    ]);
  });

  it("drops a same-named agent's connection only once the new runner has answered", async () => {
    await agents.addAgent(bob);
    calls.log.length = 0;
    calls.answers.add = new Error("bob doesn't accept this token.");
    await expect(agents.addAgent(bob)).rejects.toThrow(/token/);
    expect(calls.log).toEqual([`add ${JSON.stringify(bob)}`]);

    calls.answers = {};
    await agents.addAgent(bob);
    expect(calls.log.slice(1)).toEqual([
      `add ${JSON.stringify(bob)}`,
      "disconnect remote:bob",
      "connect remote:bob",
    ]);
  });
});

describe("openWorkspaceOn", () => {
  it("asks for the workspace's folder and connects again once one is picked", async () => {
    expect(await agents.openWorkspaceOn("bob")).toBe(true);
    expect(asked.folder).toHaveBeenCalledWith(
      expect.objectContaining({ title: "game on bob", machine: "bob" }),
    );
    expect(calls.log).toEqual(["recheck remote:bob", "recheck remote:bob"]);

    calls.log.length = 0;
    asked.folder.mockResolvedValueOnce(false);
    expect(await agents.openWorkspaceOn("bob")).toBe(false);
    expect(calls.log).toEqual(["recheck remote:bob"]);
  });

  it("doesn't ask when the workspace was opened there since", async () => {
    calls.recheckedPhase = "online";
    expect(await agents.openWorkspaceOn("bob")).toBe(true);
    expect(asked.folder).not.toHaveBeenCalled();
  });

  it("doesn't ask for a workspace no machine can recognise", async () => {
    await agents.addAgent(bob);
    calls.answers.connect = { address: null, recognisable: false };
    expect(await resolve()).toBeNull();
    expect(agents.workspaceRecognisable()).toBe(false);
    expect(await agents.openWorkspaceOn("bob")).toBe(false);
    expect(asked.folder).not.toHaveBeenCalled();
  });
});

describe("removeAgent", () => {
  it("disconnects the backend and asks the host to forget it", () => {
    agents.removeAgent("bob");
    expect(calls.log).toEqual(["disconnect remote:bob", 'remove {"name":"bob"}']);
  });
});
