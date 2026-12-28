import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { expect, type Locator, type Page, test } from "@playwright/test";
import type { FolderListing, MachineFolder } from "../src/chrome/machines";
import { CommandIds } from "../src/commands/types";
import {
  type MessageEnvelope,
  MockHost,
  mockBranches,
  mockCommand,
  mockSession,
} from "./mock-host";

// A window's workspace on this computer and on remote machines, with the machines' folders served by the test.

const distDir = join(dirname(fileURLToPath(import.meta.url)), "..", "dist");
const SRC = "/home/dev/src";
const CHROME = {
  menus: true,
  caption: "press",
  resizeHandles: false,
  barHeight: null,
  controls: { start: [], end: [] },
  inset: { start: 0, end: 0 },
} satisfies WeavieWindowChrome;

const folder = (path: string, repo: boolean, match: boolean): MachineFolder => ({
  name: path.slice(path.lastIndexOf("/") + 1),
  path,
  repo,
  match,
});

/** Serves a machine whose `src` holds two repos and a plain folder, and whose copy of `game` is this window's repo. */
function serveFolders(host: MockHost, hasGame: boolean): void {
  const tree: Record<string, MachineFolder[]> = {
    "/home/dev": [folder(SRC, false, false)],
    [SRC]: [
      ...(hasGame ? [folder(`${SRC}/game`, true, true)] : []),
      folder(`${SRC}/infra`, true, false),
      folder(`${SRC}/notes`, false, false),
    ],
    [`${SRC}/infra`]: [],
    [`${SRC}/notes`]: [],
    [`${SRC}/game`]: [folder(`${SRC}/game/levels`, false, false)],
  };
  host.onHost("request", "machines", "folders", (message) => {
    const { path, match } = message.payload as { path: string | null; match: boolean };
    const at = path ?? (match ? SRC : "/home/dev");
    const inside = tree[at];
    if (inside === undefined) {
      host.respondError(message, `${at} isn't a folder on this machine.`);
      return;
    }
    const marked = (entry: MachineFolder): MachineFolder => ({
      ...entry,
      match: match && entry.match,
    });
    const listed = Object.values(tree)
      .flat()
      .find((entry) => entry.path === at);
    host.respond(message, {
      folder: marked(listed ?? folder(at, false, false)),
      parent: at === "/home/dev" ? null : at.slice(0, at.lastIndexOf("/")),
      folders: inside.map(marked),
    } satisfies FolderListing);
  });
}

const dialogOf = (page: Page, name: string): Locator => page.getByRole("dialog", { name });
const row = (dialog: Locator, name: string): Locator =>
  dialog.getByRole("option", { name, exact: true });
const answered = (message: MessageEnvelope): unknown => message.payload;

async function openSessions(page: Page, host: MockHost): Promise<Locator> {
  await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
  await host.waitUntilConnected();
  await page.locator(".session-rail-add").click();
  const location = page.getByRole("combobox", { name: "Session location" });
  await expect(location).toBeVisible();
  return location;
}

test.describe("workspaces on other machines", () => {
  let host: MockHost;
  let remote: MockHost;

  test.beforeEach(async ({ page }) => {
    host = await MockHost.start({ distDir });
    remote = await MockHost.start({ distDir });
    for (const backend of [host, remote]) {
      backend.onHost("request", "git", "branches", (request) =>
        backend.respond(request, mockBranches(["main"])),
      );
    }
    await page.setViewportSize({ width: 1200, height: 800 });
    await page.addInitScript((chrome) => {
      window.__WEAVIE_SHELL__ = {
        platform: "linux",
        chrome,
        workspaceLabel: "game",
        recents: [],
        buildNumber: "test",
      };
    }, CHROME);
  });

  test.afterEach(async () => {
    await host.close();
    await remote.close();
  });

  test("the first session on a machine opens the workspace's own repo there, found for you", async ({
    page,
  }) => {
    serveFolders(host, true);
    host.setMachine("devbox", null);
    host.onHost("request", "machines", "open", (message) => {
      host.setMachine("devbox", remote);
      host.respond(message, { path: "/w/1/", folder: `${SRC}/game`, origin: null });
    });
    const location = await openSessions(page, host);
    await location.selectOption({ label: "devbox" });

    const dialog = dialogOf(page, "game on devbox");
    await expect(dialog.getByRole("textbox", { name: "Folder" })).toHaveValue(`${SRC}/game`);
    await expect(row(dialog, "game")).toHaveAttribute("aria-selected", "true");
    await expect(row(dialog, "infra")).toHaveAttribute("aria-disabled", "true");
    await expect(row(dialog, "game")).toBeFocused();

    const opened = host.waitForHost("request", "machines", "open");
    await page.keyboard.press("Enter");
    expect(answered(await opened)).toEqual({ machine: "devbox", folder: `${SRC}/game` });
    await remote.waitUntilConnected();
    await expect(dialog).toHaveCount(0);
    await expect(location).toHaveValue("remote:devbox");

    await location.selectOption("local");
    await location.selectOption({ label: "devbox" });
    await expect(location).toHaveValue("remote:devbox");
    await expect(dialog).toHaveCount(0);
  });

  test("a machine whose copy was opened from elsewhere meanwhile needs no folder", async ({
    page,
  }) => {
    serveFolders(host, true);
    host.setMachine("devbox", null);
    const start = host.checkpoint();
    const location = await openSessions(page, host);
    await host.waitForHost("request", "machines", "connect", start);
    host.setMachine("devbox", remote);
    await location.selectOption({ label: "devbox" });
    await expect(location).toHaveValue("remote:devbox");
    await expect(dialogOf(page, "game on devbox")).toHaveCount(0);
  });

  test("another repo's folder is refused, and Tab goes from its path to the list", async ({
    page,
  }) => {
    serveFolders(host, true);
    host.setMachine("devbox", null);
    const location = await openSessions(page, host);
    await location.selectOption({ label: "devbox" });
    const dialog = dialogOf(page, "game on devbox");
    await expect(dialog.getByRole("button", { name: "Open", exact: true })).toBeEnabled();

    await dialog.getByRole("textbox", { name: "Folder" }).fill(`${SRC}/infra`);
    const clone = dialog.getByRole("button", { name: "Clone Here" });
    await expect(clone).toHaveAttribute("title", "Another repository");
    await expect(clone).toBeDisabled();

    await dialog.getByRole("textbox", { name: "Folder" }).fill(`${SRC}/notes`);
    await expect(clone).toBeEnabled();
    await page.keyboard.press("Tab");
    await expect(dialog.getByRole("button", { name: ".." })).toBeFocused();
    await page.keyboard.press("ArrowLeft");
    await expect(row(dialog, "game")).toBeFocused();
  });

  test("a machine without the repo clones it into the folder shown, and says why it couldn't", async ({
    page,
  }) => {
    serveFolders(host, false);
    host.setMachine("devbox", null);
    const refuse = host.onHost("request", "machines", "clone", (message) =>
      host.respondError(message, "fatal: could not read from remote repository."),
    );
    const location = await openSessions(page, host);
    await location.selectOption({ label: "devbox" });

    const dialog = dialogOf(page, "game on devbox");
    const clone = dialog.getByRole("button", { name: "Clone Here" });
    await clone.click();
    await expect(dialog.getByRole("alert")).toHaveText(
      "fatal: could not read from remote repository.",
    );
    await expect(clone).toBeEnabled();

    refuse();
    host.onHost("request", "machines", "clone", (message) => {
      host.setMachine("devbox", remote);
      host.respond(message, { path: "/w/1/", folder: `${SRC}/notes/game`, origin: null });
    });
    await row(dialog, "notes").click();
    await expect(dialog.getByRole("textbox", { name: "Folder" })).toHaveValue(`${SRC}/notes`);
    const checkpoint = host.checkpoint();
    await clone.click();
    expect(answered(await host.waitForHost("request", "machines", "clone", checkpoint))).toEqual({
      machine: "devbox",
      parent: `${SRC}/notes`,
    });
    await remote.waitUntilConnected();
    await expect(location).toHaveValue("remote:devbox");
  });

  test("cancelling keeps the machine it was on, and Sessions stays open under the dialog", async ({
    page,
  }) => {
    serveFolders(host, true);
    host.setMachine("devbox", null);
    const location = await openSessions(page, host);
    await location.selectOption({ label: "devbox" });
    await expect(row(dialogOf(page, "game on devbox"), "game")).toBeVisible();

    await page.keyboard.press("Escape");
    await expect(dialogOf(page, "game on devbox")).toHaveCount(0);
    await expect(location).toBeFocused();
    await expect(location).toHaveValue("local");
    await page.keyboard.press("Escape");
    await expect(location).toBeHidden();
  });

  test("a folder no other machine can recognise offers none of them", async ({ page }) => {
    host.onHost("request", "machines", "connect", (message) =>
      host.respond(message, { address: null, folder: null, recognisable: false }),
    );
    host.setMachine("devbox", null);
    const location = await openSessions(page, host);
    await expect(
      location.getByRole("option", { name: "devbox (Needs a git origin)" }),
    ).toBeDisabled();
  });

  test("a window with no copy on this computer runs everything on its machine", async ({
    page,
  }) => {
    const session = { ...mockSession("main", "main", "acp"), repo: `${SRC}/game` };
    remote.setSessions([session]);
    host.workspace = { machine: "devbox", switches: false };
    host.setMachine("devbox", remote);
    const location = await openSessions(page, host);
    await expect(location).toHaveValue("remote:devbox");
    await expect(location.getByRole("option")).toHaveText(["devbox", "Add remote agent…"]);
    await page.keyboard.press("Escape");
    await expect(page.locator(".session-chip.active")).toHaveAttribute("data-session-slot", "main");

    // The window's own shortcuts come from this computer, whichever machine is selected.
    const id = CommandIds.showSessions;
    host.publishHost("commands", "catalog", {
      commands: [
        mockCommand({
          id,
          title: "Sessions",
          runsIn: "web",
          owner: "client",
          executionLane: id,
          scope: "session",
          keys: ["$mod+Shift+n"],
        }),
      ],
      keybindings: [],
    });
    await expect(page.locator(".session-rail-add")).toHaveAttribute(
      "title",
      /^New session \(.+N\)$/,
    );
  });

  test("Open Remote Folder walks a machine's folders by keyboard and opens a window", async ({
    page,
  }) => {
    serveFolders(host, true);
    const local = mockSession("main", "main", "acp");
    host.setSessions([local]);
    host.setMachine("devbox", remote);
    host.onHost("request", "machines", "openWindow", (message) => host.respond(message, {}));
    await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
    await host.waitUntilConnected();
    const id = CommandIds.openRemoteFolder;
    host.publishHost("commands", "catalog", {
      commands: [
        mockCommand({
          id,
          title: "Open Remote Folder…",
          runsIn: "web",
          owner: "client",
          executionLane: id,
          scope: "session",
          keys: [],
        }),
      ],
      keybindings: [],
    });
    const ran = host.requestHost("device", "command", { id, args: {}, session: local.address });

    // An agent that runs it isn't kept waiting for a folder to be picked.
    expect((await ran).payload).toMatchObject({ ok: true });
    const dialog = dialogOf(page, "Open Remote Folder");
    const path = dialog.getByRole("textbox", { name: "Folder" });
    await expect(path).toHaveValue("/home/dev");
    await page.keyboard.press("ArrowDown");
    await expect(row(dialog, "src")).toBeFocused();
    await page.keyboard.press("ArrowRight");
    await expect(row(dialog, "game")).toBeVisible();
    await expect(path).toHaveValue(SRC);
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("ArrowDown");
    await expect(path).toHaveValue(`${SRC}/infra`);
    await page.keyboard.press("ArrowLeft");
    await expect(path).toHaveValue("/home/dev");

    await path.fill(`${SRC}/nowhere`);
    await expect(dialog.getByRole("alert")).toHaveText(
      `${SRC}/nowhere isn't a folder on this machine.`,
    );
    await path.fill(SRC);
    await expect(row(dialog, "game")).toHaveAttribute("aria-disabled", "false");
    await row(dialog, "game").click();
    await expect(path).toHaveValue(`${SRC}/game`);
    const opened = host.waitForHost("request", "machines", "openWindow");
    await page.keyboard.press("Enter");
    expect(answered(await opened)).toEqual({ machine: "devbox", folder: `${SRC}/game` });
    await expect(dialog).toHaveCount(0);
  });
});

test.describe("home screen", () => {
  let host: MockHost;

  test.beforeEach(async () => {
    host = await MockHost.start({ distDir });
  });
  test.afterEach(() => host.close());

  const openHome = async (page: Page, config: Partial<WeavieWelcomeConfig>): Promise<void> => {
    await page.addInitScript(
      (welcome) => {
        window.__WEAVIE_WELCOME__ = welcome;
      },
      {
        recents: [],
        setupCompleted: true,
        chrome: CHROME,
        remoteAgents: [],
        listsFolders: false,
        ...config,
      },
    );
    await page.goto(host.pageUrl("/welcome.html"), { waitUntil: "domcontentloaded" });
  };

  test("lists remote folders with their machine and reopens one by its key", async ({ page }) => {
    await openHome(page, {
      recents: [
        { key: "/src/game", label: "game", folder: "/src/game", machine: null },
        { key: "remote-key", label: "api", folder: "/srv/api", machine: "work" },
      ],
    });
    const remote = page.getByRole("button", { name: "api work: /srv/api" });
    const opened = host.waitForHost("event", "window", "menu");
    await remote.click();
    expect((await opened).payload).toEqual({ action: "open-recent", key: "remote-key" });
  });

  test("Open Remote Folder asks for a machine first when there is none", async ({ page }) => {
    serveFolders(host, true);
    host.onHost("request", "remoteAgents", "add", (message) => {
      host.setMachine((message.payload as { name: string }).name, null);
      host.respond(message, {});
    });
    await openHome(page, {});
    await page.getByRole("button", { name: "Open Remote Folder…" }).click();
    await page.getByPlaceholder("name (e.g. devbox)").fill("devbox");
    await page.getByPlaceholder("runner URL (http://host:8800)").fill("http://devbox:8800");
    await page.getByPlaceholder("runner token").fill("t");
    await page.keyboard.press("Enter");

    const dialog = dialogOf(page, "Open Remote Folder");
    await expect(dialog.getByRole("combobox", { name: "Remote machine" })).toHaveValue("devbox");
    await expect(row(dialog, "src")).toBeVisible();
  });

  test("in a browser, Open Folder lists the machine's own folders", async ({ page }) => {
    serveFolders(host, true);
    host.onHost("request", "machines", "open", (message) =>
      host.respond(message, { path: "/w/1/", folder: SRC, origin: null }),
    );
    await openHome(page, { listsFolders: true });
    await expect(page.getByRole("button", { name: "Open Remote Folder…" })).toHaveCount(0);
    await page.getByRole("button", { name: "Open Folder…" }).click();
    const dialog = dialogOf(page, "Open Folder");
    await expect(row(dialog, "src")).toBeVisible();
    await expect(dialog.getByRole("combobox")).toHaveCount(0);
    await dialog.getByRole("button", { name: "Open", exact: true }).click();
    await page.waitForURL("**/w/1/");
  });
});

test.describe("phone", () => {
  test.use({ viewport: { width: 390, height: 844 }, hasTouch: true });

  test("the workspace's name switches between the machine's workspaces", async ({ page }) => {
    const host = await MockHost.start({ distDir });
    try {
      host.workspace = { machine: null, switches: true };
      serveFolders(host, true);
      host.onHost("request", "git", "branches", (request) =>
        host.respond(request, mockBranches(["main"])),
      );
      host.onHost("request", "machines", "workspaces", (message) =>
        host.respond(message, [
          { path: "/w/1/", folder: `${SRC}/game`, origin: null },
          { path: "/w/2/", folder: `${SRC}/infra`, origin: null },
        ]),
      );
      host.onHost("request", "machines", "open", (message) =>
        host.respond(message, {
          path: "/w/2/",
          folder: (message.payload as { folder: string }).folder,
          origin: null,
        }),
      );
      await page.addInitScript((chrome) => {
        window.__WEAVIE_SHELL__ = {
          platform: "headless",
          chrome,
          workspaceLabel: "game",
          recents: [],
          buildNumber: "test",
        };
      }, CHROME);
      await page.goto(host.pageUrl("/w/1/"), { waitUntil: "domcontentloaded" });
      await host.waitUntilConnected();
      host.publishHost("commands", "catalog", {
        commands: [CommandIds.openFolder, CommandIds.openRecentWorkspace].map((id) =>
          mockCommand({
            id,
            title: id === CommandIds.openFolder ? "Open Folder…" : "Open Recent Workspace",
            runsIn: "web",
            owner: "client",
            executionLane: id,
            scope: "session",
            when: "opensFolders",
            keys: [],
          }),
        ),
        keybindings: [],
      });

      const location = page.getByRole("combobox", { name: "Session location" });
      await expect(location.getByRole("option").first()).toHaveText("mock-host");
      await expect(location).toHaveValue("local");
      const name = page.getByRole("heading").getByRole("button", { name: "game" });
      await name.tap();
      await page.getByRole("menuitem", { name: "Open Folder…" }).tap();
      await expect(row(dialogOf(page, "Open Folder"), "src")).toBeVisible();
      await page.getByRole("button", { name: "Cancel" }).tap();

      await name.tap();
      await expect(page.getByRole("menuitem", { name: "game" }).locator("svg")).toBeVisible();
      await expect(page.getByRole("menuitem", { name: "infra" }).locator("svg")).toHaveCount(0);
      const opened = host.waitForHost("request", "machines", "open");
      await page.getByRole("menuitem", { name: "infra" }).tap();
      expect((await opened).payload).toEqual({ machine: "", folder: `${SRC}/infra` });
      await page.waitForURL("**/w/2/");
    } finally {
      await host.close();
    }
  });
});
