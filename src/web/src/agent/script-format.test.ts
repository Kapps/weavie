import { describe, expect, it } from "vitest";
import type { ScriptDetail, ScriptRun } from "../messaging/protocol-types";
import { byteSize, scheduleText, scriptRunViews, usageText } from "./script-format";

const run = (startedAtMs: number, overrides: Partial<ScriptRun>): ScriptRun => ({
  source: null,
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
  library: null,
  source: null,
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
    expect([views[0]!.outcome, views[0]!.record.exitCode, views[0]!.duration]).toEqual([
      "failed",
      2,
      "4s",
    ]);
    expect(views[1]!.record.exitCode).toBe(0);
  });

  it("times a running run against now and has no exit code yet", () => {
    const [view] = scriptRunViews(
      detail([run(1000, { endedAtMs: null, exitCode: null, outcome: null })]),
      8000,
    );
    expect(view!.outcome).toBe("running");
    expect(view!.record.exitCode).toBeNull();
    expect(view!.duration).toBe("7s");
  });

  it("shows what each connector call spent and the run's total", () => {
    const usage = {
      inputTokens: 2,
      outputTokens: 73,
      cachedReadTokens: 27_532,
      cachedWriteTokens: 0,
      cost: { amount: 0.00031, currency: "USD" },
      model: "haiku",
    };
    const call = { tool: "callConnector", commandId: null, ok: true, durationMs: 1503 };
    const [view] = scriptRunViews(
      detail([
        run(1000, {
          calls: [
            { ...call, usage },
            { ...call, usage: { ...usage, cost: null } },
            { ...call, tool: "updateBlock", durationMs: 4, usage: null },
          ],
        }),
      ]),
      0,
    );
    expect(view!.calls.map((shown) => shown.text)).toEqual([
      "ok · 1503 ms · 2 in · 27.5k cached · 73 out · $0.00031",
      "ok · 1503 ms · 2 in · 27.5k cached · 73 out",
      "ok · 4 ms",
    ]);
    expect(view!.usage).toBe("4 in · 55.1k cached · 146 out");
    expect(usageText([usage, usage])).toBe("4 in · 55.1k cached · 146 out · $0.00062");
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
