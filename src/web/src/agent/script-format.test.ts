import { describe, expect, it } from "vitest";
import type { ScriptDetail, ScriptRun } from "../messaging/protocol-types";
import { byteSize, scheduleText, scriptRunViews } from "./script-format";

const run = (startedAtMs: number, overrides: Partial<ScriptRun>): ScriptRun => ({
  startedAtMs,
  endedAtMs: startedAtMs + 4000,
  exitCode: 0,
  outcome: "succeeded",
  output: "",
  droppedBytes: 0,
  calls: [],
  wakes: [],
  ...overrides,
});

const detail = (runs: ScriptRun[]): ScriptDetail => ({
  id: "s1",
  name: "watch ci",
  description: "",
  script: "",
  everySeconds: 120,
  timeLimitSeconds: 60,
  state: "armed",
  nextRunAtMs: null,
  failure: null,
  runs,
  keptRuns: 10,
});

describe("script format", () => {
  it("says how often a script runs", () => {
    expect(scheduleText(null)).toBe("once");
    expect(scheduleText(45)).toBe("every 45s");
    expect(scheduleText(120)).toBe("every 2m");
    expect(scheduleText(5400)).toBe("every 1h 30m");
    expect(scheduleText(3661)).toBe("every 1h 1m 1s");
  });

  it("sizes bytes for a reader", () => {
    expect(byteSize(512)).toBe("512 B");
    expect(byteSize(64 * 1024)).toBe("64 KB");
    expect(byteSize(1.25 * 1024 * 1024)).toBe("1.3 MB");
  });

  it("lists runs newest first, with outcome, exit code and duration", () => {
    const views = scriptRunViews(
      detail([
        run(1000, { output: "first" }),
        run(10_000, { outcome: "failed", exitCode: 2, output: "boom" }),
      ]),
      0,
    );
    expect(views.map((view) => view.output)).toEqual(["boom", "first"]);
    expect(views[0]!.summary).toMatch(/^failed · exit 2 · .+ · 4s$/);
    expect(views[1]!.summary).toMatch(/^succeeded · exit 0 · /);
  });

  it("times a running run against now and has no exit code yet", () => {
    const [view] = scriptRunViews(
      detail([run(1000, { endedAtMs: null, exitCode: null, outcome: null })]),
      8000,
    );
    expect(view!.outcome).toBe("running");
    expect(view!.summary).not.toContain("exit");
    expect(view!.summary).toMatch(/ · 7s$/);
  });

  it("says how much output a run kept once it dropped some", () => {
    const [cut, whole] = scriptRunViews(
      detail([
        run(1000, { output: "x".repeat(64 * 1024), droppedBytes: 1024 * 1024 }),
        run(2000, { output: "short" }),
      ]),
      0,
    ).reverse();
    expect(cut!.truncated).toBe("Last 64 KB of 1.1 MB");
    expect(whole!.truncated).toBeNull();
  });
});
