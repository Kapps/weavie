import { afterEach, expect, it, vi } from "vitest";
import type { AgentUsageLimit } from "../bridge";
import { observeLiveLimits, usageCircle } from "./live-usage-limits";

const weekly: AgentUsageLimit = {
  id: "seven_day",
  status: "warning",
  usedPercent: 95,
  resetsAtMs: null,
};
const fiveHour: AgentUsageLimit = {
  id: "five_hour",
  status: "exhausted",
  usedPercent: null,
  resetsAtMs: null,
};

it("keeps the context slice while the fullest live quota changes its color", () => {
  const allowed = { ...weekly, status: "allowed" } as const;
  for (const [limits, color] of [
    [[], "var(--accent)"],
    [[{ ...allowed, usedPercent: null }], "var(--ok)"],
    [[{ ...allowed, usedPercent: 37.5 }], "color-mix(in oklab, var(--ok), var(--warn) 50%)"],
    [[{ ...weekly, usedPercent: null }], "var(--warn)"],
    [[{ ...weekly, usedPercent: 62 }], "var(--warn)"],
    [
      [{ ...weekly, usedPercent: 85 }],
      "color-mix(in oklab, var(--warn), var(--agent-usage-red) 50%)",
    ],
    [[weekly, { ...allowed, usedPercent: 80 }], "var(--agent-usage-red)"],
  ] as const) {
    expect(usageCircle(limits, 3)).toEqual({ color, fillPercent: 3 });
  }
});

it("fills the entire circle when any live quota is exhausted or reports 100% or more", () => {
  for (const limit of [
    fiveHour,
    { ...weekly, usedPercent: 100 },
    { ...weekly, usedPercent: 101 },
  ]) {
    expect(usageCircle([weekly, limit], 0)).toEqual({
      color: "var(--agent-usage-red)",
      fillPercent: 100,
    });
  }
});

afterEach(() => vi.useRealTimers());

it("retires each window at its reset while idle, retaining undated windows", () => {
  vi.useFakeTimers({ now: 0 });
  const soon = { ...fiveHour, resetsAtMs: 40 };
  const later = { ...weekly, resetsAtMs: 3_000_000_000 };
  const publish = vi.fn();
  const stop = observeLiveLimits([{ ...weekly, resetsAtMs: 0 }, soon, later, weekly], publish);
  expect(publish).toHaveBeenLastCalledWith([soon, later, weekly]);
  vi.advanceTimersByTime(40);
  expect(publish).toHaveBeenLastCalledWith([later, weekly]);
  vi.advanceTimersByTime(3_000_000_000 - 40);
  expect(publish).toHaveBeenLastCalledWith([weekly]);
  expect(vi.getTimerCount()).toBe(0);
  stop();
});

it("cancels the old session's pending reset when its snapshot is replaced", () => {
  vi.useFakeTimers({ now: 0 });
  const publish = vi.fn();
  const stop = observeLiveLimits([{ ...weekly, resetsAtMs: 100 }], publish);
  stop();
  vi.advanceTimersByTime(100);
  expect(publish).toHaveBeenCalledTimes(1);
});
