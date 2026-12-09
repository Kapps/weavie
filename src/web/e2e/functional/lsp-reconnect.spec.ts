import { existsSync } from "node:fs";
import { readFile, rm, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { WebSocketRoute } from "@playwright/test";
import { openFile, pressDocumentEnd, typeInEditor } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import type { WeavieWindow } from "../harness/weavie-window";

test("language features recover once a dropped link is restored", async ({ page, weavie }) => {
  const links: WebSocketRoute[][] = [];
  let outage = Promise.resolve();
  await page.routeWebSocket("**/*", async (socket) => {
    await outage;
    const server = socket.connectToServer();
    links.push([socket, server]);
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
  // The fake server writes its process id here once the client has taken its definition registration.
  const ready = join(weavie.workspace, ".fake-lsp-ready");
  await expect.poll(() => existsSync(ready)).toBe(true);
  const misspelled = (text: string) =>
    page.locator(".view-lines .weavie-misspelling").filter({ hasText: text });
  await expect(misspelled("beforetypoo")).toHaveCount(1);

  const restore = Promise.withResolvers<void>();
  outage = restore.promise;
  for (const end of links.splice(0).flat()) void end.close({ code: 1001 });
  await expect(page.locator(".toast", { hasText: /reconnect/i }).first()).toBeVisible();

  await pressDocumentEnd(page);
  await typeInEditor(page, "// outagetypoo");
  await rm(ready);
  restore.resolve();

  // Comments are underlined with no tokens at all, so the restarted server must also be asked for them.
  const read = (path: string): Promise<string> =>
    readFile(path, "utf8").catch((error: NodeJS.ErrnoException) => {
      if (error.code !== "ENOENT") throw error;
      return "";
    });
  await expect.poll(() => read(ready)).toMatch(/^\d+$/);
  const restarted = await read(ready);
  await expect
    .poll(() => read(join(weavie.workspace, ".fake-lsp-semantic-requests")))
    .toMatch(new RegExp(`^${restarted} .*Program\\.cs$`, "m"));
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
