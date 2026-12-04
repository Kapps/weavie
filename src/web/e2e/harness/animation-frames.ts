import type { Locator, Page } from "@playwright/test";

/** Holds rendering callbacks so tests can order input ahead of stale focus work. */
export async function withHeldAnimationFrames(
  page: Page,
  run: (release: () => Promise<void>) => Promise<void>,
): Promise<void> {
  const frames = await page.evaluateHandle(() => {
    const request = window.requestAnimationFrame.bind(window);
    const cancel = window.cancelAnimationFrame.bind(window);
    const pending = new Map<number, FrameRequestCallback>();
    window.requestAnimationFrame = (callback) => {
      const handle = request(() => {});
      pending.set(handle, callback);
      return handle;
    };
    window.cancelAnimationFrame = (handle) => {
      pending.delete(handle);
      cancel(handle);
    };
    return {
      release: async () => {
        window.requestAnimationFrame = request;
        window.cancelAnimationFrame = cancel;
        for (const callback of pending.values()) request(callback);
        pending.clear();
        await new Promise<void>((resolve) => request(() => resolve()));
      },
    };
  });
  const release = (): Promise<void> => frames.evaluate((held) => held.release());
  try {
    await run(release);
  } finally {
    await release();
    await frames.dispose();
  }
}

/** Resolves once every animation and transition running in `element` or below it has finished. */
export async function animationsFinished(element: Locator): Promise<void> {
  await element.evaluate(async (root) => {
    const running = () =>
      root
        .getAnimations({ subtree: true })
        .filter((animation) => animation.playState !== "finished");
    // A retargeted transition cancels (rejecting `finished`) and its replacement is awaited on the next pass.
    for (let pending = running(); pending.length > 0; pending = running()) {
      await Promise.allSettled(pending.map((animation) => animation.finished));
    }
  });
}
