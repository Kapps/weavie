import { EOL } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { expect, type Locator, type Page } from "@playwright/test";
import type { CommandInfo } from "../src/commands/types";
import { test } from "./harness/network-fixtures";
import { MockHost, mockSession } from "./mock-host";

const distDir = join(dirname(fileURLToPath(import.meta.url)), "..", "dist");

// Each fenced block in an agent reply carries a copy button that copies the block's exact contents, and the
// Copy Code command (unbound by default; bound here as a user would) copies the focused block or, with none
// focused, the newest one. Inline code shows the same button while the pointer is over it, and the command copies
// that code, or the code around a focused link, first.

const acpSession = mockSession("cx", "acp", "acp");
const COPY_COMMAND = "weavie.agent.copyCodeBlock";
const CURL = [
  "curl -X POST http://localhost:8080/events \\",
  '  -H "Content-Type: application/json" \\',
  '  -d \'{"type": "test"}\'',
].join("\n");
const WATCH = "    tail -f events.log\n    grep test events.log";
const MARKDOWN = [
  "Send a test event:",
  "",
  "```sh",
  CURL,
  "```",
  "",
  "Then watch:",
  "",
  "```",
  WATCH,
  "```",
].join("\n");

test.use({ permissions: ["clipboard-read", "clipboard-write"] });

test.describe("agent code block copy", () => {
  let host: MockHost;

  test.beforeEach(async () => {
    host = await MockHost.start({ distDir, sessions: [acpSession] });
  });

  test.afterEach(async () => {
    await host.close();
  });

  const clipboard = (page: Page): Promise<string> =>
    page.evaluate(() => navigator.clipboard.readText());

  const publishCopyCommand = (): void => {
    host.publishHost("commands", "catalog", {
      commands: [
        {
          id: COPY_COMMAND,
          title: "Copy Code",
          runsIn: "web",
          owner: "backend",
          executionLane: COPY_COMMAND,
          scope: "session",
          description: "",
          aliases: [],
          showInPalette: true,
          when: "agentFocused",
          keys: ["alt+c"],
        } satisfies CommandInfo,
      ],
      keybindings: [{ key: "alt+c", command: COPY_COMMAND, when: "agentFocused" }],
    });
  };

  test("copies a block's exact contents from its button or the shortcut", async ({ page }) => {
    await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
    await host.waitUntilConnected();
    publishCopyCommand();
    host.publishAgentPane(acpSession.address, {
      providerId: "acp",
      type: "item-completed",
      itemId: "m1",
      itemType: "agentMessage",
      status: "completed",
      text: MARKDOWN,
    });

    const blocks = page.locator(".agent-markdown .agent-code-block");
    await expect(blocks).toHaveCount(2);
    const first = blocks.first().locator(".agent-code-copy");
    await blocks.first().hover();
    await expect(first).toHaveCSS("opacity", "1");
    await first.hover();
    await expect(first).toHaveAttribute("title", "Copy code (Alt+C)");
    await first.click();
    await expect.poll(() => clipboard(page)).toBe(CURL.replaceAll("\n", EOL));
    await expect(first).toHaveClass(/copied/);
    await expect(first).toHaveAttribute("title", "Copied");
    await expect(first).not.toHaveClass(/copied/);

    await page.locator("[data-agent-composer] textarea").focus();
    await page.keyboard.press("Alt+C");
    await expect.poll(() => clipboard(page)).toBe(WATCH.replaceAll("\n", EOL));
    await expect(blocks.last().locator(".agent-code-copy")).toHaveClass(/copied/);

    await first.focus();
    await page.keyboard.press("Alt+C");
    await expect.poll(() => clipboard(page)).toBe(CURL.replaceAll("\n", EOL));
  });

  test("inline code shows a copy button on hover that moves no text and opens no link", async ({
    page,
  }) => {
    await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
    await host.waitUntilConnected();
    publishCopyCommand();
    const command = "dotnet build src/Weavie.Headless --configuration Release --no-restore -v q";
    host.publishAgentPane(acpSession.address, {
      providerId: "acp",
      type: "item-completed",
      itemId: "m1",
      itemType: "agentMessage",
      status: "completed",
      text: [
        `Run \`${command}\` twice, then read [\`the notes\`](docs/notes.md) or [the guide](docs/guide.md).`,
        "",
        "| Setting | Where |",
        "|---|---|",
        `| \`2\` | \`src/${"deep/".repeat(40)}file.ts\` |`,
        "",
        "```",
        WATCH,
        "```",
        "",
        "Or `alpha`, [the next](docs/next.md).",
      ].join("\n"),
    });
    const reply = page.locator(".agent-markdown", { hasText: "twice" });
    const code = reply.locator("code");
    const copy = reply
      .getByRole("button", { name: "Copy code" })
      .and(page.locator(".agent-inline-copy-button"));
    await expect(code).toHaveCount(6);
    const layout = () =>
      reply.evaluate((root) =>
        [root, ...root.querySelectorAll("p, td, code")].map((element) => {
          const { x, y, width, height } = element.getBoundingClientRect();
          return [x, y, width, height, element.scrollWidth];
        }),
      );
    const before = await layout();
    const hoverLine = async (element: Locator, line: number) => {
      const start = await element.evaluate((node, index) => {
        const { x, y } = [...node.getClientRects()].at(index)!;
        return { x, y };
      }, line);
      await page.mouse.move(start.x + 8, start.y + 8);
    };
    // The way a hand gets there: over everything between the pointer and the button.
    const pressCopy = async () => {
      const { x, y, width, height } = (await copy.boundingBox())!;
      await page.mouse.move(x + width / 2, y + height / 2, { steps: 20 });
      await page.mouse.down();
      await page.mouse.up();
    };

    // A command wrapped over lines, a link, a one-letter cell, and a path cut off by its table's edge.
    const texts = [command, "the notes", "2", `src/${"deep/".repeat(40)}file.ts`];
    for (const [index, text] of texts.entries()) {
      await hoverLine(code.nth(index), 0);
      await expect(copy).toHaveCount(1);
      expect(await layout()).toEqual(before);
      const [button, edge] = [(await copy.boundingBox())!, (await reply.boundingBox())!];
      expect(button.x + button.width).toBeLessThanOrEqual(edge.x + edge.width + 0.5);
      await pressCopy();
      await expect.poll(() => clipboard(page)).toBe(text);
      await expect(copy).toHaveClass(/copied/);
      await page.locator("[data-agent-composer] textarea").hover();
      await expect(copy).toHaveCount(0);
    }
    await code.nth(4).hover();
    await expect(copy).toHaveCount(0);

    // Beside a link, the button stays over its own code and leaves the link its presses.
    await hoverLine(code.last(), 0);
    const [own, beside] = [(await code.last().boundingBox())!, (await copy.boundingBox())!];
    expect(beside.x + beside.width).toBeCloseTo(own.x + own.width, 0);

    // The button follows the pointer to another line of the same code.
    await hoverLine(code.first(), 0);
    const first = (await copy.boundingBox())!;
    await hoverLine(code.first(), -1);
    await expect.poll(async () => (await copy.boundingBox())!.y).toBeGreaterThan(first.y + 10);

    // Following the pointer along one line measures nothing.
    await hoverLine(code.first(), 0);
    await page.evaluate(() => {
      const measure = Element.prototype.getClientRects;
      Object.assign(window, { measured: 0 });
      Element.prototype.getClientRects = function () {
        (window as unknown as { measured: number }).measured++;
        return measure.call(this);
      };
    });
    const at = (await copy.boundingBox())!;
    await page.mouse.move(at.x - 10, at.y + 8, { steps: 20 });
    expect(await page.evaluate(() => (window as unknown as { measured: number }).measured)).toBe(0);
    await expect(copy).toHaveCount(1);

    // It stays in view while its table scrolls or narrows under a resting pointer.
    const path = code.nth(3);
    const table = reply.locator("table");
    const atEdge = () =>
      expect
        .poll(async () => {
          const [button, box] = [(await copy.boundingBox())!, (await table.boundingBox())!];
          return button.x + button.width - box.x - box.width;
        })
        .toBeCloseTo(0, 0);
    await hoverLine(path, 0);
    await page.mouse.wheel(540, 0);
    await expect.poll(() => table.evaluate((element) => element.scrollLeft)).toBeGreaterThan(400);
    await atEdge();
    const wide = (await table.boundingBox())!.width;
    const viewport = page.viewportSize()!;
    await page.setViewportSize({ ...viewport, width: viewport.width - 200 });
    await expect.poll(async () => (await table.boundingBox())!.width).toBeLessThan(wide);
    await atEdge();
    await pressCopy();
    await expect.poll(() => clipboard(page)).toBe(texts[3]);

    // The command copies the code under the pointer, whatever has focus.
    const composer = page.locator("[data-agent-composer] textarea");
    const inCode = code.first().getByRole("link");
    const aroundCode = reply.getByRole("link", { name: "the notes" });
    await inCode.focus();
    await hoverLine(code.nth(1), 0);
    await expect(copy).toHaveAttribute("title", "Copy code (Alt+C)");
    await page.keyboard.press("Alt+C");
    await expect.poll(() => clipboard(page)).toBe("the notes");
    // With no code under it, the command copies the code in or around the focused link.
    await composer.hover();
    await page.keyboard.press("Alt+C");
    await expect.poll(() => clipboard(page)).toBe(command);
    await expect(page.locator(".toast-msg")).toHaveText("Code copied.");
    await aroundCode.focus();
    await page.keyboard.press("Alt+C");
    await expect.poll(() => clipboard(page)).toBe("the notes");
    // Focus moving on leaves the button of the code under the pointer alone.
    await hoverLine(code.first(), 0);
    await inCode.focus();
    await expect(copy).toHaveCount(1);
    await page.keyboard.press("Alt+C");
    await expect.poll(() => clipboard(page)).toBe(command);

    // The first file any press opens is the one pressed here.
    await reply.getByRole("link", { name: "the guide" }).click();
    const reveal = await host.waitForSession(acpSession.address, "event", "files", "reveal");
    expect(reveal.payload).toMatchObject({ path: "docs/guide.md" });
  });
});
