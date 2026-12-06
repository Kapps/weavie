import { afterEach, expect, it, vi } from "vitest";
import type { AgentUsageLimit } from "../bridge";
import { formatLimitAlert } from "./AgentUsageFormat";
import { mostUrgentLimit, observeLiveLimits } from "./live-usage-limits";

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

it("shows the reached limit, then the fullest warning, and stays quiet for allowed windows", () => {
  const allowed: AgentUsageLimit = { ...weekly, status: "allowed", usedPercent: 99 };
  const unknown = { ...weekly, usedPercent: null };
  expect(mostUrgentLimit([allowed])).toBeUndefined();
  expect(mostUrgentLimit([unknown])).toBe(unknown);
  expect(mostUrgentLimit([allowed, unknown, weekly])).toBe(weekly);
  expect(mostUrgentLimit([weekly, fiveHour])).toBe(fiveHour);
  expect(formatLimitAlert(weekly)).toBe("Weekly limit · 95% used");
  expect(formatLimitAlert(unknown)).toBe("Weekly limit · approaching limit");
  expect(formatLimitAlert(fiveHour)).toBe("5-hour limit reached");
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
