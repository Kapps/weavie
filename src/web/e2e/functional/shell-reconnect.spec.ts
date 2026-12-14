import type { Page } from "@playwright/test";
import { parseEnvelope } from "../../src/messaging/message-envelope";
import { expect, test } from "../harness/fixtures";
import { decodeTestWebSocketMessage } from "../harness/websocket-codec";

async function echo(page: Page, word: string): Promise<void> {
  await page
    .locator('.terminal-surface[data-kind="terminal:shell"] .xterm-helper-textarea')
    .focus();
  await page.keyboard.type(`echo "${word}"`);
  await page.keyboard.press("Enter");
}

function visibleResults(page: Page, word: string): Promise<number> {
  return page.evaluate((word) => {
    const term = Object.entries(window.__WEAVIE_TERMINALS__ ?? {}).find(([key]) =>
      key.endsWith(":shell"),
    )?.[1];
    if (!term) return 0;
    const buffer = term.buffer.active;
    return Array.from({ length: buffer.length }, (_, row) =>
      buffer.getLine(row)?.translateToString(true),
    ).filter((line) => line === word).length;
  }, word);
}

// Flake 2026-12-13 01:15 UTC (Windows): https://github.com/kapps/weavie/actions/runs/49048431273/job/150873580930 —
// the snapshot replayed ConPTY's 15-row repaints into the viewer's 12-row xterm, scrolling 6 copies into scrollback.
// The host now records where each PTY resize applies and sends the snapshot as {columns, rows, bytes} segments; the
// client resizes between segment writes, then fits its pane (covered on Linux by bridge.spec.ts's replay test).
// Flake 2026-12-14 07:25 UTC (macOS): https://github.com/Kapps/weavie/actions/runs/49232052791/job/151462871399 —
// the viewer's pane reported 48 columns, fitted by xterm's DOM renderer, then 52 once WebGL floored the cell width.
// Bash 3.2 redrew its two-row prompt for 48 columns, which climbs a row on a 52-column screen, so the next redraw
// painted the prompt over "before-resume". A pane now attaches its renderer before its first fit (bridge.spec.ts).
test("an interrupted shell snapshot preserves both pages' output @remote", async ({
  page,
  weavie,
}) => {
  await echo(page, "before-resume");
  await expect.poll(() => visibleResults(page, "before-resume")).toBe(1);
  const viewer = await page.context().newPage();
  const reconnect = Promise.withResolvers<void>();
  const interrupted = Promise.withResolvers<void>();
  const reportedSize = Promise.withResolvers<unknown>();
  let connection = 0;
  let disconnect!: () => void;
  await viewer.routeWebSocket("**/*", async (socket) => {
    const attempt = ++connection;
    if (attempt > 2) await reconnect.promise;
    const server = socket.connectToServer();
    disconnect = () => {
      server.close({ code: 1001 });
      socket.close({ code: 1001 });
    };
    socket.onMessage((data) => {
      if (attempt > 2) {
        const message = parseEnvelope(decodeTestWebSocketMessage(data));
        if (message?.feature.startsWith("terminal.shell.") && message.name === "resize") {
          reportedSize.resolve(message.payload);
        }
      }
      server.send(data);
    });
    server.onMessage((data) => {
      if (attempt === 2) {
        const message = parseEnvelope(decodeTestWebSocketMessage(data));
        if (message?.feature.startsWith("terminal.shell.") && message.name === "snapshot") {
          disconnect();
          interrupted.resolve();
          return;
        }
      }
      socket.send(data);
    });
  });
  try {
    await viewer.goto(weavie.url, { waitUntil: "domcontentloaded" });
    await expect.poll(() => visibleResults(viewer, "before-resume")).toBe(1);
    disconnect();
    await interrupted.promise;

    await echo(page, "while-away");
    await expect.poll(() => visibleResults(page, "while-away")).toBe(1);
    const size = (): Promise<{ columns: number; rows: number }> =>
      viewer.evaluate(() => {
        const shell = Object.entries(window.__WEAVIE_TERMINALS__ ?? {}).find(([key]) =>
          key.endsWith(":shell"),
        )![1];
        return { columns: shell.cols, rows: shell.rows };
      });
    const originalSize = await size();
    await viewer.setViewportSize({ width: 1100, height: 680 });
    await expect.poll(size).not.toEqual(originalSize);
    const offlineSize = await size();
    reconnect.resolve();
    await expect.poll(() => visibleResults(viewer, "while-away")).toBe(1);
    expect(await reportedSize.promise).toEqual(offlineSize);
    await echo(viewer, "after-resume");
    for (const client of [page, viewer]) {
      await expect.poll(() => visibleResults(client, "after-resume")).toBe(1);
      expect(await visibleResults(client, "before-resume")).toBe(1);
    }
  } finally {
    reconnect.resolve();
    await viewer.close();
  }
});
