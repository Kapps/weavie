import { describe, expect, it } from "vitest";
import type { SessionRoles } from "../bridge";
import { sessionStartLabel } from "./new-session-start";

const listed = (fallbackRole: string | null, opening: string | null): SessionRoles => ({
  roles: [{ name: "planner", model: "Fable 5.2", summary: "Fable 5.2 · Xhigh", unavailable: null }],
  default: fallbackRole,
  models: [{ id: "fable", label: "Fable 5.2", description: null, group: null }],
  opening,
});

describe("sessionStartLabel", () => {
  it("reads a start as the session's status line will", () => {
    expect(sessionStartLabel(listed("planner", null), null)).toBe("Fable 5.2 (planner)");
    expect(sessionStartLabel(listed(null, "Opus 5.5"), null)).toBe("Opus 5.5");
    expect(sessionStartLabel(listed(null, null), null)).toBe("Agent's default");
    expect(sessionStartLabel(listed("planner", null), { model: "fable" })).toBe("Fable 5.2");
    expect(sessionStartLabel(listed(null, null), { role: "planner" })).toBe("Fable 5.2 (planner)");
  });
});
