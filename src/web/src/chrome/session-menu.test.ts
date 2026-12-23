import { describe, expect, it, vi } from "vitest";
import { CommandIds } from "../commands/types";
import { sessionMenuEntries } from "./session-menu";
import type { RailSession } from "./session-store";

vi.mock("../commands/registry", () => ({ getKeybindings: () => [], onCommandsChanged: () => {} }));

function railSession(over: Partial<RailSession>): RailSession {
  return {
    owner: null,
    id: "s1",
    label: "feature/x",
    active: false,
    loaded: true,
    providerId: "claude",
    agentSurface: "terminal",
    agentInputProtocol: 0,
    status: "idle",
    title: "x",
    branch: "feature/x",
    branchTitle: "x",
    activity: null,
    run: null,
    runProgress: null,
    workflowProblem: "",
    lastActiveAt: null,
    unseen: false,
    reloadRequired: null,
    external: false,
    repo: "/repo",
    repoLabel: "",
    backendId: "local",
    locationName: "default",
    isLocal: true,
    pending: false,
    offline: false,
    ...over,
  };
}

const commandIds = (over: Partial<RailSession>): string[] =>
  sessionMenuEntries(railSession(over)).flatMap((entry) =>
    "commandId" in entry ? [entry.commandId] : [],
  );

describe("sessionMenuEntries", () => {
  it("offers Rename… for a loaded and a dormant session, aimed at that session", () => {
    for (const loaded of [true, false]) {
      expect(
        sessionMenuEntries(railSession({ id: "abc", backendId: "remote:bob", loaded })),
      ).toContainEqual({
        commandId: CommandIds.renameSessionPrompt,
        args: { id: "abc", backendId: "remote:bob" },
        label: "Rename…",
      });
    }
  });

  it("offers Unload for a loaded session and Load for a dormant one", () => {
    expect(commandIds({ loaded: true })).toContain(CommandIds.unloadSession);
    expect(commandIds({ loaded: true })).not.toContain(CommandIds.loadSession);
    expect(commandIds({ loaded: false })).toContain(CommandIds.loadSession);
    expect(commandIds({ loaded: false })).not.toContain(CommandIds.unloadSession);
  });

  it("always offers a danger Delete… carrying the session id + backend", () => {
    const entries = sessionMenuEntries(railSession({ id: "abc", backendId: "remote:bob" }));
    expect(entries).toContainEqual({
      commandId: CommandIds.deleteSessionPrompt,
      args: { id: "abc", backendId: "remote:bob" },
      label: "Delete…",
      danger: true,
    });
  });
});
