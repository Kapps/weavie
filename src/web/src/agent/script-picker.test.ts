import { describe, expect, it, vi } from "vitest";
import type { ClientSession } from "../bridge";
import type { ScriptListItem } from "../messaging/protocol-types";

const lists = new Map<ClientSession, ScriptListItem[]>();
vi.mock("./agent-scripts-store", () => ({
  agentScripts: (session: ClientSession) => lists.get(session) ?? [],
  scriptLive: (state: string) => state === "armed" || state === "running",
}));
const { pickScriptToStop, scriptPicker } = await import("./script-picker");

const session = {} as ClientSession;
const script = (id: string, state: ScriptListItem["state"]): ScriptListItem => ({
  id,
  name: `watch ${id}`,
  description: "",
  everySeconds: 120,
  timeLimitSeconds: 60,
  state,
  lastRunAtMs: null,
  nextRunAtMs: null,
  failure: null,
  library: null,
  revision: 1,
});

describe("Stop Script", () => {
  it("runs at once when it names a script", async () => {
    const route = vi.fn(async () => ({ ok: true }));
    await pickScriptToStop(session, { id: "a" }, route);
    expect(route).toHaveBeenCalledWith({ id: "a" });
    expect(scriptPicker()).toBeNull();
  });

  it("asks which live script to stop when it names none, and stops the one picked", async () => {
    lists.set(session, [script("a", "done"), script("b", "running")]);
    const route = vi.fn(async () => ({ ok: true }));
    const stopping = pickScriptToStop(session, undefined, route);
    expect(scriptPicker()?.options.map((option) => option.id)).toEqual(["b"]);
    scriptPicker()?.settle("b");
    expect(await stopping).toEqual({ ok: true });
    expect(route).toHaveBeenCalledWith({ id: "b" });
  });

  it("is cancelled when the picker is dismissed", async () => {
    lists.set(session, [script("b", "armed")]);
    const route = vi.fn(async () => ({ ok: true }));
    const stopping = pickScriptToStop(session, undefined, route);
    scriptPicker()?.settle(null);
    expect(await stopping).toEqual({ ok: false, cancelled: true });
    expect(route).not.toHaveBeenCalled();
  });
});
