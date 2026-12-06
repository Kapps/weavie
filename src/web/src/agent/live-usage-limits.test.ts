import { afterEach, expect, it, vi } from "vitest";
import type { AgentUsageLimit } from "../bridge";
import { observeLiveLimits, usageQuotaColor } from "./live-usage-limits";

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

it("colors the circle from the fullest live quota, independently of context usage", () => {
  expect(usageQuotaColor([])).toBe("var(--accent)");
  expect(usageQuotaColor([{ ...weekly, status: "allowed", usedPercent: null }])).toBe("var(--ok)");
  expect(usageQuotaColor([{ ...weekly, usedPercent: 40 }])).toBe(
    "color-mix(in oklab, var(--ok), var(--warn) 50%)",
  );
  expect(usageQuotaColor([{ ...weekly, usedPercent: null }])).toBe("var(--warn)");
  expect(usageQuotaColor([{ ...weekly, usedPercent: 80 }, weekly])).toBe(
    "color-mix(in oklab, var(--warn), var(--bad) 75%)",
  );
  expect(usageQuotaColor([weekly, fiveHour])).toBe("var(--bad)");
  expect(usageQuotaColor([{ ...weekly, usedPercent: 100 }])).toBe("var(--bad)");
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
