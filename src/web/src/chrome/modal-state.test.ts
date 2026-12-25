import { afterEach, describe, expect, it, vi } from "vitest";
import { evaluateWhen } from "../commands/context";
import {
  type ModalClaim,
  modalActive,
  onModalOpened,
  requestModal,
  stackModal,
} from "./modal-state";

const claims: ModalClaim[] = [];

afterEach(() => {
  for (const claim of claims.splice(0).reverse()) {
    claim.release();
  }
});

describe("modal state", () => {
  it("shows one modal at a time and preserves queued requests", () => {
    const first = vi.fn();
    const second = vi.fn();
    const firstClaim = requestModal(first);
    const secondClaim = requestModal(second);
    claims.push(firstClaim, secondClaim);

    expect(first).toHaveBeenCalledOnce();
    expect(second).not.toHaveBeenCalled();
    expect(modalActive()).toBe(true);
    expect(evaluateWhen("modalOpen")).toBe(true);

    firstClaim.release();
    expect(second).toHaveBeenCalledOnce();
    expect(evaluateWhen("modalOpen")).toBe(true);

    secondClaim.release();
    expect(modalActive()).toBe(false);
    expect(evaluateWhen("modalOpen")).toBe(false);
  });

  it("stacks a modal its control opened, and gives the keyboard back when it closes", () => {
    const below = requestModal(() => {});
    const queued = vi.fn();
    const waiting = requestModal(queued);
    const above = stackModal(() => {});
    claims.push(below, waiting, above);

    expect([below.onTop(), above.onTop()]).toEqual([false, true]);
    above.release();
    expect(below.onTop()).toBe(true);
    expect(queued).not.toHaveBeenCalled();

    below.release();
    expect(queued).toHaveBeenCalledOnce();
  });

  it("notifies transient overlays as each queued modal becomes active", () => {
    const opened = vi.fn();
    const unsubscribe = onModalOpened(opened);
    const firstClaim = requestModal(() => {});
    const secondClaim = requestModal(() => {});
    claims.push(firstClaim, secondClaim);

    expect(opened).toHaveBeenCalledOnce();
    firstClaim.release();
    expect(opened).toHaveBeenCalledTimes(2);

    unsubscribe();
  });
});
