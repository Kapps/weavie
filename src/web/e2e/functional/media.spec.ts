import { mkdirSync, readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import WebSocket from "ws";
import { canonicalFsPath, samePath } from "../../src/editor/fs-path";
import {
  decodeWebSocketMessage,
  encodeWebSocketMessage,
  initWebSocketCodec,
} from "../../src/messaging/websocket-codec";
import {
  activeSessionSlot,
  createSession,
  openFile,
  waitForSessionSwitch,
} from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { PIXEL_BLUE, PIXEL_RED } from "../harness/git-workspace";
import { LANDSCAPE_PNG } from "../harness/media-fixtures";
import { persistedOpenTabs, persistedSessions } from "../harness/persisted-sessions";

interface SessionAddress {
  slot: string;
  incarnation: string;
}

async function selectedSessionAddress(
  page: import("@playwright/test").Page,
  hostUrl: string,
  token: string,
): Promise<SessionAddress> {
  const slot = await page.locator(".session-chip.active").getAttribute("data-session-slot");
  if (slot === null) {
    throw new Error("the selected session chip has no slot");
  }

  const endpoint = new URL(hostUrl);
  endpoint.protocol = endpoint.protocol === "https:" ? "wss:" : "ws:";
  endpoint.pathname = "/weavie-bridge";
  endpoint.search = new URLSearchParams({ token }).toString();
  await initWebSocketCodec();
  const socket = new WebSocket(endpoint);
  socket.binaryType = "arraybuffer";
  return new Promise<SessionAddress>((resolve, reject) => {
    socket.on("error", reject);
    socket.on("open", () => {
      socket.send(
        encodeWebSocketMessage(
          JSON.stringify({
            scope: "host",
            session: null,
            kind: "request",
            requestId: "media-test-hello",
            feature: "connection",
            name: "hello",
            payload: {},
            error: null,
          }),
        ),
      );
    });
    socket.on("message", (data) => {
      const envelope = JSON.parse(decodeWebSocketMessage(new Uint8Array(data as ArrayBuffer))) as {
        kind?: string;
        requestId?: string;
        payload?: { sessions?: { id: string; address: SessionAddress | null }[] };
      };
      if (envelope.kind !== "response" || envelope.requestId !== "media-test-hello") {
        return;
      }
      const address = envelope.payload?.sessions?.find((session) => session.id === slot)?.address;
      socket.close();
      if (address === null || address === undefined) {
        reject(new Error(`the selected session '${slot}' is not live`));
      } else {
        resolve(address);
      }
    });
  });
}

// Opens `path` as the host would, for a file Go-to-File doesn't list.
async function openPath(
  page: import("@playwright/test").Page,
  weavie: { url: string; token: string },
  path: string,
  scratch: boolean,
): Promise<void> {
  const address = await selectedSessionAddress(page, weavie.url, weavie.token);
  await page.evaluate(
    ({ path, scratch, session }) => {
      window.__weavieReceive?.(
        JSON.stringify({
          scope: "session",
          session,
          kind: "event",
          requestId: null,
          feature: "editor",
          name: "openFile",
          // Injected straight into the page, not a host edit: revision 0 keeps the page on the host's basis.
          payload: { path, line: 1, scratch, revision: 0 },
          error: null,
        }),
      );
    },
    { path, scratch, session: address },
  );
}

// Open the seeded PNG → the media pane streams it from the authenticated workspace endpoint; naturalWidth
// proves the bytes decoded. Reload restores the persisted media tab into the pane, never a Monaco working copy.
test("image renders, survives text-tab switching, and restores after reload", async ({
  page,
  weavie,
}) => {
  const slot = await activeSessionSlot(page);
  await openFile(page, "pixel.png");

  const img = page.locator(".editor-media img");
  await expect(img).toBeVisible();
  await expect(img).toHaveJSProperty("naturalWidth", 8);
  expect(new URL((await img.getAttribute("src")) as string).pathname).toBe(
    "/weavie-media/pixel.png",
  );

  await test.step("text and image tabs preserve their contents and media source", async () => {
    const firstSource = await img.getAttribute("src");
    await openFile(page, "hello.ts");

    await page.locator(".editor-tab", { hasText: "pixel.png" }).click();
    await expect(img).toBeVisible();
    expect(await img.getAttribute("src")).toBe(firstSource);

    await page.locator(".editor-tab", { hasText: "hello.ts" }).click();
    await expect(page.locator(".editor-media")).toHaveCount(0);
    await expect(page.locator(".monaco-editor .view-lines").first()).toContainText("greet");

    await page.locator(".editor-tab", { hasText: "pixel.png" }).click();
    await expect(page.locator(".editor-media img")).toBeVisible();
    expect(await page.locator(".editor-media img").getAttribute("src")).toBe(firstSource);
  });

  // Wait for both tabs and the image selection; an earlier image-only or text-active save is insufficient.
  await expect
    .poll(() => {
      const serialized = persistedSessions(weavie.home);
      if (serialized === "") return null;
      const state = JSON.parse(serialized) as {
        sessions: { id: string; editorSession: { active: string; open: { path: string }[] } }[];
      };
      const editor = state.sessions.find((session) => session.id === slot)?.editorSession;
      return { active: editor?.active, open: editor?.open.map((entry) => entry.path) };
    })
    .toEqual({
      active: canonicalFsPath(join(weavie.workspace, "pixel.png")),
      open: ["pixel.png", "hello.ts"].map((name) => canonicalFsPath(join(weavie.workspace, name))),
    });
  await page.reload({ waitUntil: "domcontentloaded" });
  await expect(page.locator("#splash")).toHaveCount(0, { timeout: 40_000 });
  await expect(page.locator(".editor-media img")).toBeVisible();
  await expect(page.locator(".editor-media img")).toHaveJSProperty("naturalWidth", 8);
  await expect(page.locator(".editor-tab")).toHaveCount(2);
});

// Video uses the same range-capable endpoint. Metadata readiness proves a paused, metadata-only load settles
// without waiting for the whole video, while the explicit Range request pins seeking support.
test("video file opens as an autoplaying <video> with the pane's controls @cross", async ({
  page,
}) => {
  await openFile(page, "clip.webm");

  const video = page.locator(".editor-media video");
  await expect(video).toBeAttached();
  await expect(page.getByRole("slider", { name: "Seek" })).toBeVisible();
  await expect(video).toHaveAttribute("preload", "metadata");
  await expect(video).toHaveAttribute("autoplay", "");
  await expect(page.locator(".editor-media-notice")).toHaveCount(0);
  await expect(page.locator('.editor-surface[data-kind="editor"]')).toHaveClass(/\bactive\b/);
  const src = (await video.getAttribute("src")) as string;
  expect(new URL(src).pathname).toBe("/weavie-media/clip.webm");
  const range = await page.request.get(src, { headers: { Range: "bytes=2-5" } });
  expect(range.status()).toBe(206);
  expect(await range.body()).toEqual(Buffer.from([0xdf, 0xa3, 0x9f, 0x42]));
});

// Mounting a restored media overlay must preserve the pane that owns keyboard focus. Otherwise autoplaying
// video moves focus into the editor, changing Ctrl+Tab from session navigation to editor-tab navigation.
test("autoplaying video preserves terminal focus across keyboard session switches", async ({
  page,
}) => {
  await openFile(page, "clip.webm");
  const videoSession = await activeSessionSlot(page);

  await createSession(page, { branch: "e2e/video-focus", provider: "claude" });
  await expect(page.locator(".session-chip")).toHaveCount(2);
  const terminalSession = await waitForSessionSwitch(page, videoSession);
  const shell = page.locator('.terminal-surface[data-kind="terminal:shell"]');
  await shell.locator(".shell-tab-main").click();
  await expect(shell).toHaveClass(/\bactive\b/);

  await page.keyboard.press("Control+Shift+Tab");
  await expect(page.locator(".session-chip.active")).toHaveAttribute(
    "data-session-slot",
    videoSession,
  );
  await expect(page.locator(".editor-media video")).toHaveAttribute("autoplay", "");
  await expect(shell).toHaveClass(/\bactive\b/);

  await page.keyboard.press("Control+Tab");
  await expect(page.locator(".session-chip.active")).toHaveAttribute(
    "data-session-slot",
    terminalSession,
  );
  await expect(shell).toHaveClass(/\bactive\b/);
});

// Turning editor.videoAutoplay off (here via the settings MCP round-trip) drops the autoplay attribute from
// the mounted element — live, so the assertion converges whether the setting lands before or after the mount.
test.describe(() => {
  test.use({
    fakeScript: {
      steps: [
        { op: "mcp", tool: "setSetting", args: { key: "editor.videoAutoplay", value: false } },
      ],
    },
  });

  test("disabling editor.videoAutoplay opens videos paused", async ({ page }) => {
    await openFile(page, "clip.webm");

    const video = page.locator(".editor-media video");
    await expect(video).toBeAttached();
    await expect(video).not.toHaveAttribute("autoplay", "");
    await expect(page.getByRole("slider", { name: "Seek" })).toBeVisible();
    await expect(page.locator(".editor-media-notice")).toHaveCount(0);
  });
});

// Scratch is session-owned just like workspace files. Same-named media in two scratch stores must render from
// the exact owner, then switch back to the first owner's persisted tab without crossing authorization routes.
test("same-named scratch media switches to the incoming session route", async ({
  page,
  weavie,
}) => {
  const createScratchMedia = async (): Promise<string> => {
    await page.locator(".editor-empty-action", { hasText: "New File" }).click();
    const untitled = await page.locator(".editor-tab.active").getAttribute("title");
    if (untitled === null) {
      throw new Error("the scratch tab has no path");
    }
    const path = join(dirname(untitled), "shared.png");
    mkdirSync(dirname(path), { recursive: true });
    writeFileSync(path, readFileSync(join(weavie.workspace, "pixel.png")));
    return path;
  };

  const openScratch = async (path: string): Promise<void> => {
    await openPath(page, weavie, path, true);
    await expect(page.locator(".editor-media img")).toHaveJSProperty("naturalWidth", 8);
  };

  const firstPath = await createScratchMedia();
  await openScratch(firstPath);
  const first = new URL((await page.locator(".editor-media img").getAttribute("src")) as string);
  await expect.poll(() => persistedSessions(weavie.home)).toContain("shared.png");

  const firstSlot = await activeSessionSlot(page);
  await createSession(page, { branch: "e2e/scratch-media", provider: "claude" });
  await expect(page.locator(".session-chip")).toHaveCount(2);
  await waitForSessionSwitch(page, firstSlot);
  const secondPath = await createScratchMedia();
  await openScratch(secondPath);
  const second = new URL((await page.locator(".editor-media img").getAttribute("src")) as string);
  expect(second.searchParams.get("session")).not.toBe(first.searchParams.get("session"));
  expect(second.searchParams.get("path")).not.toBe(first.searchParams.get("path"));

  const incoming = page.locator(".session-chip:not(.active)");
  const incomingTitle = await incoming.getAttribute("title");
  await incoming.click();
  await expect(page.locator(".session-chip.active")).toHaveAttribute(
    "title",
    incomingTitle as string,
  );
  await expect
    .poll(async () => {
      const src = await page.locator(".editor-media img").getAttribute("src");
      return new URL(src as string).searchParams.get("session");
    })
    .toBe(first.searchParams.get("session"));
});

// A worktree switch changes both authorization session and absolute path. They must publish atomically: mixing
// the incoming session with the outgoing path creates a confined-route 404 whose late error can mask success.
test("worktree media switches owner and path without a transient 404", async ({ page, weavie }) => {
  await openFile(page, "pixel.png");
  const image = page.locator(".editor-media img");
  await expect(image).toHaveJSProperty("naturalWidth", 8);
  const first = new URL((await image.getAttribute("src")) as string);
  await expect.poll(() => persistedSessions(weavie.home)).toContain("pixel.png");

  const firstSlot = await activeSessionSlot(page);
  await createSession(page, { branch: "e2e/worktree-media", provider: "claude" });
  await expect(page.locator(".session-chip")).toHaveCount(2);
  await waitForSessionSwitch(page, firstSlot);
  await openFile(page, "pixel.png");
  await expect
    .poll(async () => {
      const src = await image.getAttribute("src");
      return src === null ? null : new URL(src).searchParams.get("session");
    })
    .not.toBe(first.searchParams.get("session"));
  await expect(image).toHaveJSProperty("naturalWidth", 8);
  const second = new URL((await image.getAttribute("src")) as string);
  expect(second.searchParams.get("session")).not.toBe(first.searchParams.get("session"));
  expect(second.searchParams.get("path")).not.toBe(first.searchParams.get("path"));

  const failedRequests: string[] = [];
  page.on("response", (response) => {
    if (new URL(response.url()).pathname.startsWith("/weavie-media/") && response.status() >= 400) {
      failedRequests.push(`${response.status()} ${response.url()}`);
    }
  });

  for (const expected of [first, second]) {
    await page.locator(".session-chip:not(.active)").click();
    await expect
      .poll(async () => {
        const src = await image.getAttribute("src");
        return src === null ? null : new URL(src).searchParams.get("session");
      })
      .toBe(expected.searchParams.get("session"));
    await expect(image).toHaveJSProperty("naturalWidth", 8);
    await expect(page.locator(".editor-media-notice")).toHaveCount(0);
  }

  expect(failedRequests).toEqual([]);
});

// A browser redraws an image it holds for a URL without asking the host, and the workspace watcher reports only
// the files git lists: a reopened tab, and an open one in an ignored folder, still follow the file.
for (const name of ["pixel.png", "ignored/shot.png"]) {
  test(`image tab shows ${name} as it is on disk, reopened and while open @cross`, async ({
    page,
    weavie,
  }) => {
    const path = join(weavie.workspace, name);
    writeFileSync(join(weavie.workspace, ".gitignore"), "ignored/\n");
    mkdirSync(dirname(path), { recursive: true });
    writeFileSync(path, PIXEL_RED);
    const image = page.locator(".editor-media img");
    // The host watches an open file from when it holds the tab until it holds its close.
    // Flaked 2026-11-30 on windows (release run https://github.com/Kapps/weavie/actions/runs/46328363370): a tab keeps
    // the spelling it was opened with (C:\… from the host), not canonicalFsPath's c:\…; it is matched with samePath.
    const held = () => persistedOpenTabs(weavie.home).some((open) => samePath(open, path));
    await openPath(page, weavie, path, false);
    await expect(image).toHaveJSProperty("naturalWidth", 8);
    const first = await image.getAttribute("src");
    await expect.poll(held).toBe(true);

    await page.locator(".editor-tab.active .editor-tab-close").click();
    await expect.poll(held).toBe(false);
    writeFileSync(path, LANDSCAPE_PNG);
    await openPath(page, weavie, path, false);
    await expect(image).toHaveJSProperty("naturalWidth", 1600);
    expect(await image.getAttribute("src")).not.toBe(first);

    await expect.poll(held).toBe(true);
    writeFileSync(path, PIXEL_BLUE);
    await expect(image).toHaveJSProperty("naturalWidth", 8);
  });
}
