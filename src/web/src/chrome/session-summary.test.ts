import { describe, expect, it, vi } from "vitest";
import type { SessionRun } from "../bridge";
import type { RailSession } from "./session-store";
import {
  panelOrder,
  runStatus,
  sessionAge,
  sessionDetail,
  sessionFullName,
  sessionGroup,
  sessionLine,
  sessionName,
  sessionStatusLabel,
  sessionSubtitle,
  sessionTooltip,
  statusDot,
} from "./session-summary";

vi.mock("../commands/registry", () => ({ getKeybindings: () => [], onCommandsChanged: () => {} }));

const NOW = Date.UTC(2026, 9, 12, 12, 0);
const session = (patch: Partial<RailSession>): RailSession => ({
  owner: null,
  id: "s",
  label: "feature/review-front-door",
  title: "review front door",
  branch: "feature/review-front-door",
  branchTitle: "review front door",
  active: false,
  loaded: true,
  providerId: "claude",
  agentSurface: "terminal",
  agentInputProtocol: 0,
  status: "idle",
  activity: null,
  run: null,
  runProgress: null,
  workflowProblem: "",
  lastActiveAt: null,
  unseen: false,
  external: false,
  reloadRequired: null,
  repo: "/code/repo",
  repoLabel: "",
  backendId: "local",
  locationName: "default",
  isLocal: true,
  pending: false,
  offline: false,
  ...patch,
});

describe("sessionGroup", () => {
  it("puts what needs the user first and dormant sessions last", () => {
    expect(sessionGroup(session({ status: "needsInput" }))).toBe("needs");
    expect(sessionGroup(session({ status: "error" }))).toBe("needs");
    expect(sessionGroup(session({ status: "waiting" }))).toBe("working");
    expect(sessionGroup(session({ status: "watching" }))).toBe("working");
    expect(sessionGroup(session({ status: "watching", unseen: true }))).toBe("finished");
    expect(sessionStatusLabel(session({ status: "watching" }))).toBe("Background work");
    expect(sessionGroup(session({ status: "idle" }))).toBe("idle");
    expect(sessionGroup(session({ status: "idle", unseen: true }))).toBe("finished");
    expect(sessionGroup(session({ status: "working", unseen: true }))).toBe("working");
    expect(sessionGroup(session({ loaded: false, status: "needsInput" }))).toBe("parked");
  });

  it("groups workflow attention consistently with its status icon", () => {
    const run = (state: SessionRun["state"]): SessionRun => ({
      id: "r",
      workflow: "basic-task",
      stage: "implement",
      state,
      reason: "",
      agent: "",
    });
    expect(sessionGroup(session({ run: run("needsAnswer") }))).toBe("needs");
    expect(sessionGroup(session({ run: run("paused") }))).toBe("needs");
    expect(sessionGroup(session({ run: run("waitingOnYou") }))).toBe("needs");
    expect(sessionGroup(session({ run: run("stalled") }))).toBe("needs");
    for (const state of ["needsAnswer", "paused", "waitingOnYou"] as const) {
      expect(statusDot(session({ run: run(state), unseen: true }))).toBe("needsInput");
    }
    expect(statusDot(session({ run: run("watching") }))).toBe("waiting");
    expect(statusDot(session({ run: run("deciding") }))).toBe("working");
    expect(statusDot(session({ status: "error", run: run("working") }))).toBe("error");
    expect(statusDot(session({ status: "needsInput", run: run("working") }))).toBe("needsInput");
    expect(statusDot(session({ reloadRequired: "Reload", run: run("working") }))).toBe("error");
    expect(statusDot(session({ loaded: false, run: run("needsAnswer") }))).toBe("unloaded");
    expect(statusDot(session({ offline: true, run: run("needsAnswer") }))).toBe("offline");
    expect(sessionGroup(session({ status: "working", run: run("working") }))).toBe("working");
    expect(sessionGroup(session({ status: "watching", run: run("needsAnswer") }))).toBe("needs");
    expect(statusDot(session({ status: "watching", run: run("watching") }))).toBe("waiting");
    expect(sessionGroup(session({ loaded: false, run: run("needsAnswer") }))).toBe("parked");
  });
});

describe("panelOrder", () => {
  it("groups like the panel, keeping rail order within a group", () => {
    const sessions = [
      session({ id: "idle-1" }),
      session({ id: "parked", loaded: false }),
      session({ id: "working", status: "working" }),
      session({ id: "idle-2" }),
      session({ id: "needs", status: "needsInput" }),
      session({ id: "finished", unseen: true }),
    ];
    expect(panelOrder(sessions).map((s) => s.id)).toEqual([
      "needs",
      "working",
      "finished",
      "idle-1",
      "idle-2",
      "parked",
    ]);
  });

  it("lists idle sessions by how recently they were active, none recorded last", () => {
    const sessions = [
      session({ id: "never" }),
      session({ id: "older", lastActiveAt: NOW - 2000 }),
      session({ id: "parked-new", loaded: false, lastActiveAt: NOW }),
      session({ id: "newest", lastActiveAt: NOW - 1000 }),
      session({ id: "parked-old", loaded: false, lastActiveAt: NOW - 5000 }),
    ];
    expect(panelOrder(sessions).map((s) => s.id)).toEqual([
      "newest",
      "older",
      "never",
      "parked-new",
      "parked-old",
    ]);
  });
});

describe("sessionSubtitle", () => {
  it("prefers the live activity", () => {
    expect(
      sessionSubtitle(session({ status: "working", activity: "running pnpm test" }), NOW),
    ).toBe("running pnpm test");
  });

  it("falls back to the state, with an age once the session is quiet", () => {
    expect(sessionSubtitle(session({ status: "working" }), NOW)).toBe("working");
    expect(sessionSubtitle(session({ activity: "running pnpm test" }), NOW)).toBe("idle");
    expect(sessionSubtitle(session({ lastActiveAt: NOW - 2 * 3_600_000 }), NOW)).toBe(
      "idle · 2h ago",
    );
    expect(sessionSubtitle(session({ unseen: true, lastActiveAt: NOW - 3 * 60_000 }), NOW)).toBe(
      "finished · 3m ago",
    );
    expect(sessionSubtitle(session({ loaded: false, activity: "stale" }), NOW)).toBe("not loaded");
    expect(sessionSubtitle(session({ offline: true }), NOW)).toBe("connection lost");
  });

  it("leads with the run's stage, then live activity or the run's state", () => {
    const run: SessionRun = {
      id: "r",
      workflow: "basic-task",
      stage: "implement",
      state: "working",
      reason: "",
      agent: "",
    };
    expect(
      sessionSubtitle(session({ status: "working", activity: "running pnpm test", run }), NOW),
    ).toBe("implement · running pnpm test");
    expect(sessionSubtitle(session({ status: "working", run }), NOW)).toBe("implement · working");
    expect(sessionSubtitle(session({ run: { ...run, state: "needsAnswer" } }), NOW)).toBe(
      "implement · needs your answer",
    );
    expect(sessionSubtitle(session({ loaded: false, run }), NOW)).toBe("not loaded");
  });

  it("names a session by branch, led by its repo when labelled and trailed by a remote location", () => {
    expect(sessionName(session({}))).toBe("feature/review-front-door");
    expect(sessionName(session({ repoLabel: "infra", isLocal: false, locationName: "box" }))).toBe(
      "infra / feature/review-front-door @ box",
    );
  });

  it("shows a given name's branch beside it in the full name only", () => {
    const named = session({ label: "Front door", title: "Front door", repoLabel: "infra" });
    expect(sessionName(named)).toBe("infra / Front door");
    expect(sessionFullName(named)).toBe("infra / Front door · feature/review-front-door");
    expect(sessionFullName(session({}))).toBe("feature/review-front-door");
  });

  it("marks a worktree Weavie didn't create", () => {
    expect(sessionSubtitle(session({ loaded: false, external: true }), NOW)).toBe(
      "outside Weavie · not loaded",
    );
  });

  it("keeps the line short and puts why a run paused, or why it couldn't load, in the detail", () => {
    const run: SessionRun = {
      id: "r",
      workflow: "basic-task",
      stage: "pr",
      state: "paused",
      reason: 'The agent couldn\'t finish stage "pr": no remote',
      agent: "",
    };
    expect(sessionSubtitle(session({ run }), NOW)).toBe("pr · paused");
    expect(sessionDetail(session({ run }))).toBe(run.reason);
    const unreadable = session({ workflowProblem: "The saved workflow run couldn't be read" });
    expect(sessionSubtitle(unreadable, NOW)).toBe("workflow run unreadable");
    expect(sessionDetail(unreadable)).toBe("The saved workflow run couldn't be read");
    expect(sessionDetail(session({ loaded: false, run }))).toBe("");
  });
});

describe("sessionLine", () => {
  const pullRequest = { number: 12, url: "https://example.test/pull/12", state: "open" } as const;

  it("says what a busy session is doing, whatever its work looks like", () => {
    const busy = session({ status: "working", activity: "running pnpm test" });
    expect(sessionLine(busy, { dirty: true, pullRequest })).toBe("running pnpm test");
    expect(sessionLine(session({ offline: true }), null)).toBe("connection lost");
  });

  it("says where a quiet session's work stands", () => {
    const quiet = session({ lastActiveAt: NOW - 2 * 3_600_000 });
    expect(sessionLine(quiet, { dirty: false, pullRequest: null })).toBe("no uncommitted changes");
    expect(sessionLine(quiet, { dirty: true, pullRequest: null })).toBe("uncommitted changes");
    expect(sessionLine(quiet, { dirty: false, pullRequest })).toBe("PR #12 open");
    expect(
      sessionLine(quiet, { dirty: true, pullRequest: { ...pullRequest, state: "merged" } }),
    ).toBe("PR #12 merged · uncommitted changes");
    expect(sessionLine(session({ unseen: true }), { dirty: false, pullRequest })).toBe(
      "PR #12 open",
    );
  });

  it("is empty when a quiet session's work is unknown", () => {
    expect(sessionLine(session({ loaded: false }), null)).toBe("");
    expect(sessionLine(session({ loaded: false, external: true }), null)).toBe("outside Weavie");
  });
});

describe("sessionAge", () => {
  it("gives a quiet session's bare age and nothing for a busy or never-active one", () => {
    expect(sessionAge(session({ lastActiveAt: NOW - 2 * 3_600_000 }), NOW)).toBe("2h");
    expect(sessionAge(session({ loaded: false, lastActiveAt: NOW - 3 * 86_400_000 }), NOW)).toBe(
      "3d",
    );
    expect(sessionAge(session({ status: "working", lastActiveAt: NOW - 60_000 }), NOW)).toBe("");
    expect(sessionAge(session({}), NOW)).toBe("");
  });
});

describe("run header", () => {
  it.each([
    "needsAnswer",
    "paused",
    "waitingOnYou",
  ] as const)("shows active work over %s and restores workflow attention when it rests", (state) => {
    const run: SessionRun = {
      id: "r",
      workflow: "flow",
      stage: "design",
      state,
      reason: "Approve the design?",
      agent: "",
    };
    for (const [status, label] of [
      ["working", "Working"],
      ["starting", "Starting"],
      ["waiting", "Background work"],
      ["needsInput", "Needs input"],
      ["error", "Error"],
    ] as const) {
      const current = session({ status, run });
      expect(statusDot(current)).toBe(status);
      expect(sessionStatusLabel(current)).toBe(label);
      expect(sessionGroup(current)).toBe(
        status === "needsInput" || status === "error" ? "needs" : "working",
      );
      expect(sessionDetail(current)).toBe(run.reason);
      if (status === "working" || status === "starting" || status === "waiting") {
        expect(sessionSubtitle(current, NOW)).toBe(`design · ${label.toLowerCase()}`);
        expect(sessionTooltip(current)).toBe(
          `flow · design · ${label.toLowerCase()}\n${run.reason}`,
        );
      }
    }
    const resting = session({ status: "idle", run, unseen: true });
    expect(sessionGroup(resting)).toBe("needs");
    expect(statusDot(resting)).toBe("needsInput");
    expect(sessionStatusLabel(resting)).toBe("Needs input");
  });

  it("maps workflow progress and user attention to shared session statuses", () => {
    expect(runStatus("working")).toBe("working");
    expect(runStatus("deciding")).toBe("working");
    expect(runStatus("watching")).toBe("waiting");
    for (const state of ["waitingOnYou", "needsAnswer", "paused"] as const) {
      expect(runStatus(state)).toBe("needsInput");
    }
    expect(runStatus("stalled")).toBe("error");
  });

  it("keeps workflow text, header and footer aligned with overriding session states", () => {
    const run: SessionRun = {
      id: "r",
      workflow: "flow",
      stage: "build",
      state: "working",
      reason: "",
      agent: "",
    };
    for (const [patch, status, label, text] of [
      [{ status: "needsInput" }, "needsInput", "Needs input", "needs input"],
      [{ status: "error" }, "error", "Error", "error"],
      [{ offline: true }, "offline", "Connection lost", "connection lost"],
      [{ reloadRequired: "Reload to recover" }, "error", "Needs reload", "needs reload"],
    ] as const) {
      const current = session({ run, ...patch });
      expect(statusDot(current)).toBe(status);
      expect(sessionStatusLabel(current)).toBe(label);
      expect(sessionTooltip(current)).toContain(`flow · build · ${text}`);
      expect(sessionSubtitle(current, NOW)).toContain(text);
    }
    const waiting = session({ run: { ...run, state: "waitingOnYou" }, unseen: true });
    expect(sessionStatusLabel(waiting)).toBe("Needs input");
    expect(sessionTooltip(waiting)).toBe("flow · build · waiting on you");
    expect(sessionStatusLabel(session({ status: "waiting" }))).toBe("Background work");
  });

  it("spells out the run with its stage's own agent, adding its reason on a second line", () => {
    const run: SessionRun = {
      id: "r",
      workflow: "ship-task",
      stage: "review",
      state: "needsAnswer",
      reason: "",
      agent: "",
    };
    expect(sessionTooltip(session({ run }))).toBe("ship-task · review · needs your answer");
    expect(sessionTooltip(session({ run: { ...run, reason: "Anything blocking?" } }))).toBe(
      "ship-task · review · needs your answer\nAnything blocking?",
    );
    expect(sessionTooltip(session({ run: { ...run, agent: "reviewer" } }))).toBe(
      "ship-task · review on reviewer · needs your answer",
    );
  });
});
