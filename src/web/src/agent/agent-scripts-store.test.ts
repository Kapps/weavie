import { describe, expect, it, vi } from "vitest";
import type { ClientSession } from "../bridge";
import type { ScriptListItem } from "../messaging/protocol-types";

const installers: ((session: ClientSession) => (() => void) | undefined)[] = [];
vi.mock("../bridge", () => ({
  registerSessionFeature: (installer: (typeof installers)[number]) => {
    installers.push(installer);
  },
}));
const { agentScript, agentScripts, scriptIdOf, scriptsArmed, scriptTabPath } = await import(
  "./agent-scripts-store"
);

function loadSession(): { session: ClientSession; push: (items: ScriptListItem[]) => void } {
  let listener: (message: { items: ScriptListItem[] }) => void = () => {};
  const session = {
    closed: false,
    feature: (name: string) => ({
      on: (event: string, handler: typeof listener) => {
        if (name === "scripts" && event === "list") listener = handler;
        return () => {};
      },
    }),
  } as unknown as ClientSession;
  for (const install of installers) install(session);
  return { session, push: (items) => listener({ items }) };
}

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

describe("agent scripts store", () => {
  it("keeps each session's latest list apart", () => {
    const first = loadSession();
    const second = loadSession();
    first.push([script("a", "armed")]);
    second.push([script("b", "done")]);
    expect(agentScripts(first.session).map((item) => item.id)).toEqual(["a"]);
    expect(agentScript(second.session, "b")?.name).toBe("watch b");
    expect(agentScript(first.session, "b")).toBeUndefined();
    expect(agentScripts(null)).toEqual([]);
  });

  it("counts a script armed while it has runs ahead", () => {
    const { session, push } = loadSession();
    push([script("a", "done"), script("b", "failed"), script("c", "stopped")]);
    expect(scriptsArmed(session)).toBe(false);
    push([script("a", "done"), script("b", "running")]);
    expect(scriptsArmed(session)).toBe(true);
    push([script("a", "armed")]);
    expect(scriptsArmed(session)).toBe(true);
  });

  it("round-trips a script id through its tab path", () => {
    expect(scriptIdOf(scriptTabPath("s-1"))).toBe("s-1");
  });
});
