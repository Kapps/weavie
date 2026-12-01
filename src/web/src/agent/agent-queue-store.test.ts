import { describe, expect, it, vi } from "vitest";

// The label is pure; stubbing the feature stream keeps the DOM-dependent bridge out of a node-environment test.
vi.mock("../messaging/session-feature-value", () => ({
  createSessionFeatureValue: () => () => null,
}));

const { queuedSubmissionLabel } = await import("./agent-queue-store");

describe("queuedSubmissionLabel", () => {
  const user = { kind: "user" } as const;
  it("reads as the submitted text", () => {
    expect(queuedSubmissionLabel({ id: "q", text: "/compact", attachments: 0, origin: user })).toBe(
      "/compact",
    );
  });

  it("counts the images of an attachment-only submission", () => {
    expect(queuedSubmissionLabel({ id: "q", text: "", attachments: 1, origin: user })).toBe(
      "1 image",
    );
    expect(queuedSubmissionLabel({ id: "q", text: "", attachments: 3, origin: user })).toBe(
      "3 images",
    );
    expect(
      queuedSubmissionLabel({
        id: "q",
        text: "ping",
        attachments: 0,
        origin: { kind: "session", id: "a", title: "auth" },
      }),
    ).toBe("From auth: ping");
  });
});
