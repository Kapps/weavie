import { existsSync, mkdirSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { expect, type Locator, type Page } from "@playwright/test";
import type { CommandInfo } from "../src/commands/types";
import { iconsOffText } from "./harness/alignment";
import { withHeldAnimationFrames } from "./harness/animation-frames";
import { test } from "./harness/network-fixtures";
import { fromReplyStart } from "./harness/reply-start";
import { MockHost, mockSession } from "./mock-host";

// Drives the native ACP composer in a real browser against the mock host: it renders the structured agent
// pane from a pushed session-list, feeds it provider-neutral `agent-controls`, and exercises the three new
// features end to end — status line + live picker, `/` slash menu, and Up/Down prompt history — asserting both
// the rendered UI and the session-owned `agent.setControl` event the picker sends back. Screenshots land in
// .recordings for review.

const here = dirname(fileURLToPath(import.meta.url));
const distDir = join(here, "..", "dist");
const shotsDir = join(here, ".recordings", "acp-composer");

const agentSession = mockSession("cx", "acp", "acp");

const controls = {
  state: {
    ready: true,
    rewindable: false,
    axes: [
      {
        id: "model",
        label: "Model",
        description: "Model used for this session",
        category: "model",
        kind: "select",
        value: "gpt-5.5",
        valueLabel: "GPT-5.5",
        options: [
          { id: "gpt-5.5", label: "GPT-5.5", description: null },
          { id: "gpt-5.4-mini", label: "GPT-5.4 mini", description: null },
        ],
      },
      {
        id: "reasoning",
        label: "Reasoning",
        description: "Reasoning effort",
        category: "thought_level",
        kind: "select",
        value: "medium",
        valueLabel: "Medium",
        options: [
          { id: "low", label: "Low", description: "Fast responses." },
          { id: "medium", label: "Medium", description: "Balanced." },
          { id: "high", label: "High", description: "Deeper reasoning." },
        ],
      },
      {
        id: "fast",
        label: "Fast",
        description: "Use the provider's priority service tier",
        category: "model_config",
        kind: "boolean",
        value: "false",
        valueLabel: "Off",
        options: [
          { id: "true", label: "On", description: null },
          { id: "false", label: "Off", description: null },
        ],
      },
      {
        id: "mode",
        label: "Mode",
        description: null,
        category: "mode",
        kind: "select",
        value: "default",
        valueLabel: "Default",
        options: [
          { id: "plan", label: "Plan", description: null },
          { id: "default", label: "Default", description: null },
        ],
      },
    ],
    // The host names the plan and fast controls; nothing differs from the role until a test says so.
    roles: {
      role: null as string | null,
      defaultRole: null as string | null,
      edited: false,
      changed: [] as string[],
      plan: "mode",
      fast: "fast",
      approval: null,
      sandbox: null,
      available: [] as { name: string; summary: string; unavailable: string | null }[],
      locked: null as string | null,
      defaults: {
        revision: 0,
        provider: "Test",
        summary: "GPT-5.5 · Medium",
        setup: null,
        onSetup: false,
        link: null,
        permissions: [],
      },
      switches: ["fast"],
      on: [] as string[],
    },
    slash: [
      {
        id: "weavie:clear",
        name: "clear",
        description: "Clear the transcript and start a fresh conversation",
        kind: "weavieCommand",
        commandId: "weavie.agent.clearConversation",
        inputHint: null,
        inputName: null,
      },
      {
        id: "builtin:model",
        name: "model",
        description: "Switch the model, effort, or Fast Mode",
        kind: "weavieCommand",
        commandId: "weavie.agent.selectModel",
        inputHint: null,
        inputName: null,
      },
      {
        id: "builtin:plan",
        name: "plan",
        description: "Toggle Plan mode",
        kind: "weavieCommand",
        commandId: "weavie.agent.togglePlanMode",
        inputHint: null,
        inputName: null,
      },
      {
        id: "agent:compact",
        name: "compact",
        description: "Compact the conversation.",
        kind: "providerCommand",
        commandId: null,
        inputHint: null,
        inputName: null,
      },
      {
        id: "agent:review-pr",
        name: "review-pr",
        description: "Review a pull request.",
        kind: "providerCommand",
        commandId: null,
        inputHint: "<pull request>",
        inputName: null,
      },
    ],
  },
};

// The controls with Fast Mode on, as the host echoes them back after a toggle.
const fastOnControls = {
  ...controls,
  state: {
    ...controls.state,
    roles: { ...controls.state.roles, edited: true, changed: ["fast"], on: ["fast"] },
    axes: controls.state.axes.map((axis) =>
      axis.id === "fast" ? { ...axis, value: "true", valueLabel: "On" } : axis,
    ),
  },
};

// Every control differs from what the session started on, so each has a segment beside the model's.
const changedControls = {
  ...controls,
  state: {
    ...controls.state,
    roles: { ...controls.state.roles, changed: ["reasoning", "fast", "mode"] },
  },
};

const planControls = {
  ...controls,
  state: {
    ...controls.state,
    roles: { ...controls.state.roles, changed: ["mode"] },
    axes: controls.state.axes.map((axis) =>
      axis.id === "mode" ? { ...axis, value: "plan", valueLabel: "Plan" } : axis,
    ),
  },
};

const paneMessage = (message: Record<string, unknown>) => ({
  providerId: "acp",
  ...message,
});

const userMessage = (text: string) => paneMessage({ type: "user-message", text });

const freeformQuestion = {
  id: "answer",
  header: "Answer",
  question: "What should ACP do?",
  allowsOther: false,
  kind: "string",
  required: true,
  format: null,
  initialValues: [],
  minimum: null,
  maximum: null,
  minimumLength: null,
  maximumLength: null,
  pattern: null,
  options: [],
};

const permissionActions = [
  { id: "allow-once", label: "Allow once", kind: "allow_once" },
  { id: "allow-always", label: "Always allow", kind: "allow_always" },
  { id: "reject-once", label: "Reject", kind: "reject_once" },
];

// The agent slice of the command catalog, as the host pushes it — the UI reads all key labels from here.
const agentCommand = (id: string, title: string, when: string, keys: string[]): CommandInfo => ({
  id,
  title,
  runsIn: /^weavie\.(diff\.|review\.open$|agent\.openPlan$)/.test(id) ? "core" : "web",
  owner: "backend",
  executionLane: id === "weavie.agent.submit" ? "weavie.agent.input" : id,
  scope: "session",
  description: "",
  aliases: [],
  showInPalette: true,
  when,
  keys,
});

const approvalWhen = "agentFocused && agentApprovalPending";
const inputWhen = "agentFocused && agentInputPending";
const choiceWhen = "agentFocused && agentChoicePending";
const turnNavigationWhen = "agentFocused && agentTurnNavigable";
const catalog = {
  commands: [
    {
      ...agentCommand(
        "weavie.agent.clearConversation",
        "Start Fresh Agent Conversation",
        "agentFocused",
        [],
      ),
      runsIn: "core" as const,
    },
    agentCommand("weavie.agent.submit", "Submit Agent Prompt", "agentComposerFocused", ["enter"]),
    agentCommand("weavie.agent.interrupt", "Interrupt Agent Turn", "agentFocused", ["escape"]),
    agentCommand("weavie.agent.jumpToTurn", "Jump to Agent Turn", turnNavigationWhen, ["alt+up"]),
    agentCommand("weavie.agent.jumpToLatest", "Jump to Latest Agent Activity", "agentFocused", [
      "alt+down",
    ]),
    agentCommand(
      "weavie.agent.toggleToolOutput",
      "Toggle Agent Tool Output",
      "agentFocused && agentToolOutputAvailable",
      ["alt+o"],
    ),
    agentCommand("weavie.agent.openPlan", "Open Agent Plan", "agentFocused", ["alt+p"]),
    agentCommand("weavie.agent.togglePlanMode", "Toggle Agent Plan Mode", "agentFocused", [
      "shift+tab",
    ]),
    agentCommand("weavie.agent.approve", "Approve Agent Request", approvalWhen, ["alt+y"]),
    agentCommand("weavie.agent.approveForSession", "Approve For Session", approvalWhen, [
      "alt+shift+y",
    ]),
    agentCommand("weavie.agent.decline", "Decline Agent Request", approvalWhen, ["alt+n"]),
    agentCommand("weavie.agent.declineInput", "Decline Agent Input Request", inputWhen, ["alt+n"]),
    agentCommand("weavie.agent.cancelInput", "Cancel Agent Input Request", inputWhen, []),
    agentCommand("weavie.agent.acceptInput", "Submit Agent Input", inputWhen, ["alt+enter"]),
    agentCommand(
      "weavie.agent.answerByIndex",
      "Answer Agent Question by Number",
      choiceWhen,
      Array.from({ length: 9 }, (_, index) => `alt+${index + 1}`),
    ),
    agentCommand("weavie.pr.openCurrent", "Open Current Pull Request", "pullRequestAvailable", [
      "$mod+shift+g",
    ]),
    agentCommand("weavie.diff.againstHead", "Diff Against HEAD", "", []),
    agentCommand("weavie.diff.againstBranchBase", "Review Branch", "", []),
    agentCommand("weavie.review.open", "Review Changes", "", []),
  ],
  keybindings: [
    { key: "enter", command: "weavie.agent.submit", when: "agentComposerFocused" },
    { key: "escape", command: "weavie.agent.interrupt", when: "agentFocused" },
    { key: "alt+up", command: "weavie.agent.jumpToTurn", when: turnNavigationWhen },
    { key: "alt+down", command: "weavie.agent.jumpToLatest", when: "agentFocused" },
    {
      key: "alt+o",
      command: "weavie.agent.toggleToolOutput",
      when: "agentFocused && agentToolOutputAvailable",
    },
    { key: "alt+p", command: "weavie.agent.openPlan", when: "agentFocused" },
    { key: "shift+tab", command: "weavie.agent.togglePlanMode", when: "agentFocused" },
    { key: "alt+y", command: "weavie.agent.approve", when: approvalWhen },
    { key: "alt+shift+y", command: "weavie.agent.approveForSession", when: approvalWhen },
    { key: "alt+n", command: "weavie.agent.decline", when: approvalWhen },
    { key: "alt+n", command: "weavie.agent.declineInput", when: inputWhen },
    { key: "alt+enter", command: "weavie.agent.acceptInput", when: inputWhen },
    ...Array.from({ length: 9 }, (_, index) => ({
      key: `alt+${index + 1}`,
      command: "weavie.agent.answerByIndex",
      when: choiceWhen,
      args: { index: index + 1 },
    })),
    {
      key: "$mod+shift+g",
      command: "weavie.pr.openCurrent",
      when: "pullRequestAvailable",
    },
  ],
};

test.beforeAll(() => {
  if (!existsSync(join(distDir, "index.html"))) {
    throw new Error(`built app not found at ${distDir}; run \`pnpm run build\` first`);
  }
  mkdirSync(shotsDir, { recursive: true });
});

test.describe("ACP composer", () => {
  let host: MockHost;

  test.beforeEach(async () => {
    host = await MockHost.start({ distDir, sessions: [agentSession] });
  });

  test.afterEach(async () => {
    await host.close();
  });

  const publishPane = (message: Record<string, unknown>): void =>
    host.publishAgentPane(agentSession.address, message);

  const publishControls = (value: typeof controls): void =>
    host.publishSession(agentSession.address, "agent", "controls", value);

  const publishCatalog = (): void => host.publishHost("commands", "catalog", catalog);

  const waitForAgentEvent = (name: string, after = 0) =>
    host.waitForSession(agentSession.address, "event", "agent", name, after);

  const waitForAgentPayload = async (name: string, after = 0): Promise<Record<string, unknown>> =>
    (await waitForAgentEvent(name, after)).payload as Record<string, unknown>;

  const lastAgentPayload = (name: string): Record<string, unknown> | undefined =>
    host.received
      .filter(
        (message) =>
          message.scope === "session" &&
          message.session?.incarnation === agentSession.address.incarnation &&
          message.kind === "event" &&
          message.feature === "agent" &&
          message.name === name,
      )
      .at(-1)?.payload as Record<string, unknown> | undefined;

  // Opens one control's own picker through the model segment's menu; a two-option control flips in place instead.
  async function openControl(page: Page, label: string): Promise<void> {
    await page.getByRole("button", { name: /^Model / }).click();
    await page
      .locator(".agent-role-menu .control-menu-option")
      .filter({ has: page.getByText(label, { exact: true }) })
      .click();
  }

  // Mounts the ACP session and its control surface after the exact-session hello creates its owner.
  async function mountAgent(page: Page): Promise<void> {
    await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
    await host.waitUntilConnected();
    const statusLine = page.locator(".agent-status-line");
    publishControls(controls);
    await expect(statusLine).toBeVisible();
  }

  // Whole pixels only: transcript heights are fractional but scroll positions whole, so the top of a
  // bottom-origin pane can rest a fraction of a pixel short of the transcript's first row.
  function distanceFromTop(element: HTMLElement): number {
    return Math.trunc(
      element.getBoundingClientRect().top - element.firstElementChild!.getBoundingClientRect().top,
    );
  }

  // Polled frame by frame rather than against a wall-clock timeout, which flaked under CI contention.
  async function waitForBottom(page: Page, body: Locator): Promise<void> {
    for (;;) {
      const distance = await body.evaluate((element) => -element.scrollTop);
      if (distance < 1) {
        return;
      }
      await page.evaluate(
        () => new Promise<void>((resolve) => requestAnimationFrame(() => resolve())),
      );
    }
  }

  async function revealScrollNavigation(page: Page): Promise<void> {
    const body = page.locator(".agent-body");
    const bounds = await body.boundingBox();
    if (bounds === null) {
      throw new Error("agent body has no viewport");
    }
    const clientWidth = await body.evaluate((element) => element.clientWidth);
    await page.mouse.move(bounds.x + clientWidth - 20, bounds.y + bounds.height / 2);
    await expect(page.locator(".agent-scroll-nav")).toHaveCSS("opacity", "1");
  }

  async function scrollNavigationIconVerticalOffset(page: Page, label: string): Promise<number> {
    return page.getByRole("button", { name: label, exact: true }).evaluate((button) => {
      const icon = button.querySelector("svg");
      if (icon === null) {
        return Number.POSITIVE_INFINITY;
      }
      const buttonBounds = button.getBoundingClientRect();
      const iconBounds = icon.getBoundingClientRect();
      return Math.abs(
        buttonBounds.top + buttonBounds.height / 2 - (iconBounds.top + iconBounds.height / 2),
      );
    });
  }

  test("provider controls display and apply model, reasoning, and boolean axes", async ({
    page,
  }) => {
    await mountAgent(page);

    await test.step("status line names the model and lists every provider axis in its menu", async () => {
      await expect(page.getByRole("button", { name: "Session usage", exact: true })).toBeVisible();
      const segments = page.locator(".agent-status-axis");
      await expect(segments).toHaveText(["GPT-5.5"]);
      await expect(segments.nth(0)).toHaveAccessibleName("Model GPT-5.5");
      await segments.nth(0).click();
      await expect(page.locator(".agent-role-menu .control-menu-option")).toHaveText([
        "ModelGPT-5.5",
        "ReasoningMedium",
        "FastOff",
        "ModeDefault",
        "Save as role…",
        "Make defaultGPT-5.5 · Medium",
        "Set default permissions…",
      ]);
      await page.keyboard.press("Escape");
      await page.screenshot({ path: join(shotsDir, "01-status-line.png") });
      await page
        .locator(".agent-compose")
        .screenshot({ path: join(shotsDir, "00-compose-row.png") });
    });

    await test.step("model selection sends the provider value", async () => {
      const checkpoint = host.received.length;
      await openControl(page, "Model");
      const picker = page.locator(".agent-control-picker");
      await expect(picker).toBeVisible();
      await expect(picker.locator(".control-menu-option")).toHaveCount(2);
      await page.screenshot({ path: join(shotsDir, "02-model-picker.png") });

      await page.keyboard.press("ArrowDown");
      await page.keyboard.press("Enter");

      const set = await waitForAgentPayload("setControl", checkpoint);
      expect(set).toMatchObject({ axis: "model", value: "gpt-5.4-mini" });
      await expect(picker).toBeHidden();
    });

    await test.step("reasoning selection sends the thought level", async () => {
      const checkpoint = host.received.length;
      await openControl(page, "Reasoning");
      const sub = page.locator(".agent-control-picker .control-menu-option");
      await expect(sub).toHaveCount(3);
      await page.screenshot({ path: join(shotsDir, "02b-effort-submenu.png") });

      await page.keyboard.press("ArrowDown");
      await page.keyboard.press("Enter");

      const set = await waitForAgentPayload("setControl", checkpoint);
      expect(set).toMatchObject({ axis: "reasoning", value: "high" });
      await expect(page.locator(".agent-control-picker")).toBeHidden();
    });

    await test.step("boolean selection reflects the host acknowledgement", async () => {
      const checkpoint = host.received.length;
      await openControl(page, "Fast");

      const set = await waitForAgentPayload("setControl", checkpoint);
      expect(set).toMatchObject({ axis: "fast", value: "true" });

      publishControls(fastOnControls);
      await expect(page.getByRole("button", { name: "Fast On" })).toBeVisible();
      await expect(page.locator(".agent-status-role .change-mark")).toBeVisible();
      await page.screenshot({ path: join(shotsDir, "12-fast-on.png") });
    });
  });

  test("agent prose, code, composer, and chrome use the shared typography roles", async ({
    page,
  }) => {
    await mountAgent(page);
    publishPane(
      paneMessage({
        type: "item-completed",
        turnId: "t1",
        itemId: "answer-1",
        itemType: "agentMessage",
        status: "completed",
        text: "Rendered prose with `inline code`.",
      }),
    );
    host.publishHost("settings", "fonts", {
      editor: { family: '"Courier New", monospace', size: 21, weight: "700" },
      terminal: { family: "monospace", size: 13, weight: "normal" },
      interface: "Verdana, sans-serif",
      interfaceSize: 15,
      prose: "Georgia, serif",
    });

    const styles = async (selector: string): Promise<Record<string, string>> =>
      page
        .locator(selector)
        .first()
        .evaluate((element) => {
          const style = getComputedStyle(element);
          return { family: style.fontFamily, size: style.fontSize, weight: style.fontWeight };
        });
    await expect(page.locator(".agent-markdown code")).toBeVisible();
    await expect
      .poll(async () => ({
        prose: await styles(".agent-markdown"),
        code: await styles(".agent-markdown code"),
        composer: await styles("[data-agent-composer] textarea"),
        chromeFamily: (await styles(".agent-status-line")).family,
        chromeSize: (await styles(".agent-status-line")).size,
        chromeLine: await page
          .locator(".agent-status-line")
          .first()
          .evaluate((element) => getComputedStyle(element).lineHeight),
      }))
      .toEqual({
        prose: { family: "Georgia, serif", size: "21px", weight: "400" },
        code: { family: '"Courier New", monospace', size: "21px", weight: "700" },
        composer: { family: '"Courier New", monospace', size: "21px", weight: "700" },
        chromeFamily: "Verdana, sans-serif",
        // Interface text takes its size from the setting, on a line a third taller rounded up to an even pixel.
        chromeSize: "15px",
        chromeLine: "20px",
      });
  });

  test("expanded tool history keeps rich output beneath the full-width step label", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(userMessage("inspect the workspace"));
    for (const index of [1, 2]) {
      publishPane(
        paneMessage({
          type: "item-completed",
          turnId: "tool-history-turn",
          itemId: `tool-${index}`,
          itemType: "tool",
          category: "read",
          status: "completed",
          summary: `read file ${index}`,
          content: [
            {
              type: "text",
              text: `tool output ${index} ${"content ".repeat(40)}`,
            },
          ],
        }),
      );
    }

    const activity = page.locator(".agent-entry-activity", { hasText: "2 reads" });
    await activity.locator(":scope > .agent-row-disclosure > summary").click();
    const step = activity.locator(".agent-activity-step").first();
    await step.getByText("show output", { exact: true }).click();
    const geometry = await step.evaluate((element) => {
      const bounds = element.getBoundingClientRect();
      const label = element.querySelector(".agent-step-label")?.getBoundingClientRect();
      const rich = element.querySelector(".agent-entry-rich-content")?.getBoundingClientRect();
      if (label === undefined || rich === undefined) {
        throw new Error("Expanded history step is incomplete");
      }
      return {
        labelBottom: label.bottom,
        labelLeft: label.left,
        labelWidth: label.width,
        richLeft: rich.left,
        richRight: rich.right,
        richTop: rich.top,
        stepRight: bounds.right,
        stepWidth: bounds.width,
      };
    });

    expect(geometry.labelWidth).toBeGreaterThan(geometry.stepWidth / 2);
    expect(geometry.richTop).toBeGreaterThanOrEqual(geometry.labelBottom - 1);
    expect(Math.abs(geometry.richLeft - geometry.labelLeft)).toBeLessThanOrEqual(1);
    expect(Math.abs(geometry.richRight - geometry.stepRight)).toBeLessThanOrEqual(1);
  });

  test("expanded history hides long command output until the user asks for it", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(userMessage("run the noisy command"));
    publishPane(
      paneMessage({
        type: "item-completed",
        turnId: "command-output-turn",
        itemId: "command-output-1",
        itemType: "commandExecution",
        status: "completed",
        summary: "pnpm test --reporter verbose",
        text: `${"command output line\n".repeat(5_000)}COMMAND_OUTPUT_END`,
        content: [{ type: "text", text: "RICH_COMMAND_OUTPUT" }],
      }),
    );

    const activity = page.locator(".agent-entry-activity", { hasText: "ran 1 command" });
    await activity.locator(":scope > .agent-row-disclosure > summary").click();
    const step = activity.locator(".agent-activity-step");
    await expect(
      step.getByText("command pnpm test --reporter verbose", { exact: true }),
    ).toBeVisible();
    const disclosure = step.locator(".agent-tool-output-details");
    const toggle = disclosure.getByText("show output", { exact: true });
    await expect(toggle).toHaveAttribute("title", "Show tool output (Alt+O)");
    await expect(disclosure.locator(".agent-tool-output")).toHaveCount(0);
    await expect(step).not.toContainText("COMMAND_OUTPUT_END");
    await expect(step).not.toContainText("RICH_COMMAND_OUTPUT");

    await toggle.click();
    const output = disclosure.locator(".agent-tool-output");
    await expect(output).toBeVisible();
    await expect(output).toContainText("COMMAND_OUTPUT_END");
    await expect(output).toContainText("RICH_COMMAND_OUTPUT");
    const hide = disclosure.getByText("hide output", { exact: true });
    await expect(hide).toHaveAttribute("title", "Hide tool output (Alt+O)");

    await hide.focus();
    await page.keyboard.press("Alt+O");
    await expect(disclosure.locator(".agent-tool-output")).toHaveCount(0);

    publishPane(
      paneMessage({
        type: "item-completed",
        turnId: "command-output-turn",
        itemId: "later-answer",
        itemType: "agentMessage",
        status: "completed",
        text: `${"later response line\n".repeat(500)}LATER_RESPONSE_END`,
      }),
    );
    await expect(page.getByText("LATER_RESPONSE_END", { exact: false })).toBeAttached();
    const composer = page.locator("[data-agent-composer] textarea");
    await composer.focus();
    await page.keyboard.press("Alt+ArrowDown");
    await expect(disclosure).toHaveCount(1);
    await expect
      .poll(async () => {
        const body = await page.locator(".agent-body").boundingBox();
        const command = await disclosure.boundingBox();
        return body !== null && command !== null && command.y + command.height <= body.y;
      })
      .toBe(true);
    await composer.focus();
    await page.keyboard.press("Alt+O");
    await expect(disclosure.locator(".agent-tool-output")).toHaveCount(0);
  });

  test("expanded history hides read and file-change output behind the same reveal", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(userMessage("look at the file"));
    publishPane(
      paneMessage({
        type: "item-completed",
        turnId: "tool-output-turn",
        itemId: "read-1",
        itemType: "tool",
        category: "read",
        status: "completed",
        summary: "src/App.tsx",
        text: `${"file line\n".repeat(2_000)}READ_OUTPUT_END`,
      }),
    );
    publishPane(
      paneMessage({
        type: "item-completed",
        turnId: "tool-output-turn",
        itemId: "write-1",
        itemType: "fileChange",
        status: "completed",
        summary: "src/App.tsx",
        text: `${"written line\n".repeat(2_000)}WRITE_OUTPUT_END`,
      }),
    );

    const activity = page.locator(".agent-entry-activity");
    await activity.locator(":scope > .agent-row-disclosure > summary").click();
    const read = activity.locator(".agent-activity-step", { hasText: "read src/App.tsx" });
    const write = activity.locator(".agent-activity-step", { hasText: "edit src/App.tsx" });
    await expect(read.locator(".agent-tool-output")).toHaveCount(0);
    await expect(write.locator(".agent-tool-output")).toHaveCount(0);
    await expect(activity).not.toContainText("READ_OUTPUT_END");
    await expect(activity).not.toContainText("WRITE_OUTPUT_END");

    await read.getByText("show output", { exact: true }).click();
    await expect(read.locator(".agent-tool-output")).toContainText("READ_OUTPUT_END");
    await expect(write.locator(".agent-tool-output")).toHaveCount(0);
  });

  test("a failed step hides its output until the user asks for it", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(userMessage("run the failing command"));
    publishPane(
      paneMessage({
        type: "item-completed",
        turnId: "failed-turn",
        itemId: "failed-1",
        itemType: "commandExecution",
        status: "failed",
        summary: "pnpm test",
        text: "FAILURE_REASON",
      }),
    );

    const activity = page.locator(".agent-entry-activity");
    await activity.locator(":scope > .agent-row-disclosure > summary").click();
    const step = activity.locator(".agent-activity-step");
    await expect(step.locator(".agent-tool-output")).toHaveCount(0);
    await step.getByText("show output", { exact: true }).click();
    await expect(step.locator(".agent-tool-output")).toContainText("FAILURE_REASON");
    await step.getByText("hide output", { exact: true }).click();
    await expect(step.locator(".agent-tool-output")).toHaveCount(0);
  });

  test("mouse clicks return to the prompt without taking text selection or response-field focus", async ({
    page,
  }) => {
    await mountAgent(page);

    const textarea = page.locator("[data-agent-composer] textarea");
    const run = page.locator("[data-agent-composer] button[type='submit']");
    await expect(run).toBeDisabled();
    const model = page.getByRole("button", { name: /^Model / });
    await model.focus();
    await run.click({ force: true });
    await expect(textarea).toBeFocused();

    await textarea.fill("ready");
    await page.locator(".agent-surface .pane-head").click();
    await expect(textarea).toBeFocused();
    await page.keyboard.type(" after chrome");

    await model.click();
    await expect(page.locator(".agent-control-picker")).toBeVisible();
    await expect(textarea).toBeFocused();
    await page.keyboard.type(" and a button");
    await expect(textarea).toHaveValue("ready after chrome and a button");
    await page.keyboard.press("Escape");
    await textarea.fill("");

    await page.locator(".agent-empty-tagline").click();
    await expect(textarea).toBeFocused();
    publishPane(userMessage("selectable"));
    const transcript = page.locator(".agent-entry-text", { hasText: "selectable" });
    await transcript.click();
    await expect(textarea).toBeFocused();
    const box = await transcript.boundingBox();
    if (box === null) {
      throw new Error("selectable transcript text has no layout box");
    }
    const selectionY = box.y + box.height / 2;
    await page.mouse.move(box.x, selectionY);
    await page.mouse.down();
    await page.mouse.move(box.x + 100, selectionY, { steps: 5 });
    await page.mouse.up();
    await expect
      .poll(() => page.evaluate(() => document.getSelection()?.toString()))
      .toContain("selectable");

    await page.evaluate(() => document.getSelection()?.removeAllRanges());
    const runBox = await run.boundingBox();
    if (runBox === null) {
      throw new Error("disabled Run button has no layout box");
    }
    await page.mouse.move(box.x, selectionY);
    await page.mouse.down();
    await page.mouse.move(runBox.x + runBox.width / 2, runBox.y + runBox.height / 2, { steps: 5 });
    await page.mouse.up();
    await expect
      .poll(() => page.evaluate(() => document.getSelection()?.toString()))
      .toContain("selectable");

    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "input-1",
        requestId: "input-1",
        status: "pending",
        questions: [freeformQuestion],
      }),
    );
    const response = page.locator(".agent-input-request input");
    await response.click();
    await expect(response).toBeFocused();
    await response.fill("Keep this field focused");
    await expect(response).toHaveValue("Keep this field focused");
  });

  test("a tall pending request scrolls with history and retains its draft through updates", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    await page.setViewportSize({ width: 800, height: 500 });
    publishPane(userMessage("Read this earlier output before answering"));
    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "input-draft",
        requestId: "input-draft",
        status: "pending",
        questions: Array.from({ length: 6 }, (_, index) => ({
          ...freeformQuestion,
          id: `answer-${index}`,
          header: `Question ${index + 1}`,
          question: "Review the earlier explanation before answering.",
        })),
      }),
    );
    const body = page.locator(".agent-body");
    const request = body.locator(".agent-entry-request");
    const response = request.locator("input").last();
    await response.fill("Keep this answer");
    await expect(response).toBeFocused();
    expect(
      await request.evaluate((element) => element.getBoundingClientRect().height),
    ).toBeGreaterThan(await body.evaluate((element) => element.clientHeight));

    const originalResponse = await response.elementHandle();
    for (let index = 0; index < 60; index += 1) {
      publishPane(
        paneMessage({
          type: "item-completed",
          itemId: `later-update-${index}`,
          itemType: "agentMessage",
          status: "completed",
          text: `Later agent update ${index}\nwith enough text to fill the conversation history`,
        }),
      );
      await expect(
        body.locator(".agent-virtual-row", {
          hasText: new RegExp(`Later agent update ${index}\\b`),
        }),
      ).toHaveCount(1);
      expect(
        await response.evaluate((element, original) => element === original, originalResponse),
      ).toBe(true);
      await expect(response).toBeFocused();
    }
    await expect(body.locator(".agent-virtual-row").last()).toContainText("Question 6");
    await expect(response).toHaveValue("Keep this answer");
    await waitForBottom(page, body);

    await request.getByRole("button", { name: "Submit answers" }).hover();
    await page.mouse.wheel(0, -100_000);
    await expect(request).not.toBeInViewport();
    await expect(body.locator(".agent-entry-text").first()).toContainText(
      "Read this earlier output before answering",
    );
    await expect.poll(() => body.evaluate(distanceFromTop)).toBe(0);
    await expect(response).toBeFocused();
    await expect(response).toHaveValue("Keep this answer");

    publishPane(
      paneMessage({
        type: "item-completed",
        itemId: "while-reading",
        itemType: "agentMessage",
        status: "completed",
        text: "Another update while the user reads earlier output",
      }),
    );
    await expect(body.locator(".agent-virtual-row").last()).toContainText("Question 6");
    await expect(request).not.toBeInViewport();
    await expect.poll(() => body.evaluate(distanceFromTop)).toBe(0);

    const freshSession = mockSession("cx-input-draft", "fresh-input", "acp");
    host.setSessions([agentSession, freshSession]);
    host.publishSession(freshSession.address, "agent", "controls", controls);
    await page.locator('.session-chip[title^="fresh-input —"]').click();
    await expect(page.locator(".agent-empty")).toBeVisible();
    await page.locator('.session-chip[title^="acp —"]').click();
    await expect(response).toHaveValue("Keep this answer");

    const composer = page.locator("[data-agent-composer] textarea");
    await composer.focus();
    await page.keyboard.press("Alt+ArrowDown");
    await waitForBottom(page, body);
    await expect(request.getByRole("button", { name: "Submit answers" })).toBeInViewport();
    await composer.fill("line\n".repeat(12));
    await waitForBottom(page, body);
    await expect(request.getByRole("button", { name: "Submit answers" })).toBeInViewport();
    await expect(page.locator(".agent-compose")).toBeInViewport();
    await expect(response).toHaveValue("Keep this answer");
    await composer.fill("");
    await body.hover();
    await page.mouse.wheel(0, -100_000);
    await expect.poll(() => body.evaluate(distanceFromTop)).toBe(0);

    const pendingHeight = await request.evaluate(
      (element) => element.getBoundingClientRect().height,
    );
    const pendingScrollHeight = await body.evaluate((element) => element.scrollHeight);
    publishPane(paneMessage({ type: "input-resolved", itemId: "input-draft", status: "resolved" }));
    await expect(body.locator(".agent-input-request")).toHaveCount(0);
    await expect(request.locator("summary")).toHaveText("6 questions · resolved");
    const resolvedHeight = await request.evaluate(
      (element) => element.getBoundingClientRect().height,
    );
    await expect
      .poll(() => body.evaluate((element) => element.scrollHeight))
      .toBeLessThanOrEqual(pendingScrollHeight - pendingHeight + resolvedHeight + 1);
    await expect.poll(() => body.evaluate(distanceFromTop)).toBe(0);
    await composer.focus();
    await page.keyboard.press("Alt+ArrowDown");
    await waitForBottom(page, body);
    await expect(body.locator(".agent-virtual-row").last()).toContainText(
      "Another update while the user reads earlier output",
    );
  });

  test("multiple pending requests stay last and shortcuts answer the newest offscreen form", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    for (const id of ["older", "newer"]) {
      publishPane(
        paneMessage({
          type: "input-requested",
          itemId: "shared-request-item",
          turnId: id,
          requestId: `${id}-wire`,
          status: "pending",
          questions: [{ ...freeformQuestion, header: id }],
        }),
      );
      await page.locator(".agent-input-request", { hasText: id }).locator("input").fill(id);
    }
    for (let index = 0; index < 40; index += 1) {
      publishPane(userMessage(`Earlier output ${index}`));
    }
    const body = page.locator(".agent-body");
    await waitForBottom(page, body);
    await expect(body.locator(".agent-input-request")).toHaveCount(2);
    await expect(body.locator(".agent-input-request").nth(0)).toContainText("older");
    await expect(body.locator(".agent-input-request").nth(1)).toContainText("newer");
    await page.locator("[data-agent-composer] textarea").focus();
    await body.hover();
    await page.mouse.wheel(0, -100_000);
    await expect(body.locator(".agent-input-request").last()).not.toBeInViewport();
    await page.keyboard.press("Alt+Enter");
    expect(await waitForAgentPayload("input")).toMatchObject({
      requestId: "newer-wire",
      action: "accept",
      answers: { answer: ["newer"] },
    });
    publishPane(
      paneMessage({
        type: "input-resolved",
        itemId: "shared-request-item",
        turnId: "newer",
        status: "accepted",
      }),
    );
    await expect(body.locator(".agent-input-request")).toHaveCount(1);
    await expect(body.locator(".agent-input-request input")).toHaveValue("older");
    const checkpoint = host.checkpoint();
    await page.keyboard.press("Alt+Enter");
    expect(await waitForAgentPayload("input", checkpoint)).toMatchObject({
      requestId: "older-wire",
      action: "accept",
      answers: { answer: ["older"] },
    });
  });

  test("resolving an older pending request preserves the mid-history reading position", async ({
    page,
  }) => {
    await mountAgent(page);
    publishPane(userMessage("Start of history"));
    for (const id of ["older-anchor", "newer-anchor"]) {
      publishPane(
        paneMessage({
          type: "input-requested",
          itemId: id,
          requestId: id,
          status: "pending",
          questions: [{ ...freeformQuestion, header: id }],
        }),
      );
    }
    for (let index = 0; index < 50; index += 1) {
      publishPane(userMessage(`Read earlier finding ${index}\nKeep this passage in place.`));
    }
    const body = page.locator(".agent-body");
    await waitForBottom(page, body);
    await body.hover();
    await page.mouse.wheel(0, -1_400);
    await expect(body.locator(".agent-input-request").first()).not.toBeInViewport();
    const anchor = await body.evaluate(async (element) => {
      let previous = element.scrollTop;
      let stationaryFrames = 0;
      while (stationaryFrames < 2) {
        await new Promise<void>((resolve) => requestAnimationFrame(() => setTimeout(resolve, 0)));
        stationaryFrames = previous === element.scrollTop ? stationaryFrames + 1 : 0;
        previous = element.scrollTop;
      }
      const viewport = element.getBoundingClientRect();
      const row = [...element.querySelectorAll<HTMLElement>(".agent-virtual-row")].find(
        (candidate) => candidate.getBoundingClientRect().bottom > viewport.top,
      );
      if (row === undefined) throw new Error("No visible transcript anchor");
      return {
        id: row.dataset.transcriptEntry!,
        top: row.getBoundingClientRect().top - viewport.top,
      };
    });
    publishPane(
      paneMessage({ type: "input-resolved", itemId: "older-anchor", status: "accepted" }),
    );
    await expect(body.locator(".agent-input-request")).toHaveCount(1);
    await expect
      .poll(() =>
        body.evaluate((element, previous) => {
          const row = [...element.querySelectorAll<HTMLElement>(".agent-virtual-row")].find(
            (candidate) => candidate.dataset.transcriptEntry === previous.id,
          );
          if (row === undefined) return Number.POSITIVE_INFINITY;
          return Math.abs(
            row.getBoundingClientRect().top - element.getBoundingClientRect().top - previous.top,
          );
        }, anchor),
      )
      .toBeLessThanOrEqual(1);
  });

  test("a multi-select input returns advertised and custom answers", async ({ page }) => {
    await mountAgent(page);
    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "input-multiple",
        requestId: "input-multiple",
        status: "pending",
        questions: [
          {
            ...freeformQuestion,
            id: "choices",
            header: "Choices",
            question: "Choose one or more values",
            kind: "array",
            allowsOther: true,
            minimumLength: 1,
            options: [
              { value: "one", label: "One", description: "First choice." },
              { value: "two", label: "Two", description: "Second choice." },
            ],
          },
        ],
      }),
    );

    const request = page.locator(".agent-input-request");
    await expect(request.getByText("First choice.", { exact: true })).toBeVisible();
    await expect(request.getByText("Second choice.", { exact: true })).toBeVisible();
    await request.getByRole("checkbox", { name: "One" }).check();
    await request.getByRole("checkbox", { name: "Other" }).check();
    const other = request.getByRole("textbox", { name: "Other answer" });
    await other.fill("custom");
    await other.press("Enter");

    expect(await waitForAgentPayload("input")).toMatchObject({
      requestId: "input-multiple",
      answers: { choices: ["one", "custom"] },
    });
  });

  test("a single-choice question answers from its rows, Alt+N, and Other", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    const choice = (itemId: string) =>
      paneMessage({
        type: "input-requested",
        itemId,
        requestId: itemId,
        status: "pending",
        text: "Where should the session live?",
        questions: [
          {
            ...freeformQuestion,
            id: "store",
            header: "Session store",
            question: "Where should the session live?",
            required: false,
            allowsOther: true,
            options: [
              { value: "cookie", label: "Cookie", description: "Signed, httpOnly cookie." },
              { value: "redis", label: "Redis", description: "Server-side session." },
            ],
          },
        ],
      });
    publishPane(choice("choice-older"));
    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "form-newer",
        requestId: "form-newer",
        status: "pending",
        questions: [freeformQuestion],
      }),
    );

    const card = page.locator(".agent-body .agent-entry-waiting", {
      has: page.locator(".agent-choice-head"),
    });
    const rows = page.locator(".agent-choice-row");
    await expect(card.locator(".agent-entry-head")).toHaveCount(0);
    await expect(card.locator(".agent-question-title")).toHaveText("Session store");
    await expect(card.getByText("Where should the session live?", { exact: true })).toHaveCount(1);
    await expect(card.locator(".agent-entry-text")).toHaveCount(0);
    await expect(rows.first()).toHaveClass(/default/);
    // The newer form owns the keys, so the older card advertises none.
    await expect(card.locator(".agent-choice-key")).toHaveCount(0);
    await expect(page.locator(".agent-body .agent-input-request")).toHaveCount(1);
    const labelLeft = async (): Promise<number | undefined> =>
      (await card.locator(".agent-choice-label").first().boundingBox())?.x;
    const unkeyedLeft = await labelLeft();
    await page.locator("[data-agent-composer] textarea").focus();
    await page.keyboard.press("Alt+1");
    await page.keyboard.press("Alt+N");
    expect(await waitForAgentPayload("input")).toMatchObject({
      requestId: "form-newer",
      action: "decline",
    });
    publishPane(paneMessage({ type: "input-resolved", itemId: "form-newer", status: "declined" }));

    await expect(card.locator(".agent-choice-key")).toHaveText(["Alt+1", "Alt+2"]);
    expect(await labelLeft()).toBe(unkeyedLeft);
    await expect(rows.first()).toHaveAttribute("title", "Cookie (Alt+1, Alt+Enter)");
    await expect(card.getByRole("button", { name: "Decline", exact: true })).toHaveAttribute(
      "title",
      "Decline request (Alt+N)",
    );
    await card.screenshot({ path: join(shotsDir, "17-choice-request.png") });
    let checkpoint = host.checkpoint();
    await page.keyboard.press("Alt+2");
    expect(await waitForAgentPayload("input", checkpoint)).toMatchObject({
      requestId: "choice-older",
      action: "accept",
      answers: { store: ["redis"] },
    });
    publishPane(
      paneMessage({ type: "input-resolved", itemId: "choice-older", status: "accepted" }),
    );
    await expect(rows).toHaveCount(0);

    publishPane(choice("choice-other"));
    const other = page.getByRole("textbox", { name: "Other answer" });
    // The first row is marked, and advertises the accept key, only while that key would send it.
    for (const typed of ["Postgres", " ", "Postgres"]) {
      await other.fill(typed);
      const marked = typed.trim() === "";
      await expect(page.locator(".agent-choice-row.default")).toHaveCount(marked ? 1 : 0);
      await expect(rows.first()).toHaveAttribute(
        "title",
        marked ? "Cookie (Alt+1, Alt+Enter)" : "Cookie (Alt+1)",
      );
    }
    checkpoint = host.checkpoint();
    await other.press("Enter");
    expect(await waitForAgentPayload("input", checkpoint)).toMatchObject({
      requestId: "choice-other",
      action: "accept",
      answers: { store: ["Postgres"] },
    });
    publishPane(
      paneMessage({ type: "input-resolved", itemId: "choice-other", status: "accepted" }),
    );
    await expect(rows).toHaveCount(0);

    publishPane(choice("choice-click"));
    checkpoint = host.checkpoint();
    await page.locator(".agent-choice-row", { hasText: "Cookie" }).click();
    expect(await waitForAgentPayload("input", checkpoint)).toMatchObject({
      requestId: "choice-click",
      answers: { store: ["cookie"] },
    });
  });

  test("schema titles stay visible and request context appears once in questions and history", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    const title =
      "Given that distinction, what should ‘Current’ show? Actual message replies will stay visible in either case.";
    const notice = "Codex keeps working while you answer. Your answer continues the conversation.";
    for (const description of ["", notice]) {
      const id = description === "" ? "title-only" : "repeated-context";
      publishPane(
        paneMessage({
          type: "input-requested",
          itemId: id,
          requestId: id,
          status: "pending",
          summary: notice,
          questions: [
            {
              ...freeformQuestion,
              header: title,
              question: description,
              allowsOther: true,
              options: [
                {
                  value: "latest",
                  label: "Latest reasoning summary as one compact status row (recommended)",
                  description: "",
                },
              ],
            },
          ],
        }),
      );
      const card = page.locator(".agent-entry-question.agent-entry-waiting");
      await expect(card.locator(".agent-question-title")).toHaveText(title);
      await expect(card.getByText(notice, { exact: true })).toHaveCount(1);
      await expect(card.locator(".agent-question-description")).toHaveCount(0);
      expect(await card.evaluate((element) => getComputedStyle(element).boxShadow)).toBe("none");
      const send = card.getByRole("button", { name: "Send", exact: true });
      await expect(send).toBeDisabled();
      await card.getByRole("textbox", { name: "Other answer" }).fill("Keep both");
      const checkpoint = host.checkpoint();
      await send.click();
      expect(await waitForAgentPayload("input", checkpoint)).toMatchObject({
        requestId: id,
        answers: { answer: ["Keep both"] },
      });
      publishPane(
        paneMessage({
          type: "input-resolved",
          itemId: id,
          status: "accepted",
          answers: { answer: ["Keep both"] },
        }),
      );
      const answered = page.locator(".agent-entry-question").last();
      await answered.locator(".agent-request-details > summary").click();
      await expect(answered.locator(".agent-question-title")).toHaveText(title);
      await expect(answered.getByText(notice, { exact: true })).toHaveCount(1);
      await expect(answered.locator(".agent-input-choice.chosen")).toContainText("Keep both");
    }
  });

  test("a resolved input request reopens its prompt, options, and answer", async ({ page }) => {
    await mountAgent(page);
    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "input-review",
        requestId: "input-review",
        status: "pending",
        questions: [
          {
            ...freeformQuestion,
            id: "scope",
            header: "Scope",
            question: "How much of this should I build?",
            options: [
              { value: "all", label: "Everything", description: "Ship the whole feature." },
              { value: "some", label: "Just the fix", description: "Only the reported bug." },
              {
                value: "spike",
                label: "A throwaway spike",
                description: "Enough to answer the question, then delete it.",
              },
            ],
          },
        ],
      }),
    );
    const request = page.locator(".agent-body .agent-entry-request");
    await expect(request.getByText("Ship the whole feature.", { exact: true })).toBeVisible();
    await request.screenshot({ path: join(shotsDir, "15-input-request.png") });
    await request.locator(".agent-choice-row", { hasText: "Everything" }).click();
    expect(await waitForAgentPayload("input")).toMatchObject({
      requestId: "input-review",
      answers: { scope: ["all"] },
    });
    publishPane(
      paneMessage({
        type: "input-resolved",
        itemId: "input-review",
        status: "accepted",
        answers: { scope: ["all"] },
      }),
    );

    const resolved = page.locator(".agent-entry-request");
    await expect(resolved.locator(".agent-entry-status")).toHaveCount(0);
    await expect(resolved.locator("summary")).toHaveText("Scope → Everything");
    await expect(resolved.getByText("Ship the whole feature.")).toHaveCount(0);
    await resolved.locator(".agent-request-details > summary").click();
    await expect(
      resolved.getByText("How much of this should I build?", { exact: true }),
    ).toBeVisible();
    await expect(resolved.getByText("Ship the whole feature.", { exact: true })).toBeVisible();
    await expect(resolved.getByText("Only the reported bug.", { exact: true })).toBeVisible();
    await expect(resolved.locator(".agent-input-choice.chosen")).toHaveText(
      "EverythingShip the whole feature.",
    );
    await resolved.screenshot({ path: join(shotsDir, "16-input-review.png") });
  });

  test("free-form arrays and untouched booleans return typed form values", async ({ page }) => {
    await mountAgent(page);
    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "input-array",
        requestId: "input-array",
        status: "pending",
        questions: [
          {
            ...freeformQuestion,
            id: "paths",
            kind: "array",
            required: true,
            minimumLength: 2,
            maximumLength: 3,
          },
        ],
      }),
    );

    const form = page.locator(".agent-input-request");
    const array = form.locator('textarea[placeholder="One value per line"]');
    await array.fill("src/one.ts");
    await form.getByRole("button", { name: "Submit answers" }).click();
    await expect(array).toBeFocused();
    expect(await array.evaluate((input) => input.validationMessage)).toContain("at least 2 values");

    await array.fill("src/one.ts\nsrc/two.ts");
    await form.getByRole("button", { name: "Submit answers" }).click();
    expect(await waitForAgentPayload("input")).toMatchObject({
      requestId: "input-array",
      action: "accept",
      answers: { paths: ["src/one.ts", "src/two.ts"] },
    });
    publishPane(paneMessage({ type: "input-resolved", itemId: "input-array", status: "accepted" }));

    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "input-boolean",
        requestId: "input-boolean",
        status: "pending",
        questions: [
          {
            ...freeformQuestion,
            id: "enabled",
            kind: "boolean",
            required: true,
          },
        ],
      }),
    );
    const beforeBoolean = host.received.length;
    await page
      .locator(".agent-input-request")
      .getByRole("button", { name: "Submit answers" })
      .click();
    expect(await waitForAgentPayload("input", beforeBoolean)).toMatchObject({
      requestId: "input-boolean",
      action: "accept",
      answers: { enabled: ["false"] },
    });
  });

  test("the input shortcut honors native form validation", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "input-validation",
        requestId: "input-validation",
        status: "pending",
        questions: [{ ...freeformQuestion, pattern: "^ok$" }],
      }),
    );

    for (let index = 0; index < 40; index += 1) {
      publishPane(userMessage(`History before the pending form ${index}`));
    }
    const input = page.locator(".agent-input-request input");
    await input.fill("invalid");
    const beforeInvalid = host.received.length;
    await page.locator("[data-agent-composer] textarea").click();
    await page.locator(".agent-body").hover();
    await page.mouse.wheel(0, -100_000);
    await expect(input).not.toBeInViewport();
    await page.keyboard.press("Alt+Enter");
    await expect(input).toBeFocused();
    expect(await input.evaluate((element) => element.validationMessage)).not.toBe("");
    expect(lastAgentPayload("input")).toBeUndefined();

    await input.fill("ok");
    await page.locator("[data-agent-composer] textarea").click();
    await page.keyboard.press("Alt+Enter");
    expect(await waitForAgentPayload("input", beforeInvalid)).toMatchObject({
      requestId: "input-validation",
      action: "accept",
      answers: { answer: ["ok"] },
    });
  });

  test("form and URL requests expose distinct decline and cancel actions", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "form-decline",
        requestId: "form-decline",
        itemType: "elicitation",
        status: "pending",
        questions: [freeformQuestion],
      }),
    );

    const form = page.locator(".agent-body .agent-input-request");
    await expect(form.getByRole("button", { name: "Decline", exact: true })).toHaveAttribute(
      "title",
      "Decline request (Alt+N)",
    );
    await expect(form.getByRole("button", { name: "Cancel", exact: true })).toHaveAttribute(
      "title",
      "Cancel request",
    );
    await page.locator("[data-agent-composer] textarea").click();
    const formDecision = waitForAgentPayload("input");
    await page.keyboard.press("Alt+n");
    expect(await formDecision).toMatchObject({
      requestId: "form-decline",
      action: "decline",
      answers: {},
    });
    publishPane(paneMessage({ type: "input-resolved", itemId: "form-decline", status: "decline" }));

    publishPane(
      paneMessage({
        type: "input-requested",
        itemId: "url-decline",
        requestId: "url-decline",
        itemType: "url",
        resourceUri: "https://example.test/login",
        status: "pending",
      }),
    );
    const url = page.locator(".agent-body .agent-entry-request").last();
    await expect(url.getByText("https://example.test/login", { exact: true })).toBeVisible();
    await expect(url.getByRole("link", { name: "https://example.test/login" })).toHaveCount(0);
    const decline = url.getByRole("button", { name: "Decline", exact: true });
    await expect(decline).toHaveAttribute("title", "Decline request (Alt+N)");
    await expect(url.getByRole("button", { name: "Cancel", exact: true })).toHaveAttribute(
      "title",
      "Cancel request",
    );
    await page.locator("[data-agent-composer] textarea").click();
    const urlDecision = waitForAgentPayload("input", host.received.length);
    await url.getByRole("button", { name: "Cancel", exact: true }).click();
    expect(await urlDecision).toMatchObject({
      requestId: "url-decline",
      action: "cancel",
      answers: {},
    });
  });

  test("status line shows Git's HEAD diff instead of the review aggregation", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    host.files.set("/workspace/one.ts", "export const one = true;\n");
    host.publishSession(agentSession.address, "review", "changes", {
      label: "",
      files: [
        { path: "/workspace/one.ts", name: "one.ts", added: 7, removed: 1, line: 2 },
        { path: "/workspace/two.ts", name: "two.ts", added: 5, removed: 3, line: 4 },
      ],
      diffs: [],
    });
    host.publishSession(agentSession.address, "git", "status", {
      branch: "main",
      dirty: true,
      added: 3,
      removed: 8,
      error: null,
    });

    const counts = page.locator(".agent-status-diff");
    await expect(counts).toHaveText("+3/-8");
    await expect(counts).toHaveAttribute(
      "title",
      "3 lines added, 8 removed since HEAD — review a diff",
    );
    const [chipBox, statusBox] = await Promise.all([
      counts.boundingBox(),
      page.locator(".agent-status-line").boundingBox(),
    ]);
    expect(chipBox).not.toBeNull();
    expect(statusBox).not.toBeNull();
    expect((chipBox?.x ?? 0) + (chipBox?.width ?? 0)).toBeLessThanOrEqual(
      (statusBox?.x ?? 0) + (statusBox?.width ?? 0),
    );
    // The totals open the session's diffs; Uncommitted is the diff they count.
    await counts.click();
    await page.locator(".context-menu").getByText("Uncommitted", { exact: true }).click();
    const diffAgainst = await host.waitForSession(
      agentSession.address,
      "request",
      "commands",
      "invoke",
    );
    expect(diffAgainst.payload).toMatchObject({ id: "weavie.diff.againstHead" });

    host.publishSession(agentSession.address, "review", "changes", {
      label: "",
      files: [],
      diffs: [],
    });
    await expect(counts).toHaveText("+3/-8");
    host.publishSession(agentSession.address, "git", "status", {
      branch: "main",
      dirty: false,
      added: 0,
      removed: 0,
      error: null,
    });
    await expect(counts).toHaveCount(0);
  });

  test("Shift+Tab and /plan share the Plan-mode command and advertise its binding", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();

    await page.getByRole("button", { name: /^Model / }).click();
    await expect(
      page.locator(".agent-role-menu .control-menu-option", { hasText: "ModeDefault" }),
    ).toHaveAttribute("title", /Shift\+Tab/);
    await page.keyboard.press("Escape");
    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.click();
    await page.keyboard.press("Shift+Tab");
    expect(await waitForAgentPayload("setControl")).toMatchObject({
      axis: "mode",
      value: "plan",
    });

    publishControls(planControls);
    await expect(page.getByRole("button", { name: "Mode Plan" })).toHaveAttribute(
      "title",
      /Shift\+Tab/,
    );
    await textarea.fill("/plan");
    const row = page.locator(".agent-slash-option", { hasText: "/plan" });
    await expect(row).toContainText("Shift+Tab");
    await page.screenshot({ path: join(shotsDir, "13-plan-mode.png") });
    await page.keyboard.press("Enter");
    await expect.poll(() => lastAgentPayload("setControl")?.value).toBe("default");
  });

  test("a completed plan opens as a read-only editor document", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(
      paneMessage({
        type: "item-completed",
        threadId: "thread-plan",
        turnId: "turn-plan",
        itemId: "plan-1",
        itemType: "plan",
        text: "# Implementation\n\n1. Add the plan document.",
        status: "completed",
      }),
    );

    const card = page.locator(".agent-entry-plan");
    await expect(card).toContainText("Ready to review in the editor");
    await expect(card).not.toContainText("Implementation");
    const open = card.getByRole("button", { name: "Open plan" });
    await expect(open).toHaveAttribute("title", "Open plan in editor (Alt+P)");
    const planPath = "agent-plan:cx:thread-plan:turn-plan:plan-1";
    const requestOpen = async (after: number): Promise<void> => {
      await open.click();
      const request = await host.waitForSession(
        agentSession.address,
        "request",
        "agent",
        "openPlan",
        after,
      );
      expect(request.payload).toMatchObject({
        threadId: "thread-plan",
        turnId: "turn-plan",
        itemId: "plan-1",
      });
      host.respond(request, true);
    };
    const publishPlan = (): void => {
      host.publishSession(agentSession.address, "editor", "agentPlan", {
        id: "cx:thread-plan:turn-plan:plan-1",
        path: planPath,
        title: "Implementation plan",
        markdown:
          "# Implementation\n\n1. Add the plan document.\n\n" +
          "```mermaid\nflowchart LR\n  A[Plan] --> B[Ship]\n```",
      });
    };
    const openPlan = (): void => {
      host.publishSession(agentSession.address, "editor", "openOverlay", {
        path: planPath,
        kind: "plan",
        intent: "navigation",
      });
    };

    await requestOpen(host.checkpoint());
    publishPlan();
    openPlan();

    const plan = page.locator(".editor-plan");
    await expect(plan).toBeVisible();
    await expect(plan.locator(".editor-plan-head h1")).toHaveText("Implementation plan");
    await expect(plan.locator(".agent-markdown")).toContainText("Add the plan document.");
    await expect(plan.locator(".mermaid-rendered > svg")).toBeVisible();
    await expect(page.locator(".editor-tab", { hasText: "Implementation plan" })).toBeVisible();
    await page.screenshot({ path: join(shotsDir, "14-plan-document.png") });

    await page.setViewportSize({ width: 390, height: 844 });
    await page.getByRole("button", { name: "Agent", exact: true }).click();
    await requestOpen(host.checkpoint());
    await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
    publishPlan();
    await expect(page.locator(".mobile-surface-button.active")).toHaveText("Agent");
    openPlan();
    await expect(page.locator(".mobile-surface-button.active")).toHaveText("Code");
    await expect(plan).toBeVisible();
  });

  // The order a reconnect resync replays in: the editor session (reopening the plan tab) lands before the plan
  // document, so the pane mounts against an empty store and must still render once the content arrives.
  test("a plan tab restored before its document renders when the document replays", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    const planPath = "agent-plan:cx:thread-plan:turn-plan:plan-1";

    host.publishSession(agentSession.address, "editor", "restore", {
      session: {
        active: planPath,
        open: [{ path: planPath, kind: "plan", viewState: null }],
      },
    });
    await expect(page.locator(".editor-plan")).toBeVisible();

    host.publishSession(agentSession.address, "editor", "agentPlan", {
      id: "cx:thread-plan:turn-plan:plan-1",
      path: planPath,
      title: "Implementation plan",
      markdown: "# Implementation\n\n1. Add the plan document.",
    });

    await expect(page.locator(".editor-plan-head h1")).toHaveText("Implementation plan");
    await expect(page.locator(".agent-markdown")).toContainText("Add the plan document.");
    await expect(page.locator(".editor-tab", { hasText: "Implementation plan" })).toBeVisible();
  });

  test("status line reviews the current branch's pull request in Weavie", async ({ page }) => {
    await mountAgent(page);
    const url = `${host.url}/pull/123`;
    const reviewRequests = () =>
      host.received.filter(
        (message) =>
          message.scope === "session" &&
          message.name === "invoke" &&
          (message.payload as { id?: string }).id === "weavie.diff.againstBranchBase",
      ).length;
    publishCatalog();
    host.publishSession(agentSession.address, "git", "status", {
      branch: "feat/native-ui-pr",
      dirty: false,
    });
    host.publishSession(agentSession.address, "git", "pullRequest", {
      branch: "feat/native-ui-pr",
      pullRequest: { number: 123, url, state: "open" },
      error: null,
    });

    const link = page.locator(".agent-status-pr");
    await expect(link).toHaveText("#123");
    const modifier = process.platform === "darwin" ? "⌘" : "Ctrl";
    await expect(link).toHaveAttribute(
      "title",
      new RegExp(`Review PR #123 in Weavie — open it on GitHub \\(${modifier}\\+Shift\\+G\\)`),
    );
    await link.click();
    await expect.poll(reviewRequests).toBe(1);

    host.publishSession(agentSession.address, "git", "pullRequest", {
      branch: "feat/native-ui-pr",
      pullRequest: { number: 123, url, state: "merged" },
      error: "temporary network failure",
    });
    await expect(link).toHaveText("#123 · Merged");
    await expect(link).toHaveAttribute("title", /last refresh failed: temporary network failure/);
    await expect(page.locator(".agent-status-unavailable")).toHaveCount(0);

    const thread = {
      id: "t1",
      path: "/w/a.ts",
      line: 1,
      side: "right",
      outdated: false,
      resolved: false,
    };
    host.publishSession(agentSession.address, "pullRequests", "comments", {
      set: {
        number: 123,
        url,
        headSha: "abc",
        viewer: { login: "me", avatarUrl: "" },
        viewerIsAuthor: false,
        pending: null,
        changedPaths: [],
        threads: [thread, { ...thread, id: "t2" }].map((t) => ({ ...t, comments: [] })),
      },
      error: "rate limited",
    });
    await expect(link).toHaveText("#123 · Merged · 2 threads");
    await expect(link).toHaveAttribute("title", /review comments failed to load: rate limited/);
    await expect(link).toHaveClass(/agent-status-warn/);

    host.publishSession(agentSession.address, "git", "status", {
      branch: "another-branch",
      dirty: false,
    });
    await expect(link).toHaveCount(0);
  });

  test("subagent completion keeps the primary turn working until its own result", async ({
    page,
  }) => {
    await mountAgent(page);
    publishPane(
      paneMessage({
        type: "user-message",
        threadId: "thread-primary",
        text: "Do the work",
      }),
    );
    publishPane(
      paneMessage({
        type: "turn-started",
        threadId: "thread-primary",
        turnId: "turn-primary",
        isPrimaryThread: true,
      }),
    );
    publishPane(
      paneMessage({
        type: "turn-started",
        threadId: "thread-subagent",
        turnId: "turn-subagent",
        isPrimaryThread: false,
      }),
    );
    publishPane(
      paneMessage({
        type: "item-completed",
        threadId: "thread-subagent",
        turnId: "turn-subagent",
        itemId: "subagent-update",
        itemType: "agentMessage",
        isPrimaryThread: false,
        text: "Subagent found the cause.",
      }),
    );
    publishPane(
      paneMessage({
        type: "turn-completed",
        threadId: "thread-subagent",
        turnId: "turn-subagent",
        isPrimaryThread: false,
      }),
    );

    await expect(page.locator(".agent-working")).toBeVisible();
    await expect(page.locator(".agent-compose button[type='submit']")).toHaveText("Steer");
    await expect(
      page.locator(".agent-markdown", { hasText: "Subagent found the cause." }),
    ).toBeVisible();

    publishPane(
      paneMessage({
        type: "item-completed",
        threadId: "thread-primary",
        turnId: "turn-primary",
        itemId: "primary-result",
        itemType: "agentMessage",
        isPrimaryThread: true,
        text: "Primary work is done.",
      }),
    );
    publishPane(
      paneMessage({
        type: "turn-completed",
        threadId: "thread-primary",
        turnId: "turn-primary",
        isPrimaryThread: true,
      }),
    );

    await expect(page.locator(".agent-working")).toHaveCount(0);
    await expect(page.locator(".agent-compose button[type='submit']")).toHaveText("Run");
    await expect(
      page.locator(".agent-entry-result", { hasText: "Primary work is done." }),
    ).toContainText("Results");
  });

  test("exhausted quota fills the context circle until the quota resets", async ({ page }) => {
    const now = new Date("2026-01-01T00:00:00Z");
    await page.clock.install({ time: now });
    await mountAgent(page);
    host.publishSession(agentSession.address, "agent", "usage", {
      state: {
        contextWindow: { usedTokens: 3, capacityTokens: 100 },
        limits: [
          { id: "seven_day", status: "warning", usedPercent: 95, resetsAtMs: null },
          {
            id: "five_hour",
            status: "exhausted",
            usedPercent: null,
            resetsAtMs: now.getTime() + 60_000,
          },
        ],
      },
    });
    const usage = page.getByRole("button", { name: /^Context window 3% used/ });
    const circle = usage.locator(".agent-usage-circle");
    await expect(usage).toHaveAccessibleName(/5-hour limit: Limit reached/);
    await expect(circle).toHaveCSS("background-image", /conic-gradient\(.+ 100%,/);
    const red = await circle.evaluate((el) => getComputedStyle(el).color);
    await page.clock.fastForward(60_000);
    await expect(usage).toHaveAccessibleName(
      "Context window 3% used, Weekly limit: 95% used · approaching limit",
    );
    await expect(circle).toHaveCSS("background-image", /conic-gradient\(.+ 3%,/);
    await expect(circle).toHaveCSS("color", red);
  });

  for (const width of [900, 390]) {
    test(`overflowing controls ${width < 760 ? "scroll" : "wrap"} and stay keyboard reachable at ${width}px`, async ({
      page,
    }) => {
      await mountAgent(page);
      await expect(page.locator(".editor")).toHaveAttribute("data-ready", "true");
      await page.setViewportSize({ width, height: 800 });
      if (width < 760) await page.getByRole("button", { name: "Agent", exact: true }).click();
      publishControls({
        state: {
          ...changedControls.state,
          axes: controls.state.axes.map((axis) => ({
            ...axis,
            valueLabel: `${axis.valueLabel} — provider-specific configuration`,
          })),
        },
      });
      host.publishSession(agentSession.address, "agent", "usage", {
        state: {
          contextWindow: { usedTokens: 34, capacityTokens: 100 },
          limits: [{ id: "seven_day", status: "warning", usedPercent: 95, resetsAtMs: null }],
        },
      });
      const circle = page.locator(".agent-usage-circle");
      await expect(circle).toBeVisible();
      const initialCircle = (await circle.boundingBox())!;
      const bar = page.locator(".agent-status-scroll");
      const first = page.getByRole("button", { name: /^Model / });
      const last = page.getByRole("button", { name: /^Mode / });
      if (width < 760) {
        await expect
          .poll(() => bar.evaluate((element) => element.scrollWidth - element.clientWidth))
          .toBeGreaterThan(0);
        await bar.hover();
        await page.mouse.wheel(150, 0);
        await expect.poll(() => bar.evaluate((element) => element.scrollLeft)).toBeGreaterThan(0);
        const horizontalPosition = await bar.evaluate((element) => element.scrollLeft);
        await bar.hover();
        await page.mouse.wheel(0, 150);
        await expect
          .poll(() => bar.evaluate((element) => element.scrollLeft))
          .toBeGreaterThan(horizontalPosition);
        // Compact controls are touch targets spanning the pane head, on the label's baseline.
        const head = page.locator(".agent-surface .pane-head");
        expect(await head.evaluate((element) => element.clientHeight)).toBe(44);
        expect((await first.boundingBox())?.height).toBeGreaterThanOrEqual(39);
        const textBottom = (selector: string): Promise<number> =>
          head
            .locator(selector)
            .first()
            .evaluate((element) => {
              const range = document.createRange();
              range.selectNodeContents(element);
              return range.getBoundingClientRect().bottom;
            });
        expect(await textBottom(".agent-status-axis .agent-status-value")).toBe(
          await textBottom(".pane-label"),
        );
      } else {
        await expect
          .poll(() => bar.evaluate((element) => element.scrollWidth - element.clientWidth))
          .toBe(0);
        const firstRow = (await first.boundingBox())!.y;
        const lastRow = (await last.boundingBox())!.y;
        expect(lastRow).toBeGreaterThan(firstRow);
        await expect(first).toBeInViewport({ ratio: 1 });
        await expect(last).toBeInViewport({ ratio: 1 });
      }
      // Fractional text widths must stay fully visible at the browser's integer scroll limit.
      await last.evaluate((element) => {
        element.style.width = `${Math.floor(element.getBoundingClientRect().width) + 0.375}px`;
      });
      await first.focus();
      await page.keyboard.press("Tab");
      await page.keyboard.press("Tab");
      await page.keyboard.press("Tab");
      await expect(last).toBeFocused();
      await expect(last).toBeInViewport({ ratio: 1 });
      await expect(circle).toBeInViewport({ ratio: 1 });
      expect((await circle.boundingBox())!.x).toBe(initialCircle.x);
      await page.keyboard.press("Enter");
      const option = page.getByRole("option", { name: "Plan", exact: true });
      await expect(option).toBeInViewport({ ratio: 1 });
      await option.click();
      expect(await waitForAgentPayload("setControl")).toMatchObject({
        axis: "mode",
        value: "plan",
      });

      await last.evaluate((element) => element.style.removeProperty("width"));
      await page.setViewportSize({ width: 1600, height: 900 });
      publishControls(changedControls);
      await expect
        .poll(() => bar.evaluate((element) => element.scrollWidth - element.clientWidth))
        .toBe(0);
      const buttons = bar.locator(".agent-status-axis");
      await expect(buttons).toHaveCount(4);
      // The short labels render after the publish, so wait for them to share one row.
      await expect
        .poll(() =>
          buttons.evaluateAll(
            (elements) =>
              new Set(elements.map((element) => element.getBoundingClientRect().top)).size,
          ),
        )
        .toBe(1);
      await expect(bar.locator(".agent-status-glyph")).not.toHaveCount(0);
      for (const row of await page.locator(".agent-status-line, .pane-footer").all()) {
        expect(await iconsOffText(row)).toEqual([]);
      }
    });
  }

  test("a control picker is dismissed by clicking away or its own segment", async ({ page }) => {
    await mountAgent(page);

    const model = page.getByRole("button", { name: /^Model / });
    const picker = page.locator(".agent-control-picker");
    await model.click();
    await expect(picker).toBeVisible();

    // The menu can cover the centre of the transcript. Click outside it near the top.
    await page.locator(".agent-body").click({ position: { x: 12, y: 12 } });
    await expect(picker).toBeHidden();
    expect(lastAgentPayload("setControl")).toBeUndefined();

    // The segment that opened it closes it again.
    await model.click();
    await expect(picker).toBeVisible();
    await model.click();
    await expect(picker).toBeHidden();

    // Another axis's segment switches the picker instead of leaving the first one open.
    publishControls(fastOnControls);
    await model.click();
    await page.getByRole("button", { name: /^Fast / }).click();
    await expect(picker).toHaveCount(1);
    await expect(picker).toContainText("Fast");
    expect(lastAgentPayload("setControl")).toBeUndefined();
  });

  test("control pickers retain keyboard highlights through host re-pushes", async ({ page }) => {
    await mountAgent(page);

    await test.step("reasoning highlight survives", async () => {
      await openControl(page, "Reasoning");
      await page.keyboard.press("ArrowDown");
      const high = page.locator(".control-menu-option", { hasText: "High" });
      await expect(high).toHaveClass(/active/);

      publishControls(controls);
      await expect(high).toHaveClass(/active/);
    });
    await page.keyboard.press("Escape");

    await test.step("model highlight survives and selects the highlighted value", async () => {
      await openControl(page, "Model");
      const options = page.locator(".agent-control-picker .control-menu-option");
      await expect(options.nth(0)).toHaveClass(/active/); // seeded on the current value
      await page.keyboard.press("ArrowDown");
      await expect(options.nth(1)).toHaveClass(/active/);

      // A control re-push (which every SetControl triggers) must not re-seed the highlight mid-use.
      publishControls(controls);
      await expect(options.nth(1)).toHaveClass(/active/);

      // Keyboard selection still applies the highlighted option after the re-push.
      await page.keyboard.press("Enter");
      const set = await waitForAgentPayload("setControl");
      expect(set).toMatchObject({ axis: "model", value: "gpt-5.4-mini" });
    });
  });

  test("a draft past the line cap scrolls inside its box, clear of the edge and the underline", async ({
    page,
  }) => {
    await mountAgent(page);

    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.fill(Array.from({ length: 12 }, (_, line) => `line ${line}`).join("\n"));
    expect(await textarea.evaluate((el) => el.scrollHeight > el.clientHeight)).toBe(true);

    // The textarea's box is where the scrolled draft is clipped.
    const box = (await page.locator(".agent-compose-draft").boundingBox())!;
    const clip = (await textarea.boundingBox())!;
    expect(clip.y - box.y).toBeGreaterThanOrEqual(2);
    expect(box.y + box.height - (clip.y + clip.height)).toBeGreaterThanOrEqual(2);
  });

  test("typing / opens the slash menu and inserts a provider command", async ({ page }) => {
    await mountAgent(page);

    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.click();
    await page.keyboard.type("/");

    const menu = page.locator(".agent-slash-menu");
    await expect(menu).toBeVisible();
    await expect(menu.locator(".agent-slash-option")).toHaveCount(5);
    await expect(menu).toContainText("/clear");
    await expect(menu).toContainText("/model");
    await expect(menu).toContainText("/plan");
    await expect(menu).toContainText("/review-pr");
    await page.screenshot({ path: join(shotsDir, "03-slash-menu.png") });

    await page.keyboard.type("rev");
    await expect(menu.locator(".agent-slash-option")).toHaveCount(1);
    await page.keyboard.press("Enter");
    await expect(menu).toBeHidden();
    await expect(textarea).toHaveValue("/review-pr ");
    await expect(textarea).toBeFocused();
    await page.screenshot({ path: join(shotsDir, "05-provider-command.png") });
  });

  test("startup slash drafts wait for the provider command catalog", async ({ page }) => {
    await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
    await host.waitUntilConnected();
    publishCatalog();
    publishControls({ state: { ...controls.state, ready: false, slash: [] } });
    const textarea = page.locator("[data-agent-composer] textarea");
    const run = page.getByRole("button", { name: "Run", exact: true });
    await expect(run).toHaveAttribute("title", /Enter/);
    await textarea.fill("ordinary prompt");
    await expect(run).toBeEnabled();
    await textarea.fill("/compact");
    await expect(page.getByText("Agent commands are loading…", { exact: true })).toBeVisible();
    await expect(run).toBeDisabled();
    await textarea.press("Enter");
    await expect(textarea).toHaveValue("/compact");
    expect(lastAgentPayload("submit")).toBeUndefined();

    publishControls(controls);
    await expect(run).toBeEnabled();
    await expect(page.getByText("Agent commands are loading…", { exact: true })).toBeHidden();
    await textarea.press("Enter");
    expect(await waitForAgentPayload("submit")).toMatchObject({
      prompt: "/compact",
      kind: "providerCommand",
      commandName: "compact",
    });
  });

  test("a no-input provider command submits with ACP command semantics", async ({ page }) => {
    await mountAgent(page);

    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.fill("/compact");
    await page.keyboard.press("Enter");

    expect(await waitForAgentPayload("submit")).toMatchObject({
      prompt: "/compact",
      kind: "providerCommand",
      commandName: "compact",
      attachmentIds: [],
    });
  });

  test("Enter while a prompt is sending is consumed, so acceptance clears the draft", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();

    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.fill("hello");
    await page.keyboard.press("Enter");
    const submit = await waitForAgentPayload("submit");
    await expect(page.getByRole("button", { name: "Run" })).toHaveText("Sending…");
    await page.keyboard.press("Enter");
    await expect(page.locator(".agent-compose-error")).toHaveText(
      "The previous prompt is still sending.",
    );
    await expect(textarea).toHaveValue("hello");

    host.publishSession(agentSession.address, "agent", "submissionState", {
      id: submit.id,
      attachmentIds: [],
      status: "accepted",
      error: "",
    });
    await expect(textarea).toHaveValue("");
    await expect(page.locator(".agent-compose-error")).toHaveCount(0);
  });

  test("a manually typed /clear dispatches the Weavie command instead of an agent prompt", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();

    const before = host.received.length;
    const request = host.waitForSession(
      agentSession.address,
      "request",
      "commands",
      "invoke",
      before,
    );
    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.fill("/clear");
    await page.keyboard.press("Escape");
    await page.getByRole("button", { name: "Run" }).click();

    const invocation = await request;
    expect(invocation.payload).toMatchObject({ id: "weavie.agent.clearConversation" });
    expect(
      host.received
        .slice(before)
        .some((message) => message.feature === "agent" && message.name === "submit"),
    ).toBe(false);
    host.respond(invocation, { ok: true, message: "Started fresh.", error: null });
  });

  test("clicking outside the composer dismisses the slash menu", async ({ page }) => {
    await mountAgent(page);

    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.click();
    await page.keyboard.type("/");
    const menu = page.locator(".agent-slash-menu");
    await expect(menu).toBeVisible();

    // A click inside the composer is still the query's own surface; only leaving it dismisses.
    await textarea.click();
    await expect(menu).toBeVisible();
    await page.getByRole("toolbar").click();
    await expect(menu).toBeHidden();
    await expect(textarea).toHaveValue("/");
  });

  // Pins the composer's turn-progress wiring: the working row (with elapsed time), the Run→Steer submit
  // relabel, the turn-only Interrupt button, and the amber waiting state while an approval is pending.
  test("the working row tracks the turn: working, waiting, back to working, gone", async ({
    page,
  }) => {
    await mountAgent(page);
    const working = page.locator(".agent-working");
    const submit = page.locator("[data-agent-composer] button[type=submit]");
    const interrupt = page.locator("[data-agent-composer] button", { hasText: "Interrupt" });

    // Idle: no row, no Interrupt button, submit reads Run.
    await expect(working).toHaveCount(0);
    await expect(interrupt).toHaveCount(0);
    await expect(submit).toHaveText("Run");

    publishPane(
      paneMessage({
        type: "turn-started",
        turnId: "t1",
        status: "inProgress",
        startedAtMs: Date.now() - 3_000,
      }),
    );
    await expect(working).toBeVisible();
    await expect(working.locator(".agent-working-label")).toHaveText("Working");
    await expect(working.locator(".agent-working-time")).toHaveText(/^\d+s$/);
    await expect(submit).toHaveText("Steer");
    await expect(interrupt).toBeVisible();
    await page.screenshot({ path: join(shotsDir, "06-working-row.png") });

    publishPane(
      paneMessage({
        type: "approval-requested",
        itemId: "a1",
        requestId: "a1",
        status: "pending",
        summary: "Run: dotnet test",
        actions: permissionActions,
      }),
    );
    await expect(working).toHaveClass(/waiting/);
    await expect(working.locator(".agent-working-label")).toHaveText("Waiting on your approval");
    await page.screenshot({ path: join(shotsDir, "07-waiting-row.png") });

    publishPane(paneMessage({ type: "approval-resolved", itemId: "a1", status: "accept" }));
    await expect(working).not.toHaveClass(/waiting/);
    await expect(working.locator(".agent-working-label")).toHaveText("Working");

    publishPane(paneMessage({ type: "turn-completed", turnId: "t1", status: "interrupted" }));
    await expect(working).toHaveCount(0);
    await expect(submit).toHaveText("Run");
    await expect(interrupt).toHaveCount(0);
  });

  // The elapsed clock is anchored to the provider's persisted turn time, so leaving a mid-turn session and
  // coming back keeps it counting real wall-clock instead of restarting near zero.
  test("the working timer keeps counting across a session switch — it never resets", async ({
    page,
  }) => {
    await mountAgent(page);
    const secondSession = mockSession("cx2", "other", "acp");
    host.setSessions([agentSession, secondSession]);
    await expect(page.locator(".session-chip")).toHaveCount(2);
    host.publishSession(secondSession.address, "agent", "controls", controls);
    const working = page.locator(".agent-working");
    const timeText = working.locator(".agent-working-time");
    const readSeconds = async (): Promise<number> => {
      const text = (await timeText.textContent()) ?? "";
      const match = text.match(/(?:(\d+)m\s*)?(\d+)s/);
      return match === null ? -1 : (match[1] ? Number(match[1]) * 60 : 0) + Number(match[2]);
    };

    // Start a turn on the ACP session; let its timer tick past a couple of seconds so a reset would be stark.
    publishPane(
      paneMessage({
        type: "turn-started",
        turnId: "t1",
        status: "inProgress",
        startedAtMs: Date.now() - 3_000,
      }),
    );
    await expect(working).toBeVisible();
    await expect.poll(readSeconds, { timeout: 8_000 }).toBeGreaterThanOrEqual(2);
    const before = await readSeconds();

    // Switch to a different session (no active turn) — the ACP working row leaves with it.
    await page.locator('.session-chip[title^="other —"]').click();
    await expect(working).toHaveCount(0);

    // Sit on the other session for several wall-clock seconds, then return to the still-running ACP turn.
    await page.waitForTimeout(4_000);
    await page.locator('.session-chip[title^="acp —"]').click();
    await expect(working).toBeVisible();

    // The clock reflects total time since the turn began: not less than before (never reset) and grown by
    // roughly the seconds spent away.
    const after = await readSeconds();
    expect(after).toBeGreaterThanOrEqual(before);
    expect(after).toBeGreaterThanOrEqual(before + 2);
    await page.screenshot({ path: join(shotsDir, "11-timer-after-switch.png") });
  });

  // Pins the idle welcome: provider name, catalog-driven key hints, and the teaching placeholder.
  test("the idle pane teaches the keyboard paths", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();

    const empty = page.locator(".agent-empty");
    await expect(empty).toBeVisible();
    await expect(empty.locator(".agent-empty-title")).toHaveText("ACP");
    await expect(empty.locator("kbd")).toHaveText(["Enter", "/", "↑", "Escape"]);
    await expect(page.locator("[data-agent-composer] textarea")).toHaveAttribute(
      "placeholder",
      "Write a prompt — / for commands and skills",
    );
    await expect(page.locator("[data-agent-composer]")).not.toContainText("prompt>");
    await page.screenshot({ path: join(shotsDir, "08-empty-state.png") });
    // An empty transcript has no start to jump to, so Home leaves it following.
    const errors: Error[] = [];
    page.on("pageerror", (error) => errors.push(error));
    await page.locator(".agent-body").focus();
    await page.keyboard.press("Home");
    await expect(page.getByRole("button", { name: "Jump to latest", exact: true })).toHaveCount(0);
    expect(errors).toEqual([]);
  });

  // Pins the informed-approval flow: the card shows the command under review, the buttons wear their
  // chords, and Alt+Y answers the pending request from the keyboard.
  test("an approval card advertises Alt+Y, sends its answer, and resolves in place", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(paneMessage({ type: "turn-started", turnId: "t1", status: "inProgress" }));
    publishPane(
      paneMessage({
        type: "approval-requested",
        itemId: "a1",
        requestId: "a1",
        status: "pending",
        summary: "Wants to run the test suite.",
        text: "dotnet test tests/Weavie.Hosting.Tests",
        actions: [
          ...permissionActions,
          { id: "allow-everything", label: "Allow everything", kind: "allow_always" },
        ],
      }),
    );

    const card = page.locator(".agent-entry-request");
    await expect(card).toContainText("dotnet test tests/Weavie.Hosting.Tests");
    const accept = card.getByRole("button", { name: /Allow once/ });
    await expect(accept.locator(".agent-key-chip")).toHaveText("Alt+Y");
    // A chord answers only the first option of its kind, so a second one must not claim it.
    await expect(
      card.getByRole("button", { name: /Always allow/ }).locator(".agent-key-chip"),
    ).toHaveCount(1);
    await expect(
      card.getByRole("button", { name: /Allow everything/ }).locator(".agent-key-chip"),
    ).toHaveCount(0);
    await page.screenshot({ path: join(shotsDir, "09-approval-card.png") });

    await page.locator("[data-agent-composer] textarea").click();
    await page.keyboard.press("Alt+y");
    const decision = await waitForAgentPayload("permission");
    expect(decision).toMatchObject({ requestId: "a1", optionId: "allow-once" });

    await test.step("resolved approval removes its decision buttons in place", async () => {
      const buttons = card.locator(".agent-approval-actions button");
      await expect(buttons.filter({ hasText: "Allow once" }).first()).toBeVisible();
      publishPane(paneMessage({ type: "approval-resolved", itemId: "a1", status: "allowed" }));
      await expect(card.locator(".agent-entry-status")).toHaveText("allowed");
      await expect(buttons).toHaveCount(0);
    });
  });

  // Regression: a turn boundary must not strip a still-unresolved approval of its hotkeys. The chip and the
  // chord derive from resolution state, not turn state, so the card stays keyboard-answerable while it shows
  // its buttons — even after a turn-completed races in ahead of the answer.
  test("an unresolved approval keeps its hotkeys after the turn reports completed", async ({
    page,
  }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(paneMessage({ type: "turn-started", turnId: "t1", status: "inProgress" }));
    publishPane(
      paneMessage({
        type: "approval-requested",
        itemId: "a1",
        requestId: "a1",
        status: "pending",
        summary: "Wants to run the test suite.",
        text: "dotnet test tests/Weavie.Hosting.Tests",
        actions: permissionActions,
      }),
    );
    publishPane(paneMessage({ type: "turn-completed", turnId: "t1", status: "completed" }));

    const card = page.locator(".agent-entry-request");
    const accept = card.getByRole("button", { name: /Allow once/ });
    await expect(accept.locator(".agent-key-chip")).toHaveText("Alt+Y");

    await page.locator("[data-agent-composer] textarea").click();
    await page.keyboard.press("Alt+y");
    const decision = await waitForAgentPayload("permission");
    expect(decision).toMatchObject({ requestId: "a1", optionId: "allow-once" });
  });

  // Upward scrolling pauses following; scrolling back within three lines resumes it.
  test("scroll direction controls following and jump-to-latest navigation", async ({ page }) => {
    await mountAgent(page);
    for (let i = 0; i < 40; i += 1) {
      publishPane(userMessage(`prompt ${i}\nwith\nseveral\nlines`));
    }

    const body = page.locator(".agent-body");
    const navigation = page.locator(".agent-scroll-nav");
    const latestButton = page.getByRole("button", { name: "Jump to latest", exact: true });
    const distanceFromBottom = (): Promise<number> =>
      body.evaluate((element) => -element.scrollTop);
    await expect(page.locator(".agent-entry").first()).toBeVisible();
    await expect(latestButton).toHaveCount(0);

    const bounds = await body.boundingBox();
    if (bounds === null) {
      throw new Error("agent body has no viewport");
    }
    await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    const lineHeight = await body.evaluate((element) =>
      Number.parseFloat(getComputedStyle(element).lineHeight),
    );
    const expectFollowingLatest = async (): Promise<void> => {
      await expect(latestButton).toHaveCount(0);
      await expect.poll(distanceFromBottom).toBeLessThanOrEqual(Math.ceil(lineHeight * 3));
    };
    await expectFollowingLatest();

    const scrollLinesFromBottom = async (lines: number): Promise<void> => {
      // Following latest can snap back on virtualizer idle; observe the wheel movement before it does.
      const movement = await body.evaluateHandle((element) => {
        let furthest = 0;
        const observe = (): void => {
          furthest = Math.max(furthest, -element.scrollTop);
        };
        element.addEventListener("scroll", observe);
        return {
          distance: () => furthest,
          dispose: () => element.removeEventListener("scroll", observe),
        };
      });
      try {
        const distance = await distanceFromBottom();
        await page.mouse.wheel(0, distance - lineHeight * lines);
        const furthest = (): Promise<number> => movement.evaluate((sample) => sample.distance());
        await expect.poll(furthest).toBeGreaterThan(lineHeight * lines - 2);
        await expect.poll(furthest).toBeLessThan(lineHeight * lines + 2);
      } finally {
        await movement.evaluate((sample) => sample.dispose());
        await movement.dispose();
      }
    };

    await scrollLinesFromBottom(2.5);
    await expect(latestButton).toHaveCount(1);
    await scrollLinesFromBottom(4);
    await expect(latestButton).toHaveCount(1);
    await page.mouse.wheel(0, lineHeight * 1.5);
    await expectFollowingLatest();
    publishPane(userMessage("near-bottom follow check"));
    await expect(page.getByText("near-bottom follow check", { exact: true })).toBeVisible();
    await expectFollowingLatest();

    await scrollLinesFromBottom(4);
    await expect(latestButton).toHaveCount(1);
    await expect(navigation).toHaveCSS("opacity", "0");
    await revealScrollNavigation(page);
    // The navigation paints its buttons and nothing else down the transcript's edge.
    expect(
      await navigation.evaluate((element) =>
        ["::before", "::after"].map((pseudo) => getComputedStyle(element, pseudo).content),
      ),
    ).toEqual(["none", "none"]);
    await page.screenshot({ path: join(shotsDir, "10-scroll-navigation.png") });
    await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    await expect(navigation).toHaveCSS("opacity", "0");
    await revealScrollNavigation(page);

    await latestButton.click();
    await expectFollowingLatest();
    publishPane(userMessage("follow after jump to latest"));
    await expect(page.getByText("follow after jump to latest", { exact: true })).toBeVisible();
    await expectFollowingLatest();
  });

  async function observeHistoryRead(page: Page): Promise<() => Promise<void>> {
    const consumed = Promise.withResolvers<void>();
    await page.exposeFunction("agentHistoryConsumed", consumed.resolve);
    await page.addInitScript(() => {
      const fetch = window.fetch;
      window.fetch = async (...args) => {
        const response = await fetch(...args);
        if (response.url.includes("/weavie-agent-history?") && response.body !== null) {
          response.body.getReader = new Proxy(response.body.getReader, {
            apply(getReader, body, args) {
              const reader: ReadableStreamDefaultReader<Uint8Array> = Reflect.apply(
                getReader,
                body,
                args,
              );
              const release = reader.releaseLock.bind(reader);
              reader.releaseLock = () => {
                release();
                // readJsonStream releases its reader after loadHistory applies the final batch.
                void (
                  window as unknown as { agentHistoryConsumed: () => Promise<void> }
                ).agentHistoryConsumed();
              };
              return reader;
            },
          });
        }
        return response;
      };
    });
    return () => consumed.promise;
  }

  for (const delayed of ["history", "pane", "viewport"] as const) {
    test(`a streaming response rests at its start with delayed ${delayed}`, async ({ page }) => {
      // The first viewport measurement may arrive after the live reply has already been measured.
      if (delayed === "viewport") {
        await page.addInitScript(() => {
          const Observer = window.ResizeObserver;
          let replyMeasured = false;
          let pending: (() => void) | undefined;
          window.ResizeObserver = class extends Observer {
            private viewport = false;
            constructor(callback: ResizeObserverCallback) {
              super((entries, observer) => {
                if (this.viewport && !replyMeasured) {
                  pending = () => callback(entries, observer);
                  return;
                }
                callback(entries, observer);
                if (
                  entries.some(
                    ({ target }) =>
                      target.matches(".agent-virtual-row") &&
                      target.textContent?.includes("Streamed 8."),
                  )
                ) {
                  replyMeasured = true;
                  pending?.();
                  pending = undefined;
                }
              });
            }
            observe(target: Element, options: ResizeObserverOptions): void {
              this.viewport = target.matches(".agent-body") && options?.box !== "border-box";
              super.observe(target, options);
            }
          };
        });
      }
      const historyRead = await observeHistoryRead(page);
      const gate = Promise.withResolvers<void>();
      await page.route(
        delayed === "pane" ? "**/assets/AgentPaneBody-*.js" : "**/weavie-agent-history?**",
        async (route) => {
          await gate.promise;
          await route.continue();
        },
      );
      try {
        await mountAgent(page);
        publishCatalog();
        if (delayed === "pane") await historyRead();
        const answer = page.locator(".agent-virtual-row", { hasText: "Streamed 1." });
        await withHeldAnimationFrames(page, async (releaseFrames) => {
          const turn = { threadId: "thread-stream", turnId: "turn-stream" };
          publishPane(paneMessage({ ...turn, type: "turn-started", status: "inProgress" }));
          publishPane(
            paneMessage({
              ...turn,
              type: "user-message",
              itemId: "prompt-stream",
              text: "Stream it",
            }),
          );
          for (let index = 1; index <= 60; index++) {
            publishPane(
              paneMessage({
                ...turn,
                type: "agent-message-delta",
                itemId: "answer-stream",
                itemType: "agentMessage",
                text: `${index === 1 ? "" : "\n\n"}Streamed ${index}.`,
              }),
            );
            if (index === 8) {
              // The shared agent lane delivers this receipt after queuing the transcript flush.
              publishControls(fastOnControls);
              await expect(
                page.getByRole("button", { name: "Fast On", exact: true }),
              ).toBeVisible();
              if (delayed === "pane") {
                gate.resolve();
                await expect(page.locator(".agent-body")).toBeVisible();
              }
              await releaseFrames();
            }
            if (index >= 8) await expect(answer).toContainText(`Streamed ${index}.`);
          }
        });
        gate.resolve();
        await historyRead();
        await expect
          .poll(async () => Math.abs(await fromReplyStart(answer)))
          .toBeLessThanOrEqual(1);
        await expect(page.getByRole("button", { name: "Jump to latest", exact: true })).toHaveCount(
          1,
        );
      } finally {
        gate.resolve();
      }
    });
  }

  test("a reopened transcript ending in a long response opens at the bottom", async ({ page }) => {
    const text = Array.from({ length: 60 }, (_, index) => `Stored ${index + 1}.`).join("\n\n");
    host.setAgentHistory(agentSession.address, {
      generation: 1,
      messages: [
        paneMessage({ type: "user-message", turnId: "turn-stored", itemId: "p", text: "Old" }),
        paneMessage({
          type: "item-completed",
          turnId: "turn-stored",
          itemId: "answer-stored",
          itemType: "agentMessage",
          status: "completed",
          text,
        }),
      ],
      batchSize: 100,
    });
    await mountAgent(page);
    await expect(page.getByText("Stored 60.", { exact: true })).toBeVisible();
    await waitForBottom(page, page.locator(".agent-body"));
  });

  test("a request after a pinned long response brings the request into view", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    const turn = { threadId: "thread-pin", turnId: "turn-pin" };
    publishPane(paneMessage({ ...turn, type: "turn-started", status: "inProgress" }));
    publishPane(
      paneMessage({ ...turn, type: "user-message", itemId: "prompt-pin", text: "Plan it" }),
    );
    publishPane(
      paneMessage({
        ...turn,
        type: "item-completed",
        itemId: "plan-pin",
        itemType: "agentMessage",
        status: "completed",
        text: Array.from({ length: 60 }, (_, index) => `Step ${index + 1}.`).join("\n\n"),
      }),
    );
    const body = page.locator(".agent-body");
    const planRow = page.locator(".agent-virtual-row", { hasText: "Step 60." });
    await expect.poll(async () => Math.abs(await fromReplyStart(planRow))).toBeLessThanOrEqual(1);

    publishPane(
      paneMessage({
        ...turn,
        type: "approval-requested",
        itemId: "approval-pin",
        requestId: "approval-pin",
        status: "pending",
        summary: "Wants to run the test suite.",
        actions: permissionActions,
      }),
    );
    await waitForBottom(page, body);
    await expect(page.locator(".agent-entry-request")).toBeInViewport();
  });

  // The turn start and the scroll position can settle a sub-pixel apart even when aligned, so
  // AgentPaneScroll's updateTurnStartAbove allows 1px before calling the turn start above the fold.
  test("an overlong turn offers reciprocal turn navigation", async ({ page }) => {
    await mountAgent(page);
    publishCatalog();
    publishPane(
      userMessage(
        Array.from({ length: 40 }, (_, index) => `Earlier line ${index + 1}.`).join("\n"),
      ),
    );
    const turn = { threadId: "thread-long", turnId: "turn-long" };
    publishPane(
      paneMessage({
        ...turn,
        type: "user-message",
        itemId: "prompt-long",
        text: "Explain the long result",
      }),
    );
    publishPane(paneMessage({ ...turn, type: "turn-started", status: "inProgress" }));
    publishPane(
      paneMessage({
        ...turn,
        type: "item-completed",
        itemId: "opening-update",
        itemType: "agentMessage",
        status: "completed",
        text: "Opening update before the final response.",
      }),
    );
    const longResponse = Array.from({ length: 80 }, (_, index) => `Paragraph ${index + 1}.`).join(
      "\n\n",
    );
    publishPane(
      paneMessage({
        ...turn,
        type: "agent-message-delta",
        itemId: "answer-long",
        itemType: "agentMessage",
        text: longResponse,
      }),
    );

    const body = page.locator(".agent-body");
    const navigation = page.locator(".agent-scroll-nav");
    const turnButton = page.getByRole("button", { name: "Jump to turn", exact: true });
    const latestButton = page.getByRole("button", { name: "Jump to latest", exact: true });
    const agentTurnStart = page.locator("[data-agent-turn-output-start]");
    const prompt = page.locator(".agent-entry.agent-tone-user", {
      hasText: "Explain the long result",
    });

    const answerRow = page.locator(".agent-virtual-row", { hasText: "Paragraph 80." });
    await expect(agentTurnStart).toContainText("Opening update before the final response.");
    await expect.poll(async () => Math.abs(await fromReplyStart(answerRow))).toBeLessThanOrEqual(1);
    await expect(agentTurnStart).toBeInViewport();
    await expect(turnButton).toHaveCount(0);
    await expect(latestButton).toHaveCount(1);

    await page.locator("[data-agent-composer] textarea").focus();
    await page.keyboard.press("Alt+ArrowDown");
    await waitForBottom(page, body);
    await page.keyboard.press("Alt+ArrowUp");
    await waitForBottom(page, body);
    await expect(latestButton).toHaveCount(0);

    const continuation = "Followed output while the turn remains active.";
    const completedResponse = `${longResponse}\n\n${continuation}`;
    publishPane(
      paneMessage({
        ...turn,
        type: "agent-message-delta",
        itemId: "answer-long",
        itemType: "agentMessage",
        text: `\n\n${continuation}`,
      }),
    );
    await expect(page.getByText(continuation, { exact: true })).toBeVisible();
    await waitForBottom(page, body);
    await page.evaluate(() =>
      document.documentElement.style.setProperty("--terminal-font-size", "20px"),
    );
    await waitForBottom(page, body);

    publishPane(
      paneMessage({
        ...turn,
        type: "item-completed",
        itemId: "answer-long",
        itemType: "agentMessage",
        status: "completed",
        text: completedResponse,
      }),
    );
    await expect(turnButton).toHaveCount(0);
    publishPane(paneMessage({ ...turn, type: "turn-completed", status: "completed" }));

    await expect(turnButton).toHaveCount(1);
    await expect(turnButton).toHaveAttribute(
      "title",
      "Jump to the start of this agent turn (Alt+Up)",
    );
    await waitForBottom(page, body);
    await expect
      .poll(() =>
        body.evaluate((element) => {
          const wrap = element.parentElement;
          const navigation = element.parentElement?.querySelector<HTMLElement>(
            ".agent-scroll-nav-button",
          );
          if (wrap === null || navigation === null) {
            return { bodyFillsWrap: false, clearsScrollbar: false };
          }
          const bodyBounds = element.getBoundingClientRect();
          const wrapBounds = wrap.getBoundingClientRect();
          return {
            bodyFillsWrap:
              Math.abs(bodyBounds.width - wrapBounds.width) < 1 &&
              Math.abs(bodyBounds.right - wrapBounds.right) < 1,
            clearsScrollbar: bodyBounds.right - navigation.getBoundingClientRect().right >= 15.5,
          };
        }),
      )
      .toEqual({ bodyFillsWrap: true, clearsScrollbar: true });
    await expect(navigation).toHaveCSS("opacity", "0");
    await revealScrollNavigation(page);
    await expect
      .poll(() => scrollNavigationIconVerticalOffset(page, "Jump to turn"))
      .toBeLessThan(0.5);

    await turnButton.click();
    await expect
      .poll(async () => Math.abs(await fromReplyStart(agentTurnStart)))
      .toBeLessThanOrEqual(1);
    await expect(prompt).toBeInViewport();
    await expect(turnButton).toHaveCount(0);
    await expect(latestButton).toHaveAttribute(
      "title",
      "Scroll to the latest activity and follow it (Alt+Down)",
    );
    const bounds = await body.boundingBox();
    if (bounds === null) {
      throw new Error("agent body has no viewport");
    }
    await page.mouse.move(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2);
    await expect(navigation).toHaveCSS("opacity", "0");
    await latestButton.focus();
    await expect(navigation).toHaveCSS("opacity", "1");
    await expect
      .poll(() => scrollNavigationIconVerticalOffset(page, "Jump to latest"))
      .toBeLessThan(0.5);

    await body.evaluate((element) => {
      element.scrollTop += element.clientHeight;
    });
    await expect(turnButton).toHaveCount(1);
    await expect(latestButton).toHaveCount(1);

    await page.keyboard.press("Alt+ArrowDown");
    await waitForBottom(page, body);
    await expect(turnButton).toHaveCount(1);

    await page.keyboard.press("Alt+ArrowUp");
    await expect(latestButton).toHaveCount(1);
    await page.locator("[data-agent-composer] textarea").focus();
    await expect(navigation).toHaveCSS("opacity", "0");
    await body.dispatchEvent("pointerdown", { pointerType: "touch" });
    await expect(navigation).toHaveCSS("opacity", "1");
    await expect(latestButton).toHaveCSS("width", "40px");
    const freshSession = mockSession("cx-scroll-reset", "fresh", "acp");
    host.setSessions([agentSession, freshSession]);
    host.publishSession(freshSession.address, "agent", "controls", controls);
    await page.locator('.session-chip[title^="fresh —"]').click();
    await expect(page.locator(".agent-empty")).toBeVisible();
    await expect(latestButton).toHaveCount(0);
    await expect(turnButton).toHaveCount(0);
    await waitForBottom(page, body);
  });

  test("Up/Down recall previously submitted prompts", async ({ page }) => {
    await mountAgent(page);
    publishPane(userMessage("first prompt"));
    publishPane(userMessage("second prompt"));

    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.click();
    await page.keyboard.type("a fresh draft");

    await page.keyboard.press("ArrowUp");
    await expect(textarea).toHaveValue("second prompt");
    await page.keyboard.press("ArrowUp");
    await expect(textarea).toHaveValue("first prompt");
    await page.screenshot({ path: join(shotsDir, "04-history-recall.png") });
    await page.keyboard.press("ArrowDown");
    await expect(textarea).toHaveValue("second prompt");
    await page.keyboard.press("ArrowDown");
    await expect(textarea).toHaveValue("a fresh draft");
  });

  test("Up moves through soft-wrapped draft lines before recalling history", async ({ page }) => {
    await mountAgent(page);
    publishPane(userMessage("previous prompt"));

    const textarea = page.locator("[data-agent-composer] textarea");
    const draft = "one two three four five six seven eight";
    await textarea.evaluate((element) => {
      element.style.width = "120px";
    });
    await textarea.fill(draft);
    await textarea.evaluate((element) => {
      element.setSelectionRange(element.value.length, element.value.length);
    });

    let previousCaret = draft.length;
    let movedWithinDraft = false;
    for (;;) {
      await page.keyboard.press("ArrowUp");
      const value = await textarea.inputValue();
      if (value !== draft) {
        expect(value).toBe("previous prompt");
        break;
      }

      const caret = await textarea.evaluate((element) => element.selectionStart);
      expect(caret).toBeLessThan(previousCaret);
      previousCaret = caret;
      movedWithinDraft = true;
    }
    expect(movedWithinDraft).toBe(true);
  });

  test("Down moves through a soft-wrapped recalled prompt before restoring the draft", async ({
    page,
  }) => {
    await mountAgent(page);
    const prompt = "one two three four five six seven eight";
    publishPane(userMessage(prompt));

    const textarea = page.locator("[data-agent-composer] textarea");
    await textarea.evaluate((element) => {
      element.style.width = "120px";
    });
    await textarea.fill("live draft");
    const releaseAnimationFrames = await page.evaluateHandle(() => {
      const requestAnimationFrame = window.requestAnimationFrame;
      const cancelAnimationFrame = window.cancelAnimationFrame;
      const frames = new Map<number, FrameRequestCallback>();
      let nextFrame = 0;
      window.requestAnimationFrame = (callback) => {
        const frame = ++nextFrame;
        frames.set(frame, callback);
        return frame;
      };
      window.cancelAnimationFrame = (frame) => frames.delete(frame);
      return () => {
        window.requestAnimationFrame = requestAnimationFrame;
        window.cancelAnimationFrame = cancelAnimationFrame;
        for (const callback of frames.values()) {
          callback(performance.now());
        }
      };
    });
    await page.keyboard.press("ArrowUp");
    await expect(textarea).toHaveValue(prompt);
    await expect
      .poll(() => textarea.evaluate((element) => element.selectionStart))
      .toBe(prompt.length);

    await page.keyboard.press("ArrowUp");
    await expect(textarea).toHaveValue(prompt);
    let previousCaret = await textarea.evaluate((element) => element.selectionStart);
    expect(previousCaret).toBeLessThan(prompt.length);
    await releaseAnimationFrames.evaluate((release) => release());
    await releaseAnimationFrames.dispose();
    await expect
      .poll(() => textarea.evaluate((element) => element.selectionStart))
      .toBe(previousCaret);

    for (;;) {
      await page.keyboard.press("ArrowDown");
      const value = await textarea.inputValue();
      if (value !== prompt) {
        expect(value).toBe("live draft");
        break;
      }

      const caret = await textarea.evaluate((element) => element.selectionStart);
      expect(caret).toBeGreaterThan(previousCaret);
      previousCaret = caret;
    }
  });
});
