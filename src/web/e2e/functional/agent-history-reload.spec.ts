import type { WebSocketRoute } from "@playwright/test";
import {
  decodeWebSocketMessage,
  encodeWebSocketMessage,
  initWebSocketCodec,
} from "../../src/messaging/websocket-codec";
import { activeSessionSlot, createSession, openCommandPalette } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { decodeTestWebSocketMessage } from "../harness/websocket-codec";

test("bundled native bridge restores history from the host resource bootstrap", async ({
  page,
}) => {
  await createSession(page, { branch: "native-history", provider: "fake-acp" });
  const slot = await activeSessionSlot(page);
  const composer = page.locator("[data-agent-composer] textarea");
  const transcript = page.locator('[data-surface="structured-agent"]');
  await composer.fill("restore this native conversation");
  await composer.press("Enter");
  await expect(transcript).toContainText("echo: restore this native conversation");

  // Emulate the desktop message-handler seam, retaining the real host's bundled HTML bootstrap.
  await initWebSocketCodec();
  await page.exposeFunction("__weavieTestEncode", (message: string) =>
    Array.from(encodeWebSocketMessage(message)),
  );
  await page.exposeFunction("__weavieTestDecode", (bytes: number[]) =>
    decodeWebSocketMessage(new Uint8Array(bytes)),
  );
  await page.addInitScript(() => {
    const codec = window as typeof window & {
      __weavieTestEncode: (message: string) => Promise<number[]>;
      __weavieTestDecode: (bytes: number[]) => Promise<string>;
    };
    const endpoint = new URL("weavie-bridge", window.location.href);
    endpoint.protocol = "ws:";
    const socket = new WebSocket(endpoint);
    socket.binaryType = "arraybuffer";
    const opened = new Promise<void>((resolve) => {
      socket.onopen = () => resolve();
    });
    let sending = opened;
    let receiving = Promise.resolve();
    socket.onmessage = (event) => {
      receiving = receiving.then(async () => {
        const message = await codec.__weavieTestDecode(Array.from(new Uint8Array(event.data)));
        window.__weavieReceive?.(message);
      });
    };
    window.__weaviePostMessage = (message: string) => {
      sending = sending.then(async () => {
        socket.send(new Uint8Array(await codec.__weavieTestEncode(message)));
      });
    };
  });
  const history = page.waitForResponse((response) => {
    const url = new URL(response.url());
    return url.pathname.endsWith("/weavie-agent-history") && url.searchParams.get("slot") === slot;
  });
  await page.reload({ waitUntil: "domcontentloaded" });
  const response = await history;
  expect(response.status()).toBe(200);
  expect(new URL(response.url()).searchParams.has("token")).toBe(false);
  await expect(transcript).toContainText("echo: restore this native conversation");
  await expect(page.locator(".toast-msg", { hasText: "History for" })).toHaveCount(0);
  await composer.fill("native messaging still works");
  await composer.press("Enter");
  await expect(transcript).toContainText("echo: native messaging still works");
});

test("incomplete HTTP history can be reloaded while agent messaging stays connected @cross", async ({
  page,
}) => {
  await createSession(page, { branch: "history-reload", provider: "fake-acp" });
  const slot = await activeSessionSlot(page);
  const composer = page.locator("[data-agent-composer] textarea");
  const transcript = page.locator('[data-surface="structured-agent"]');
  await composer.fill("remember this response");
  await composer.press("Enter");
  await expect(transcript).toContainText("echo: remember this response");

  let requests = 0;
  await page.route("**/weavie-agent-history?**", async (route) => {
    if (new URL(route.request().url()).searchParams.get("slot") !== slot) {
      await route.continue();
      return;
    }
    requests++;
    if (requests !== 1) {
      await route.continue();
      return;
    }
    const response = await route.fetch();
    const firstBatch = (await response.text()).split("\n")[0]!;
    await route.fulfill({ response, body: `${firstBatch}\n` });
  });
  await page.reload({ waitUntil: "domcontentloaded" });
  const failure = page.locator(".toast-msg", { hasText: "History for" });
  await expect(failure).toContainText("incomplete");
  await expect(failure).toContainText("Reload Agent History");
  await expect(failure).not.toContainText("Alt+Shift+R");
  await expect(transcript).toContainText("echo: remember this response");
  await expect(page.locator(".footer-network-problem")).toHaveCount(0);

  await composer.fill("messaging still works");
  await composer.press("Enter");
  await expect(transcript).toContainText("echo: messaging still works");
  expect(requests).toBe(1);
  await composer.focus();
  await openCommandPalette(page);
  await page.locator(".tb-omnibar-input").fill(">Reload Agent History");
  const reload = page.locator(".tb-omnibar-row", { hasText: "Reload Agent History" });
  await expect(reload).toBeVisible();
  await expect(reload.locator(".tb-row-keys")).toHaveCount(0);
  await page.locator(".tb-omnibar-input").press("Enter");
  await expect.poll(() => requests).toBe(2);
  await expect(failure).toHaveCount(0);
  await expect(transcript).toContainText("echo: remember this response");
  await expect(transcript).toContainText("echo: messaging still works");
  await expect(page.locator(".footer-network-problem")).toHaveCount(0);
});

test("a page reload recovers an accepted prompt whose receipt never reached the composer", async ({
  page,
}) => {
  await createSession(page, { branch: "missed-receipt", provider: "fake-acp" });
  await page.routeWebSocket("**/*", (socket) => {
    socket.connectToServer().onMessage((data) => {
      const message = JSON.parse(decodeTestWebSocketMessage(data));
      if (message.feature !== "agent" || message.name !== "submissionState") socket.send(data);
    });
  });
  await page.reload();
  const composer = page.locator("[data-agent-composer] textarea");
  const transcript = page.locator('[data-surface="structured-agent"]');
  await composer.fill("sent before reload");
  await composer.press("Enter");
  await expect(transcript).toContainText("echo: sent before reload");
  await expect(composer).toHaveValue("sent before reload");

  await page.reload();
  await expect(transcript).toContainText("echo: sent before reload");
  await expect(composer).toHaveValue("");
});

test("reconnect uses completed HTTP history revision without duplicating live output @cross", async ({
  page,
}) => {
  await createSession(page, { branch: "history-reconnect", provider: "fake-acp" });
  const slot = await activeSessionSlot(page);
  const composer = page.locator("[data-agent-composer] textarea");
  const transcript = page.locator('[data-surface="structured-agent"]');
  await composer.fill("loaded history");
  await composer.press("Enter");
  await expect(transcript).toContainText("echo: loaded history");

  let bridge: WebSocketRoute | undefined;
  const reads: Array<{ knownRevision: string | null; revision: number }> = [];
  await page.routeWebSocket("**/*", (socket) => {
    bridge = socket;
    socket.connectToServer();
  });
  await page.route("**/weavie-agent-history?**", async (route) => {
    const url = new URL(route.request().url());
    if (url.searchParams.get("slot") !== slot) {
      await route.continue();
      return;
    }
    const response = await route.fetch();
    const batch = JSON.parse((await response.text()).split("\n")[0]!);
    reads.push({ knownRevision: url.searchParams.get("knownRevision"), revision: batch.revision });
    await route.fulfill({ response });
  });
  await page.reload({ waitUntil: "domcontentloaded" });
  await expect(transcript).toContainText("echo: loaded history");
  await composer.fill("new live response");
  await composer.press("Enter");
  await expect(transcript).toContainText("echo: new live response");
  await bridge!.close();
  await expect.poll(() => reads.length).toBe(2);
  expect(reads[1]!.knownRevision).toBe(String(reads[0]!.revision));
  await expect(page.locator(".footer-network-problem")).toHaveCount(0);
  await expect(
    transcript.locator(".agent-tone-assistant", { hasText: "echo: loaded history" }),
  ).toHaveCount(1);
  await expect(
    transcript.locator(".agent-tone-assistant", { hasText: "echo: new live response" }),
  ).toHaveCount(1);
});

test("restored tool output is fetched only when expanded", async ({ page }) => {
  await createSession(page, { branch: "deferred-tool-output", provider: "fake-acp" });
  const slot = await activeSessionSlot(page);
  const transcript = page.locator('[data-surface="structured-agent"]');
  const composer = page.locator("[data-agent-composer] textarea");
  await composer.fill("tool-content");
  await composer.press("Enter");
  const activity = transcript.locator(".agent-entry-activity").last();
  await expect(activity).toBeVisible();

  const history = Promise.withResolvers<string>();
  await page.route(/\/weavie-agent-history\?/, async (route) => {
    const response = await route.fetch();
    const body = await response.text();
    if (new URL(route.request().url()).searchParams.get("slot") === slot) history.resolve(body);
    await route.fulfill({ response, body });
  });
  await page.reload({ waitUntil: "domcontentloaded" });
  const restored = await history.promise;
  expect(restored).toContain("Rich tool content");
  expect(restored).not.toContain("tool text");

  await activity.locator("summary").first().click();
  const step = activity.locator(".agent-activity-step", { hasText: "Rich tool content" });
  await step.getByText("show output", { exact: true }).click();
  const output = step.locator(".agent-tool-output");
  await expect(output).toContainText("tool text");
  await expect(output).toContainText("embedded text");
  await expect(output.locator("img.agent-entry-media")).toHaveCount(1);
});
