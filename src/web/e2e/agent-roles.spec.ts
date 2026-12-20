import { existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { expect, type Page } from "@playwright/test";
import { CommandIds } from "../src/commands/types";
import { test } from "./harness/network-fixtures";
import { MockHost, mockCommand, mockSession } from "./mock-host";

// The status line's model-and-role segment against the mock host: what it shows for a role, an edit, fast mode and
// plan mode, what its menu lists, and which session-owned messages each row sends.

const distDir = join(dirname(fileURLToPath(import.meta.url)), "..", "dist");
const session = mockSession("cx", "acp", "acp");

const option = (id: string, label: string) => ({ id, label, description: null, group: null });
const axis = (
  id: string,
  label: string,
  category: string,
  value: string,
  options: ReturnType<typeof option>[],
) => ({
  id,
  label,
  description: null,
  category,
  kind: "select",
  value,
  valueLabel: options.find((candidate) => candidate.id === value)!.label,
  options,
});

// The controls real agents advertise: Claude's ids and kinds, with plan as a value of its permission mode.
const values = { model: "opus", effort: "xhigh", fast: "off", ultracode: "off", mode: "bypass" };
const axes = (changed: Partial<typeof values>) => {
  const now = { ...values, ...changed };
  return [
    axis("model", "Model", "model", now.model, [
      option("opus", "Opus 5.5"),
      option("haiku", "Haiku 5.5"),
      option("fable", "Fable 5.2"),
    ]),
    axis("effort", "Effort", "thought_level", now.effort, [
      option("high", "High"),
      option("xhigh", "Xhigh"),
    ]),
    axis("fast", "Fast mode", "speed", now.fast, [option("off", "Off"), option("on", "On")]),
    axis("ultracode", "Ultracode", "model_config", now.ultracode, [
      option("on", "On"),
      option("off", "Off"),
    ]),
    axis("mode", "Mode", "mode", now.mode, [
      option("plan", "Plan"),
      option("bypass", "Bypass permissions"),
    ]),
  ];
};

const available = [
  { name: "planner", model: "Fable 5.2", summary: "Fable 5.2 · Xhigh", unavailable: null },
  { name: "builder", model: "Opus 5.5", summary: "Opus 5.5 · Xhigh", unavailable: null },
  { name: "cheap", model: "Haiku 5.5", summary: "Haiku 5.5 · High", unavailable: null },
  {
    name: "reviewer",
    model: "gpt-6.2-astra",
    summary: "gpt-6.2-astra",
    unavailable: "Runs on Codex",
  },
];

const roleSettable = new Set(["model", "effort", "fast", "ultracode"]);

const controls = (changed: Partial<typeof values>) => {
  const now = { ...values, ...changed };
  const edited = Object.keys(changed).some((id) => roleSettable.has(id));
  return {
    state: {
      ready: true,
      rewindable: false,
      axes: axes(changed),
      roles: {
        role: "builder",
        defaultRole: "builder",
        edited,
        changed: Object.keys(changed),
        plan: "mode",
        fast: "fast",
        approval: null,
        sandbox: null,
        switches: ["fast", "ultracode"],
        on: (["fast", "ultracode"] as const).filter((id) => now[id] === "on"),
        available,
        locked: null,
        defaults: {
          revision: 3,
          provider: "Test",
          setup: null,
          onSetup: false,
          summary: edited ? "Opus 5.5 · High" : "Opus 5.5 · Xhigh",
          link: edited ? null : "builder",
          permissions: [
            {
              axis: "mode",
              label: "Mode",
              from: "Default",
              to: "Bypass permissions",
              value: "bypass",
            },
          ],
        },
      },
      slash: [],
    },
  };
};

const webCommand = (id: string, title: string) =>
  mockCommand({
    id,
    title,
    runsIn: "web",
    owner: "backend",
    executionLane: id,
    scope: "session",
    keys: [],
  });

test.beforeAll(() => {
  if (!existsSync(join(distDir, "index.html"))) {
    throw new Error(
      `built app not found at ${distDir}; run \`pnpm run build\` before the e2e tests`,
    );
  }
});

test.describe("agent roles", () => {
  let host: MockHost;

  test.beforeEach(async ({ page }) => {
    host = await MockHost.start({ distDir, sessions: [session] });
    await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
    await host.waitUntilConnected();
    publish({});
    await expect(page.locator(".agent-status-role")).toBeVisible();
    // The editor takes focus as it finishes booting, which would close a prompt opened in its first second.
    await expect(page.locator(".editor")).toHaveAttribute("data-ready", "true");
    // Published once the pane is up, so the page's own catalog request can't land after it; the segment's tooltip
    // taking the shortcut says the catalog is in.
    host.publishHost("commands", "catalog", {
      commands: [
        { ...webCommand(CommandIds.selectRole, "Select Agent Role"), keys: ["alt+shift+r"] },
        webCommand(CommandIds.saveRole, "Save Agent Role"),
        webCommand(CommandIds.resetToRole, "Reset Agent to Its Role"),
        webCommand(CommandIds.setDefaultPermissions, "Set Default Permissions"),
        webCommand(CommandIds.makeDefaultRole, "Make Agent Default"),
      ],
      keybindings: [{ key: "alt+shift+r", command: CommandIds.selectRole, when: "" }],
    });
    await expect(page.locator(".agent-status-role")).toHaveAttribute("title", /Alt\+Shift\+R/);
  });

  test.afterEach(async () => {
    await host.close();
  });

  const accept = (...actions: string[]): void => {
    for (const action of actions) {
      host.onSession(session.address, "request", "agent", action, (request) =>
        host.respond(request, action === "applyRole" || action === "resetRole" ? {} : "Saved"),
      );
    }
  };

  const publish = (changed: Partial<typeof values>): void =>
    host.publishSession(session.address, "agent", "controls", controls(changed));

  const sent = async (name: string, after: number): Promise<Record<string, unknown>> =>
    (await host.waitForSession(session.address, "event", "agent", name, after)).payload as Record<
      string,
      unknown
    >;

  const requested = async (name: string, after: number) =>
    (await host.waitForSession(session.address, "request", "agent", name, after)).payload;

  const segments = (page: Page) => page.locator(".agent-status-axis");
  const rows = (page: Page) => page.locator(".agent-role-menu .control-menu-option");
  const row = (page: Page, label: string) =>
    rows(page).filter({ has: page.getByText(label, { exact: true }) });

  test("the bar names the model and role and shows only what differs from the role", async ({
    page,
  }) => {
    await expect(segments(page)).toHaveText(["Opus 5.5 (builder)"]);
    await expect(page.locator(".change-mark")).toHaveCount(0);

    publish({ effort: "high" });
    await expect(segments(page)).toHaveText(["Opus 5.5 (builder)", "High"]);
    await expect(page.locator(".agent-status-role .change-mark")).toBeVisible();
    await expect(segments(page).first()).toHaveAccessibleName(
      "Model Opus 5.5, role builder, changed",
    );

    // Fast mode is one icon, filled when on; Ultracode has no kind of its own, so the mark alone shows it.
    publish({ fast: "on", ultracode: "on" });
    await expect(segments(page)).toHaveCount(2);
    const fast = page.getByRole("button", { name: "Fast mode On" });
    await expect(fast.locator("svg")).toHaveAttribute("fill", "currentColor");
    await expect(fast).toHaveText("");

    // Plan mode is an icon too, and is not a change to the role.
    publish({ mode: "plan" });
    await expect(page.getByRole("button", { name: "Mode Plan" }).locator("svg")).toBeVisible();
    await expect(page.locator(".change-mark")).toHaveCount(0);

    publish({ model: "haiku" });
    await expect(segments(page)).toHaveCount(1);
    await expect(segments(page).first()).toContainText("Haiku 5.5 (builder");
    await expect(page.locator(".agent-status-role .change-mark")).toBeVisible();
  });

  test("the change mark sits on the centre line of the lowercase letters beside it", async ({
    page,
  }) => {
    publish({ effort: "high" });
    const mark = page.locator(".agent-status-role .change-mark");
    await expect(mark).toBeVisible();

    const offset = await page.locator(".agent-status-role .agent-status-value").evaluate((text) => {
      const box = text.querySelector(".change-mark")!.getBoundingClientRect();
      const style = getComputedStyle(text);
      const measure = document.createElement("canvas").getContext("2d")!;
      measure.font = `${style.fontWeight} ${style.fontSize} ${style.fontFamily}`;
      const probe = document.createElement("span");
      probe.style.cssText = "display:inline-block;width:0;height:0;vertical-align:baseline";
      text.appendChild(probe);
      const baseline = probe.getBoundingClientRect().top;
      probe.remove();
      const middle = baseline - measure.measureText("x").actualBoundingBoxAscent / 2;
      return box.top + box.height / 2 - middle;
    });

    expect(Math.abs(offset)).toBeLessThanOrEqual(0.75);
  });

  test("the menu lists roles, controls and actions, and each row asks the host for its own thing", async ({
    page,
  }) => {
    accept("applyRole", "resetRole", "makeDefault");
    publish({ effort: "high" });
    await segments(page).first().click();

    await expect(rows(page)).toHaveText([
      "plannerFable 5.2 · Xhigh",
      "builderOpus 5.5 · Xhigh",
      "cheapHaiku 5.5 · High",
      "reviewergpt-6.2-astraRuns on Codex",
      "ModelOpus 5.5",
      "EffortHigh",
      "Fast modeOff",
      "UltracodeOff",
      "ModeBypass permissions",
      "Reset to builder",
      "Save as role…",
      "Make defaultOpus 5.5 · High",
      "Set default permissions…",
    ]);
    await expect(row(page, "builder")).toHaveAttribute("aria-selected", "true");
    await expect(row(page, "builder").locator(".control-menu-star")).toBeVisible();
    await expect(row(page, "Effort").locator(".change-mark")).toBeVisible();
    await expect(row(page, "Model").locator(".change-mark")).toHaveCount(0);
    await expect(row(page, "reviewer")).toHaveAttribute("aria-disabled", "true");

    let checkpoint = host.received.length;
    await row(page, "cheap").click();
    expect(await requested("applyRole", checkpoint)).toEqual({ role: "cheap" });
    await expect(page.locator(".agent-role-menu")).toHaveCount(0);

    // A choice opens its own picker; a switch flips in place.
    await segments(page).first().click();
    await row(page, "Effort").click();
    await expect(page.getByRole("listbox", { name: "Effort" })).toBeVisible();
    await page.keyboard.press("Escape");
    checkpoint = host.received.length;
    await segments(page).first().click();
    await row(page, "Fast mode").click();
    expect(await sent("setControl", checkpoint)).toEqual({ axis: "fast", value: "on" });

    checkpoint = host.received.length;
    await segments(page).first().click();
    await row(page, "Reset to builder").click();
    await requested("resetRole", checkpoint);
    await expect(page.locator(".agent-role-menu")).toHaveCount(0);

    checkpoint = host.received.length;
    await segments(page).first().click();
    await row(page, "Make default").click();
    expect(await requested("makeDefault", checkpoint)).toEqual({
      revision: 3,
      link: null,
      values: { ...values, effort: "high" },
    });
    await expect(page.locator(".agent-role-menu")).toHaveCount(0);
  });

  test("a rejected role, reset or default stays in the menu with a single reason", async ({
    page,
  }) => {
    publish({ effort: "high" });
    await segments(page).first().click();
    for (const [label, action] of [
      ["cheap", "applyRole"],
      ["Reset to builder", "resetRole"],
      ["Make default", "makeDefault"],
    ] as const) {
      const checkpoint = host.received.length;
      await row(page, label).click();
      const request = await host.waitForSession(
        session.address,
        "request",
        "agent",
        action,
        checkpoint,
      );
      await expect(page.locator(".agent-role-menu")).toBeVisible();
      const reason = `Provider refused ${action}`;
      host.respondError(request, reason);
      await expect(row(page, label)).toContainText(reason);
      await expect(page.getByText(reason, { exact: false })).toHaveCount(1);
    }
  });

  test("a pending save survives Escape and outside clicks and keeps a rejected name", async ({
    page,
  }) => {
    await segments(page).first().click();
    await row(page, "Save as role…").click();
    const name = page.getByRole("textbox", { name: "Role name" });
    await name.fill("My Setup");
    await name.press("Enter");
    const request = await host.waitForSession(session.address, "request", "agent", "saveRole", 0);
    await name.press("Escape");
    await page.locator(".agent-body").click({ position: { x: 12, y: 12 } });
    await expect(name).toHaveValue("My Setup");
    host.respondError(request, "Use lowercase words");
    await expect(page.locator(".agent-role-name [role=alert]")).toContainText(
      "Use lowercase words",
    );
    await expect(name).toHaveValue("My Setup");
    await expect(name).toBeFocused();
    await name.press("Escape");
    await expect(name).toHaveCount(0);
  });

  test("permissions require a separate review and confirmation", async ({ page }) => {
    accept("setDefaultPermissions");
    await segments(page).first().click();
    const checkpoint = host.received.length;
    await row(page, "Set default permissions…").click();
    const form = page.locator(".agent-role-name");
    await expect(form).toContainText("Default → Bypass permissions");
    expect(
      host.received.slice(checkpoint).some((message) => message.name === "setDefaultPermissions"),
    ).toBe(false);
    await form.getByRole("button", { name: "Set permissions" }).click();
    expect(await requested("setDefaultPermissions", checkpoint)).toEqual({
      revision: 3,
      link: "builder",
      values,
    });
    await expect(form).toHaveCount(0);
  });

  test("Save As names a role from the keyboard and asks before replacing one", async ({ page }) => {
    accept("saveRole");
    await segments(page).first().click();
    await expect(row(page, "Reset to builder")).toHaveCount(0);
    await row(page, "Save as role…").click();

    const name = page.getByRole("textbox", { name: "Role name" });
    await expect(name).toBeFocused();
    let checkpoint = host.received.length;
    await name.fill("quick");
    await page.keyboard.press("Enter");
    expect(await requested("saveRole", checkpoint)).toMatchObject({
      role: "quick",
      replace: false,
    });
    await expect(name).toHaveCount(0);

    await page.locator("[data-agent-composer] textarea").click();
    await segments(page).first().click();
    await row(page, "Save as role…").click();
    await name.fill("cheap");
    await page.keyboard.press("Enter");
    await expect(page.locator(".agent-role-name").getByRole("alert")).toHaveText(
      "Replace cheap? This changes workflows that use it.",
    );
    checkpoint = host.received.length;
    await page.keyboard.press("Enter");
    expect(await requested("saveRole", checkpoint)).toMatchObject({ role: "cheap", replace: true });
  });

  test("a running workflow stage shows its role and locks the roles and actions", async ({
    page,
  }) => {
    const held = controls({});
    host.publishSession(session.address, "agent", "controls", {
      state: {
        ...held.state,
        roles: {
          ...held.state.roles,
          role: "planner",
          locked: "The workflow stage is running on planner",
        },
      },
    });

    await expect(segments(page)).toHaveText(["Opus 5.5 (planner)"]);
    await segments(page).first().click();
    await expect(row(page, "cheap")).toHaveAttribute("aria-disabled", "true");
    await expect(row(page, "Default for Test")).toHaveAttribute("aria-disabled", "true");
    await expect(row(page, "Set default permissions…")).toHaveAttribute("aria-disabled", "true");
    await expect(row(page, "Effort")).not.toHaveAttribute("aria-disabled", "true");
    const checkpoint = host.received.length;
    await expect(row(page, "cheap")).toHaveAttribute(
      "title",
      "The workflow stage is running on planner",
    );
    await row(page, "cheap").dispatchEvent("pointerdown");
    await page.keyboard.press("Escape");
    expect(
      host.received.slice(checkpoint).filter((message) => message.name === "applyRole"),
    ).toEqual([]);
  });
});
