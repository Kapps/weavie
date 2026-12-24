import { describe, expect, it, vi } from "vitest";

vi.mock("../../bridge", () => ({ registerSessionFeature: () => () => {} }));
vi.mock("../../commands/registry", () => ({ dispatchCommandInSession: vi.fn() }));

import {
  closeNotice,
  noticesOf,
  type PullRequestSync,
  type ReviewBaseFetch,
  type ReviewRemote,
  receiveBase,
  receiveSync,
} from "./review-updates";

const TARGET = "origin/main";
const start: ReviewRemote = { sync: null, base: null, rechecking: false, closed: new Set() };

const standing = (behind: number, own: number, forcePushed: boolean): PullRequestSync => {
  const outOfDate = behind > 0 || forcePushed;
  return {
    revision: "here",
    head: `head-${behind}-${forcePushed}`,
    standing: { behind, own, forcePushed, outOfDate, canPull: outOfDate && own === 0 },
    error: null,
    failures: 0,
  };
};
const failed = (failures: number): PullRequestSync => ({
  revision: null,
  head: null,
  standing: null,
  error: "offline",
  failures,
});
const fetch = (state: ReviewBaseFetch["fetch"], error: string | null): ReviewBaseFetch => ({
  target: TARGET,
  fetch: state,
  error,
});

const pullOf = (sync: PullRequestSync) => noticesOf(receiveSync(start, sync), TARGET).pull;

describe("the pull request bar", () => {
  it("says what is new, and offers Pull only when nothing here would be lost", () => {
    expect(pullOf(standing(1, 0, false))).toEqual({ text: "1 new commit", canPull: true });
    expect(pullOf(standing(1, 0, true))).toEqual({ text: "Force-pushed", canPull: true });
    expect(pullOf(standing(2, 3, false))).toEqual({
      text: "2 new commits · 3 local commits",
      canPull: false,
    });
  });

  it("stays away while only this checkout has commits", () => {
    expect(pullOf(standing(0, 3, false))).toBeNull();
    expect(pullOf(standing(0, 0, false))).toBeNull();
  });

  it("once closed, returns when the pull request changes again", () => {
    const closed = closeNotice(receiveSync(start, standing(1, 0, false)), TARGET, "pull");
    expect(noticesOf(receiveSync(closed, standing(1, 0, false)), TARGET).pull).toBeNull();
    expect(noticesOf(receiveSync(closed, standing(2, 0, false)), TARGET).pull).not.toBeNull();
  });
});

describe("the failed check bar", () => {
  it("names each reason once, and only for the base this review compares with", () => {
    const both = receiveBase(receiveSync(start, failed(1)), fetch("failed", "offline"));
    expect(noticesOf(both, TARGET).failure).toEqual({ reason: "offline", checking: false });
    const base = receiveBase(start, fetch("failed", "timed out"));
    expect(noticesOf(base, TARGET).failure?.reason).toBe("timed out");
    expect(noticesOf(base, "origin/other").failure).toBeNull();
    expect(noticesOf(base, null).failure).toBeNull();
  });

  it("stays, showing the check under way, until the retry answers", () => {
    const retrying = receiveBase(
      receiveBase(start, fetch("failed", "offline")),
      fetch("fetching", null),
    );
    expect(noticesOf(retrying, TARGET).failure).toEqual({ reason: "offline", checking: true });
    expect(noticesOf(receiveBase(retrying, fetch("fetched", null)), TARGET).failure).toBeNull();
    const asked = { ...receiveSync(start, failed(1)), rechecking: true };
    expect(noticesOf(asked, TARGET).failure?.checking).toBe(true);
    expect(noticesOf(receiveSync(asked, failed(2)), TARGET).failure?.checking).toBe(false);
  });

  it("once closed, returns for a failure after a check that worked", () => {
    const closed = closeNotice(receiveSync(start, failed(1)), TARGET, "failure");
    expect(noticesOf(receiveSync(closed, failed(2)), TARGET).failure).toBeNull();
    const worked = receiveSync(closed, standing(0, 0, false));
    expect(noticesOf(receiveSync(worked, failed(1)), TARGET).failure).not.toBeNull();
  });
});
