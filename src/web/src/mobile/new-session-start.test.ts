import { describe, expect, it } from "vitest";
import type { SessionRoles } from "../bridge";
import {
  sessionStartId,
  sessionStartLabel,
  sessionStartOf,
  sessionStartOptions,
} from "./new-session-start";

const listed = (fallbackRole: string | null, opening: string | null): SessionRoles => ({
  roles: [{ name: "planner", model: "Fable 5.2", summary: "Fable 5.2 · Xhigh", unavailable: null }],
  default: fallbackRole,
  models: [
    { id: "fable", label: "Fable 5.2", description: null, group: null },
    { id: "opus", label: "Opus 5.5", description: null, group: null },
  ],
  opening,
  setup: null,
  error: null,
});

describe("a new session's start", () => {
  it("distinguishes the complete default from explicitly choosing its bare model", () => {
    const setup = { ...listed(null, "opus"), setup: "Opus 5.5 · High · Fast" };
    const id = sessionStartId(setup, null);
    expect(sessionStartLabel(setup, null)).toBe(setup.setup);
    expect(sessionStartOptions(setup)[0]).toMatchObject({ id, starred: true, detail: setup.setup });
    expect(sessionStartOf(id)).toBeNull();
    expect(sessionStartId(setup, { model: "opus" })).toBe("model:opus");
    expect(sessionStartOf("model:opus")).toEqual({ model: "opus" });
  });

  it("reads as the session's status line will and marks the row it runs", () => {
    expect(sessionStartLabel(listed("planner", "opus"), null)).toBe("Fable 5.2 (planner)");
    expect(sessionStartId(listed("planner", "opus"), null)).toBe("role:planner");
    expect(sessionStartLabel(listed(null, "opus"), null)).toBe("Opus 5.5");
    expect(sessionStartId(listed(null, "opus"), null)).toBe("model:opus");
    expect(sessionStartLabel(listed(null, null), null)).toBe("Agent's default");
    expect(sessionStartId(listed(null, null), null)).toBe("");
    expect(sessionStartLabel(listed("planner", null), { model: "fable" })).toBe("Fable 5.2");
    expect(sessionStartLabel(listed(null, null), { role: "planner" })).toBe("Fable 5.2 (planner)");
  });
});
