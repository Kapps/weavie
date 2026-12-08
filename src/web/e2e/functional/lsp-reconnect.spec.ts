import { existsSync } from "node:fs";
import { rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { WebSocketRoute } from "@playwright/test";
import { openFile, pressDocumentEnd, typeInEditor } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import type { WeavieWindow } from "../harness/weavie-window";

test("language features recover once a dropped link is restored", async ({ page, weavie }) => {
  const sockets: WebSocketRoute[] = [];
  let outage = Promise.resolve();
  await page.routeWebSocket("**/*", async (socket) => {
    await outage;
    const server = socket.connectToServer();
    sockets.push(socket);
    socket.onMessage((data) => server.send(data));
    server.onMessage((data) => socket.send(data));
  });
  await page.addInitScript(() => {
    const toasts: string[] = [];
    (window as unknown as { __toasts: string[] }).__toasts = toasts;
    new MutationObserver((records) => {
      for (const node of records.flatMap((record) => [...record.addedNodes])) {
        if (node instanceof Element) {
          for (const toast of node.matches(".toast") ? [node] : node.querySelectorAll(".toast"))
            toasts.push(toast.textContent ?? "");
        }
      }
    }).observe(document, { childList: true, subtree: true });
  });
  await page.reload({ waitUntil: "domcontentloaded" });

  await Promise.all([
    writeFile(join(weavie.workspace, "Widget.cs"), "public sealed class Widget {}\n"),
    writeFile(
      join(weavie.workspace, "Program.cs"),
      "public static class Program\n{\n    public static Widget Make() => new Widget();\n}\n// beforetypoo\n",
    ),
  ]);
  await openFile(page, "Program.cs");
  // The fake server writes this once the client has taken its definition registration.
  const ready = join(weavie.workspace, ".fake-lsp-ready");
  await expect.poll(() => existsSync(ready)).toBe(true);
  const misspelled = (text: string) =>
    page.locator(".view-lines .weavie-misspelling").filter({ hasText: text });
  await expect(misspelled("beforetypoo")).toHaveCount(1);

  const restore = Promise.withResolvers<void>();
  outage = restore.promise;
  const dropped = sockets.splice(0);
  for (const socket of dropped) socket.close({ code: 1001 });
  await expect(page.locator(".toast", { hasText: /reconnect/i }).first()).toBeVisible();

  await pressDocumentEnd(page);
  await typeInEditor(page, "// outagetypoo");
  await rm(ready);
  restore.resolve();

  await expect.poll(() => existsSync(ready)).toBe(true);
  await expect(misspelled("outagetypoo")).toHaveCount(1);
  await expect(misspelled("beforetypoo")).toHaveCount(1);
  await page.evaluate(() => {
    const editor = (window as WeavieWindow).__WEAVIE_EDITOR__;
    if (editor === undefined) throw new Error("editor handle not available");
    editor.focus();
    editor.setPosition({ lineNumber: 3, column: 20 });
  });
  await page.keyboard.press("F12");
  await expect(page.locator(".editor")).toHaveAttribute("data-active-file", /Widget\.cs$/);
  const toasts = await page.evaluate(() => (window as unknown as { __toasts: string[] }).__toasts);
  expect(toasts.filter((text) => text.includes("Spell check failed"))).toEqual([]);
});
