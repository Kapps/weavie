import { expect, test } from "../harness/fixtures";
import { decodeTestWebSocketMessage } from "../harness/websocket-codec";

// A client xterm that mounts onto an already-running claude (page reload, background-loaded session viewed
// later) has missed the modes claude set at startup — most visibly `?1049h`, without which the fullscreen TUI
// renders into the normal buffer and grows phantom scrollback (the claude-pane scrollbar bug). The host must
// replay latched modes to the reattaching client (TerminalController.OnReady). Pane remount logic is
// transport-irrelevant, so this runs on headless only.

// Enter the alt screen, hide the cursor, enable bracketed paste, set a title — then stay alive as a healthy
// long-running TUI so the reload below reattaches to the same live child.
test.use({
  fakeScript: {
    steps: [
      {
        op: "print",
        text: "\u001b]0;fake tui\u0007\u001b[?1049h\u001b[?25l\u001b[?2004h✳ fake fullscreen",
      },
      { op: "sleep", ms: 600_000 },
    ],
  },
});

function claudeBufferType(page: import("@playwright/test").Page): Promise<string | null> {
  return page.evaluate(() => {
    const entry = Object.entries(window.__WEAVIE_TERMINALS__ ?? {}).find(([key]) =>
      key.endsWith(":claude"),
    );
    return entry ? entry[1].buffer.active.type : null;
  });
}

// Flaked 2026-12-07 04:43 UTC (https://github.com/Kapps/weavie/actions/runs/47751291216): xterm stayed "normal" after
// reload; cause not found locally, so a failure attaches the terminal.agent frames and every xterm's buffer type.
test("a reloaded page's claude pane re-enters the alt screen", async ({ page }, testInfo) => {
  const frames: string[] = [];
  page.on("websocket", (socket) => {
    const record = (direction: string, payload: string | Buffer): void => {
      if (typeof payload === "string") return;
      const text = decodeTestWebSocketMessage(payload);
      if (text.includes("terminal.agent"))
        frames.push(`${Date.now()} ${direction} ${text.slice(0, 300)}`);
    };
    socket.on("framesent", (frame) => record(">", frame.payload));
    socket.on("framereceived", (frame) => record("<", frame.payload));
  });
  // The live child put the first client's xterm into the alt buffer.
  await expect.poll(() => claudeBufferType(page), { timeout: 20_000 }).toBe("alternate");

  // Reload: a fresh xterm mounts onto the same live child — the exact reattach the bug lives in. Without the
  // mode replay it stays "normal" (claude never re-emits ?1049h) and the TUI leaks into scrollback.
  frames.push(`${Date.now()} reload`);
  await page.reload({ waitUntil: "domcontentloaded" });
  try {
    await expect.poll(() => claudeBufferType(page), { timeout: 20_000 }).toBe("alternate");
  } catch (error) {
    const terminals = await page
      .evaluate(() =>
        Object.entries(window.__WEAVIE_TERMINALS__ ?? {}).map(
          ([key, term]) => `${key} ${term.buffer.active.type}`,
        ),
      )
      .catch((evaluateError: unknown) => [`terminals unreadable: ${String(evaluateError)}`]);
    await testInfo.attach("terminal-replay.txt", {
      body: [...terminals, "", ...frames].join("\n"),
      contentType: "text/plain",
    });
    throw error;
  }
});
