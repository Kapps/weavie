import { describe, expect, it } from "vitest";
import type { AgentControlState, AgentSlashEntry } from "../bridge";
import { NO_AGENT_ROLES } from "./agent-roles";
import {
  agentInvocationForDraft,
  classifyAgentDraft,
  classifyAgentSubmission,
  filterSlash,
  invocationForAction,
  slashCompletionScope,
  slashQuery,
  weavieCommandForDraft,
  weavieCommandInput,
} from "./slash";

const entry = (name: string): Extract<AgentSlashEntry, { kind: "providerCommand" }> => ({
  id: name,
  name,
  description: name,
  kind: "providerCommand",
  commandId: null,
  inputHint: null,
  inputName: null,
});

const clear: AgentSlashEntry = {
  id: "weavie:clear",
  name: "clear",
  description: "Clear",
  kind: "weavieCommand",
  commandId: "weavie.agent.clearConversation",
  inputHint: null,
  inputName: null,
};

const btw: AgentSlashEntry = {
  id: "weavie:btw",
  name: "btw",
  description: "Ask aside",
  kind: "weavieCommand",
  commandId: "weavie.agent.askAside",
  inputHint: "question",
  inputName: "question",
};

describe("side command completion", () => {
  const prompt: AgentSlashEntry = { ...entry("report-weavie-bug"), kind: "mcpPrompt" };
  const aside = {
    ...btw,
    id: "weavie:aside",
    name: "aside",
    commandId: "weavie.agent.askFreshAside",
  };
  const review = entry("review");
  const entries = [clear, btw, aside, review, prompt];

  it.each([
    "/btw /",
    "  /BTW   /",
    "/btw\n  /",
    "/aside /",
  ])("completes the inner command in %s", (draft) => {
    const scope = slashCompletionScope(entries, draft);
    expect(slashQuery(scope.draft)).toBe("");
    expect(scope.entries).toEqual([review, prompt]);
    expect(`${scope.prefix}/report-weavie-bug`).toBe(`${draft}report-weavie-bug`);
  });

  it("uses the normal classifier and preserves command arguments", () => {
    const scope = slashCompletionScope(entries, "/btw /report-weavie-bug invented details");
    expect(scope.draft).toBe("/report-weavie-bug invented details");
    expect(slashQuery(scope.draft)).toBeNull();
    expect(
      invocationForAction(
        classifyAgentDraft(
          {
            ready: true,
            rewindable: false,
            axes: [],
            roles: NO_AGENT_ROLES,
            slash: [...scope.entries],
          },
          scope.draft,
        ),
      ),
    ).toEqual({ kind: "mcpPrompt", name: "report-weavie-bug" });
  });

  it("uses the inner command kind for submission readiness", () => {
    const state = {
      ready: true,
      rewindable: false,
      axes: [],
      roles: NO_AGENT_ROLES,
      slash: entries,
    };
    expect(classifyAgentSubmission(state, "/btw /review tests")).toEqual(
      classifyAgentDraft(state, "/review tests"),
    );
    expect(classifyAgentSubmission(state, "/btw /report-weavie-bug")).toEqual(
      classifyAgentDraft(state, "/report-weavie-bug"),
    );
    expect(classifyAgentSubmission(state, "/btw /clear")).toEqual({
      kind: "command",
      entry: clear,
    });
  });

  it("keeps ordinary questions and unsupported outer commands literal", () => {
    expect(slashQuery(slashCompletionScope(entries, "/btw explain /review").draft)).toBeNull();
    expect(slashCompletionScope([clear], "/btw /").prefix).toBe("");
    expect(slashCompletionScope(entries, "/btw-extra /").prefix).toBe("");
  });
});

describe("weavieCommandForDraft", () => {
  it("matches only an exact client-owned slash action", () => {
    expect(weavieCommandForDraft([clear], "/CLEAR")?.name).toBe("clear");
    expect(weavieCommandForDraft([clear], "/clear now")).toBeNull();
  });

  it("requires and extracts free-form input for an argument-taking action", () => {
    expect(weavieCommandForDraft([btw], "/btw")).toBe(btw);
    expect(weavieCommandInput(btw, "/btw")).toBeNull();
    expect(weavieCommandForDraft([btw], "/BTW   why this design?")).toBe(btw);
    expect(weavieCommandInput(btw, "/btw   why this design?")).toBe("why this design?");
  });
});

describe("agentInvocationForDraft", () => {
  const entries = [entry("compact"), entry("review")];

  it("matches an exact advertised command with optional arguments", () => {
    expect(agentInvocationForDraft(entries, "/COMPACT")?.name).toBe("compact");
    expect(agentInvocationForDraft(entries, "  /compact  ")?.name).toBe("compact");
    expect(agentInvocationForDraft(entries, "/review focus on tests")?.name).toBe("review");
  });

  it("does not promote unknown or prefix text into a command", () => {
    expect(agentInvocationForDraft(entries, "/compactly")).toBeNull();
    expect(agentInvocationForDraft(entries, "explain /compact")).toBeNull();
  });
});

describe("slashQuery", () => {
  it("returns the query while the draft is a whitespace-free slash token", () => {
    expect(slashQuery("/")).toBe("");
    expect(slashQuery("/mod")).toBe("mod");
  });

  it("is inactive once the draft is a prompt or not a slash command", () => {
    expect(slashQuery("")).toBeNull();
    expect(slashQuery("hello")).toBeNull();
    expect(slashQuery("/model do the thing")).toBeNull();
    expect(slashQuery(" /model")).toBeNull();
  });
});

describe("filterSlash", () => {
  const entries = [entry("model"), entry("approvals"), entry("sandbox"), entry("review-pr")];

  it("returns all entries for an empty query", () => {
    expect(filterSlash(entries, "").map((match) => match.name)).toEqual([
      "approvals",
      "model",
      "review-pr",
      "sandbox",
    ]);
  });

  it("filters by case-insensitive substring", () => {
    expect(filterSlash(entries, "AP").map((match) => match.name)).toEqual(["approvals"]);
    expect(filterSlash(entries, "an").map((match) => match.name)).toEqual(["sandbox"]);
    expect(filterSlash(entries, "review").map((match) => match.name)).toEqual(["review-pr"]);
  });

  it("keeps every matching command reachable", () => {
    const many = Array.from({ length: 20 }, (_, index) => entry(`skill-${index}`));
    expect(filterSlash(many, "skill")).toHaveLength(20);
  });
});

describe("classifyAgentDraft", () => {
  const controls = (ready: boolean, slash: AgentSlashEntry[]): AgentControlState => ({
    ready,
    rewindable: false,
    roles: NO_AGENT_ROLES,
    axes: [],
    slash,
  });

  it.each([
    { slash: [] },
    { slash: [clear] },
  ])("holds aside input while the provider catalog is incomplete: $slash", ({ slash }) => {
    expect(classifyAgentDraft(controls(false, slash), "/btw rich")).toEqual({ kind: "loading" });
  });

  it("resolves the retained aside draft when its command becomes available", () => {
    const draft = "  /BTW   rich details\nwith another line";
    expect(classifyAgentDraft(controls(false, [clear]), draft)).toEqual({ kind: "loading" });
    const action = classifyAgentDraft(controls(true, [clear, btw]), draft);
    expect(action).toEqual({ kind: "command", entry: btw });
    expect(weavieCommandInput(btw, draft)).toBe("rich details\nwith another line");
  });

  it("allows local actions and ordinary prompts before the provider is ready", () => {
    const state = controls(false, [clear]);
    expect(classifyAgentDraft(state, "/clear")).toEqual({ kind: "command", entry: clear });
    expect(classifyAgentDraft(state, "explain this function")).toEqual({ kind: "prompt" });
    expect(classifyAgentDraft(state, "")).toEqual({ kind: "prompt" });
  });

  it("blocks a stale provider command until the provider is ready", () => {
    const compact = entry("compact");
    expect(classifyAgentDraft(controls(false, [clear, compact]), "/compact")).toEqual({
      kind: "loading",
    });
    expect(classifyAgentDraft(controls(true, [clear, compact]), "/compact")).toEqual({
      kind: "command",
      entry: compact,
    });
  });

  it.each([
    "/unknown explain this",
    "/usr/local/bin/tool",
    "/btw rich",
    "/clear now",
  ])("keeps unsupported slash input literal after readiness: %s", (draft) => {
    expect(classifyAgentDraft(controls(true, [clear]), draft)).toEqual({ kind: "prompt" });
  });
});

describe("MCP prompt invocation", () => {
  const prompt: AgentSlashEntry = { ...entry("report-weavie-bug"), kind: "mcpPrompt" };
  it("is discoverable before readiness and resolves arguments after initialization", () => {
    expect(filterSlash([prompt], "bug")).toEqual([prompt]);
    expect(
      classifyAgentDraft(
        { ready: false, rewindable: false, axes: [], roles: NO_AGENT_ROLES, slash: [prompt] },
        "/report-weavie-bug",
      ),
    ).toEqual({ kind: "loading" });
    expect(
      classifyAgentDraft(
        { ready: true, rewindable: false, axes: [], roles: NO_AGENT_ROLES, slash: [prompt] },
        "/REPORT-WEAVIE-BUG details",
      ),
    ).toEqual({ kind: "command", entry: prompt });
    expect(agentInvocationForDraft([prompt], "/report-weavie-bug-extra")).toBeNull();
  });
});
