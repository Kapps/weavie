import { existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { expect, type Page } from "@playwright/test";
import { CommandIds } from "../src/commands/types";
import { test } from "./harness/network-fixtures";
import { MockHost, mockSession, NEW_SESSION_COMMAND } from "./mock-host";

const distDir = join(dirname(fileURLToPath(import.meta.url)), "..", "dist");
const DRAFT =
  "the WebM video in the review pane fails to load whenever the diff is reopened twice in a row";
const CATALOG = {
  workflows: [
    { id: "broken", description: "", error: "run needs exactly one of prompt or skill", roles: [] },
    { id: "basic-task", description: "A small, well-understood change.", error: null, roles: [] },
    {
      id: "spec-driven",
      description: "Requirements, design, and a task list.",
      error: null,
      roles: [
        { role: "planner", problem: null },
        { role: "builder", problem: 'The saved model "nova" is no longer offered.' },
      ],
    },
  ],
  default: null,
  defaultProblem: null,
  automaticSuggestions: true,
};

const option = (id: string, label: string, description: string | null) => ({
  id,
  label,
  description,
  group: null,
});

/** The agent's pickers for a role: Astra offers an effort, Sol nothing more. */
function roleControls(model: string) {
  const models = [
    option("astra", "Astra", "Frontier intelligence."),
    option("sol", "Sol", "Workhorse."),
  ];
  const axis = (
    id: string,
    label: string,
    category: string,
    valueLabel: string,
    value: string,
  ) => ({
    id,
    label,
    description: null,
    category,
    kind: "select",
    value,
    valueLabel,
  });
  return {
    axes: [
      {
        ...axis(
          "model",
          "Model",
          "model",
          models.find((m) => m.id === model)?.label ?? "Choose a model",
          model,
        ),
        options: models,
      },
      ...(model === "astra"
        ? [
            {
              ...axis("reasoning", "Effort", "thought_level", "Medium", ""),
              options: [
                option("", "Default (Medium)", null),
                option("low", "Low", null),
                option("high", "High", null),
              ],
            },
          ]
        : []),
    ],
    error: null,
  };
}

test.beforeAll(() => {
  if (!existsSync(join(distDir, "index.html"))) {
    throw new Error(
      `built app not found at ${distDir}; run \`pnpm run build\` before the e2e tests`,
    );
  }
});

async function openSessions(page: Page, host: MockHost, catalog: typeof CATALOG): Promise<void> {
  host.setSessions([mockSession("main", "main", "acp")]);
  host.onHost("request", "git", "branches", (request) => host.respond(request, ["main"]));
  host.onHost("request", "sessionCreation", "workflows", (request) =>
    host.respond(request, catalog),
  );
  await page.goto(host.pageUrl(), { waitUntil: "domcontentloaded" });
  await host.waitUntilConnected();
  host.publishHost("commands", "catalog", { commands: [NEW_SESSION_COMMAND], keybindings: [] });
}

test("the composer suggests a workflow once, lets the keyboard change it, and starts the session in it", async ({
  page,
}) => {
  const host = await MockHost.start({ distDir });
  try {
    host.onHost("request", "sessionCreation", "previewBranch", (request) =>
      host.respond(request, { branch: "bug/webm-reload", error: null, needsMoreDetail: false }),
    );
    await page.setViewportSize({ width: 1200, height: 800 });
    const catalog = { ...CATALOG, automaticSuggestions: false };
    await openSessions(page, host, catalog);
    await page.locator(".session-rail-add").click();
    const modal = page.getByRole("dialog", { name: "Sessions" });
    const inbox = page.locator(".session-inbox");
    const workflow = inbox.getByRole("button", { name: /^Workflow / });
    await expect(workflow).toHaveText("No workflow");
    await expect(workflow).toBeEnabled();

    // Opting in with the composer open samples the existing draft.
    const suggestion = host.waitForHost("request", "sessionCreation", "suggestWorkflow");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill(DRAFT);
    catalog.automaticSuggestions = true;
    host.publishHost("sessionCreation", "workflowCatalogChanged", {});
    const asked = await suggestion;
    expect(asked.payload).toEqual({
      sourceId: null,
      repo: "/workspace",
      providerId: expect.any(String),
      prompt: DRAFT,
      userInitiated: false,
    });
    await expect(workflow).toContainText("Suggesting…");
    host.respond(asked, { applies: true, workflow: "basic-task", error: null });
    await expect(workflow).toHaveText("basic-task");

    // Reached by Tab from the branch row; the menu takes the keys while it is open, the dialog after.
    await inbox.getByRole("button", { name: "Suggest a branch name again" }).focus();
    await page.keyboard.press("Tab");
    await expect(workflow).toBeFocused();
    await page.keyboard.press("ArrowDown");
    const menu = page.getByRole("listbox", { name: "Workflow" });
    await expect(menu.getByRole("option")).toHaveText([
      /^No workflow.*ask it to create a workflow around it\.$/,
      /^basic-task.*A small, well-understood change\.$/,
      /^spec-driven/,
      /^broken.*run needs exactly one of prompt or skill$/,
    ]);
    await expect(menu.locator(".control-menu-option-group")).toHaveText("Unavailable");
    await expect(menu.getByRole("option", { name: /basic-task/ })).toHaveAttribute(
      "aria-selected",
      "true",
    );
    const broken = menu.getByRole("option", { name: /broken/ });
    await expect(broken).toHaveAttribute("aria-disabled", "true");
    await page.keyboard.press("Escape");
    await expect(menu).toBeHidden();
    await expect(modal).toBeVisible();

    // An unavailable workflow can't be picked; the one above it can.
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("Enter");
    await expect(menu).toBeVisible();
    // The agent reports a role's pickers: its models, then what the chosen model offers.
    const models = host.waitForHost("request", "sessionCreation", "roleControls");
    const roleSuggestion = host.waitForHost("request", "sessionCreation", "suggestRole");
    await page.keyboard.press("ArrowUp");
    await page.keyboard.press("Enter");
    await expect(menu).toBeHidden();
    await expect(workflow).toHaveText("spec-driven");
    await expect(workflow).toBeFocused();
    expect(host.received.filter((message) => message.name === "suggestWorkflow")).toHaveLength(1);

    // The roles spec-driven still needs sit under their own heading, and Start waits for each one's model.
    await expect(inbox.getByText("Roles for spec-driven")).toBeVisible();
    const planner = inbox.getByRole("group", { name: "planner role" });
    const builder = inbox.getByRole("group", { name: "builder role" });
    const start = inbox.getByRole("button", { name: "Start", exact: true });
    await expect(start).toBeDisabled();
    host.onHost("request", "sessionCreation", "roleControls", (request) => {
      const { model } = request.payload as { model: string };
      host.respond(request, roleControls(model));
    });
    host.respond(await models, roleControls(""));
    await expect(builder.getByRole("button")).toHaveText(["ModelChoose a model"]);
    await expect(
      inbox.getByText(
        /Start saves these for all your .+ sessions\. Ask your agent to change them later\./,
      ),
    ).toBeVisible();

    // Only the role with nothing saved is suggested; the gone model is the user's to replace.
    const askedRole = await roleSuggestion;
    expect(askedRole.payload).toMatchObject({ workflow: "spec-driven", role: "planner" });
    await expect(inbox.getByText("Suggesting…")).toBeVisible();
    host.respond(askedRole, { applies: true, model: "astra", error: null });
    await expect(planner.getByRole("button")).toHaveText(["ModelAstra", "EffortMedium"]);
    await expect(inbox.getByText('The saved model "nova" is no longer offered.')).toBeVisible();
    await expect(start).toBeDisabled();

    // The effort and model pickers are the agent's own, and what is picked is what a start saves.
    await planner.getByRole("button", { name: /Effort/ }).click();
    await page
      .getByRole("listbox", { name: "Effort" })
      .getByRole("option", { name: "High" })
      .click();
    await expect(planner.getByRole("button", { name: /Effort/ })).toHaveText("EffortHigh");
    // One menu at a time: opening another role's picker closes this one's, and a keyboard pick keeps the focus.
    const builderModel = builder.getByRole("button", { name: /Model/ });
    await builderModel.click();
    await planner.getByRole("button", { name: /Model/ }).click({ force: true });
    await expect(page.getByRole("listbox", { name: "Model" })).toHaveCount(1);
    await page.keyboard.press("Escape");
    await builderModel.focus();
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("ArrowDown");
    await page.keyboard.press("Enter");
    await expect(builder.getByRole("button")).toHaveText(["ModelSol"]);
    await expect(builderModel).toBeFocused();
    await expect(planner.getByRole("button")).toHaveText(["ModelAstra", "EffortHigh"]);
    await expect(start).toBeEnabled();
    expect(host.received.filter((message) => message.name === "suggestRole")).toHaveLength(1);

    const invocation = host.waitForHost("request", "sessions", "invoke");
    await start.click();
    expect((await invocation).payload).toMatchObject({
      id: CommandIds.newSession,
      args: {
        branch: "bug/webm-reload",
        base: "main",
        existing: false,
        prompt: DRAFT,
        attachments: [],
        workflow: "spec-driven",
        roles: {
          planner: { model: "astra", options: { reasoning: "high" } },
          builder: { model: "sol", options: {} },
        },
      },
    });
  } finally {
    await host.close();
  }
});

test("a start that picks a workflow whose roles need a model is refused and shows the roles", async ({
  page,
}) => {
  const host = await MockHost.start({ distDir });
  try {
    host.onHost("request", "sessionCreation", "previewBranch", (request) =>
      host.respond(request, { branch: "feature/picker", error: null, needsMoreDetail: false }),
    );
    await page.setViewportSize({ width: 1200, height: 800 });
    await openSessions(page, host, CATALOG);
    await page.locator(".session-rail-add").click();
    const inbox = page.locator(".session-inbox");
    const workflow = inbox.getByRole("button", { name: /^Workflow / });
    await expect(workflow).toBeEnabled();

    // Start judges a prompt submitted before the typing timer fires.
    const suggestion = host.waitForHost("request", "sessionCreation", "suggestWorkflow");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill("add a picker");
    await inbox.getByRole("button", { name: "Start", exact: true }).click();
    const asked = await suggestion;
    expect(asked.payload).toMatchObject({ prompt: "add a picker", userInitiated: false });
    host.respond(asked, { applies: true, workflow: "spec-driven", error: null });

    await expect(inbox.getByText("Roles for spec-driven")).toBeVisible();
    await expect(inbox.getByRole("button", { name: "Start", exact: true })).toBeDisabled();
    expect(host.received.filter((message) => message.name === "invoke")).toHaveLength(0);
  } finally {
    await host.close();
  }
});

test("a provider with roles offers them, reads as the session will, and starts on the one picked", async ({
  page,
}) => {
  const host = await MockHost.start({ distDir });
  try {
    host.onHost("request", "sessionCreation", "previewBranch", (request) =>
      host.respond(request, { branch: "bug/webm-reload", error: null, needsMoreDetail: false }),
    );
    host.onHost("request", "sessionCreation", "roles", (request) =>
      host.respond(request, {
        roles: [
          { name: "builder", model: "Opus 5.5", summary: "Opus 5.5 · Xhigh", unavailable: null },
          { name: "cheap", model: "Haiku 5.5", summary: "Haiku 5.5", unavailable: null },
          {
            name: "reviewer",
            model: "gpt-6.2-astra",
            summary: "gpt-6.2-astra",
            unavailable: "Runs on Codex",
          },
        ],
        default: "builder",
      }),
    );
    await page.setViewportSize({ width: 1200, height: 800 });
    await openSessions(page, host, { ...CATALOG, automaticSuggestions: false });
    await page.locator(".session-rail-add").click();
    const inbox = page.locator(".session-inbox");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill(DRAFT);

    // Untouched it reads the default role, model first, as the session's status line will.
    const role = inbox.getByRole("button", { name: /^Model and role / });
    await expect(role).toHaveText("Opus 5.5 (builder)");
    await role.click();
    const menu = page.getByRole("listbox", { name: "Model and role" });
    await expect(menu.getByRole("option")).toHaveText([
      "builderOpus 5.5 · Xhigh",
      "cheapHaiku 5.5",
      "reviewergpt-6.2-astraRuns on Codex",
    ]);
    await expect(menu.getByRole("option", { name: /builder/ })).toHaveAttribute(
      "aria-selected",
      "true",
    );
    await expect(menu.getByRole("option", { name: /reviewer/ })).toHaveAttribute(
      "aria-disabled",
      "true",
    );
    await menu.getByRole("option", { name: /cheap/ }).click();
    await expect(role).toHaveText("Haiku 5.5 (cheap)");

    const start = inbox.getByRole("button", { name: "Start", exact: true });
    await expect(start).toBeEnabled();
    const invocation = host.waitForHost("request", "sessions", "invoke");
    await start.click();
    expect((await invocation).payload).toMatchObject({
      id: CommandIds.newSession,
      args: { branch: "bug/webm-reload", prompt: DRAFT, role: "cheap" },
    });
  } finally {
    await host.close();
  }
});
