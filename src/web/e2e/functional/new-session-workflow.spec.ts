import { readdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession } from "../harness/acp-session";
import { expect, test } from "../harness/fixtures";
import { PNG_B64, pastePng } from "../harness/pasted-image";
import {
  offerTinyWorkflow,
  reviewerAcp,
  workflowReceipt,
  workflowTool,
} from "../harness/workflows";

// The new-session composer picks a workflow: suggested from the prompt by the decision provider, the user's
// to change, and started with the prompt and its images. See docs/specs/new-session-workflow-picker/design.md.

const DRAFT =
  "the WebM video in the review pane fails to load whenever the diff is reopened twice in a row";
test.use({ inference: "workflow", automaticInference: true });

// The role-free workflow, with the decision's answer over it and the built-ins.
const offerTiny = async (workspace: string, useWorkflow: number): Promise<void> => {
  await offerTinyWorkflow(workspace);
  await writeFile(
    join(workspace, "inference-distributions.json"),
    JSON.stringify([
      { use_workflow: useWorkflow, no_workflow: 1 - useWorkflow, incomplete: 0 },
      { "basic-task": 0.34, "spec-driven": 0.29, tiny: 0.37 },
    ]),
  );
};

test("the composer suggests a workflow during typing and starts it with the complete prompt and image", async ({
  page,
  weavie,
}) => {
  await offerTiny(weavie.workspace, 0.72);
  await page.locator(".session-rail-add").click();
  const inbox = page.locator(".session-inbox");
  await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("fake-acp");
  const workflow = inbox.getByRole("button", { name: /^Workflow / });
  await expect(workflow).toHaveText("No workflow");

  const prompt = inbox.getByRole("textbox", { name: "Prompt for a new session" });
  await pastePng(prompt, PNG_B64);
  await prompt.pressSequentially(DRAFT, { delay: 55 });
  await expect(workflow).toHaveText("tiny");
  await expect(inbox.getByRole("textbox", { name: "Branch for the new session" })).toHaveValue(
    "fix/mobile-branch-inference",
  );
  const asked = await workflowReceipt(weavie.workspace);
  expect(asked.evidence.prompt.length).toBeGreaterThan(0);
  expect(asked.evidence.prompt.length).toBeLessThan(DRAFT.length);
  expect(DRAFT.startsWith(asked.evidence.prompt)).toBe(true);
  expect(asked.choices.map((choice: { label: string }) => choice.label)).toEqual([
    "basic-task",
    "spec-driven",
    "tiny",
  ]);

  await inbox.getByRole("button", { name: "Start", exact: true }).click();
  await expect(inbox).toBeHidden();
  const surface = page.locator('[data-surface="structured-agent"]');
  await expect(surface.locator(".pane-head .pane-run")).toHaveText("implement");
  // The run shows the prompt it was started with; its stage's own turn is never shown as a prompt.
  const prompts = surface.locator(".agent-entry-message.agent-tone-user");
  await expect(prompts.filter({ hasText: DRAFT })).toHaveCount(1);
  await expect(prompts.filter({ hasText: "Implement the task below." })).toHaveCount(0);
  expect(await workflowReceipt(weavie.workspace)).toEqual(asked);
  await expect(surface.getByRole("img", { name: "Attached image" })).toHaveCount(1);

  // The image belongs to the run: it sits in the run's documents folder, outside the worktree.
  const documents = join(weavie.home, ".weavie", "workspaces");
  const saved = (await readdir(documents, { recursive: true })).filter((path) =>
    /workflow-documents\/r-[a-f0-9]+\/prompt\/r-[a-f0-9]+\/image-1\.png$/.test(
      path.replaceAll("\\", "/"),
    ),
  );
  expect(saved).toHaveLength(1);
});

test("a short prompt started at once runs the workflow the start itself asks for", async ({
  page,
  weavie,
}) => {
  await offerTiny(weavie.workspace, 0.72);
  await page.locator(".session-rail-add").click();
  const inbox = page.locator(".session-inbox");
  await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("fake-acp");
  const prompt = inbox.getByRole("textbox", { name: "Prompt for a new session" });
  await prompt.fill("fix the header typo");
  await inbox.getByRole("button", { name: "Start", exact: true }).click();

  await expect(inbox).toBeHidden();
  await expect(page.locator('[data-surface="structured-agent"] .pane-head .pane-run')).toHaveText(
    "implement",
  );
  expect((await workflowReceipt(weavie.workspace)).evidence).toEqual({
    prompt: "fix the header typo",
  });
});

test("a default an agent sets from its own session is the one the composer preselects", async ({
  page,
}) => {
  const surface = await createAcpSession(page, "sets-default");
  await workflowTool(surface, "setSetting", { key: "workflow.default", value: "basic-task" });

  await page.locator(".session-rail-add").click();
  const workflow = page.locator(".session-inbox").getByRole("button", { name: /^Workflow / });
  await expect(workflow).toHaveText("basic-task");
});

test.describe("workflow roles", () => {
  test.use({ workspaceSeed: reviewerAcp });

  test("the composer asks for each role a workflow needs, suggests a model, and saves it at Start", async ({
    page,
    weavie,
  }) => {
    await writeFile(
      join(weavie.workspace, "inference-answer.json"),
      JSON.stringify({ alpha: 0.05, beta: 0.95 }),
    );
    await page.locator(".session-rail-add").click();
    const inbox = page.locator(".session-inbox");
    const provider = inbox.getByRole("combobox", { name: "Agent provider" });
    await provider.selectOption("fake-acp");
    await inbox.getByRole("textbox", { name: "Prompt for a new session" }).fill("add a picker");
    await inbox.getByRole("textbox", { name: "Branch for the new session" }).fill("roles");
    await inbox.getByRole("button", { name: /^Workflow / }).click();
    await page
      .getByRole("listbox", { name: "Workflow" })
      .getByRole("option", { name: /^spec-driven/ })
      .click();

    // Each role's pickers are the agent's own: the suggested model, then the Fast mode that model offers.
    await expect(inbox.getByRole("button", { name: "Expand Roles" })).toBeVisible();
    const planner = inbox.getByRole("group", { name: "planner role" });
    const builder = inbox.getByRole("group", { name: "builder role" });
    const reviewer = inbox.getByRole("group", { name: "reviewer role" });
    await expect(planner.getByRole("button")).toHaveText([
      "AgentFake ACP",
      "ModelBeta",
      "Fast modeOff",
    ]);
    await expect(builder.getByRole("button")).toHaveText([
      "AgentFake ACP",
      "ModelBeta",
      "Fast modeOff",
    ]);
    await expect(reviewer.getByRole("button")).toHaveText([
      "AgentFake ACP",
      "ModelBeta",
      "Fast modeOff",
    ]);

    // Only the reviewer's stages start a conversation of their own, so only it can be another provider's agent.
    await expect(builder.getByRole("button", { name: /Agent/ })).toHaveAttribute(
      "title",
      /only a stage with context fresh can run on another provider\.$/,
    );
    await reviewer.getByRole("button", { name: /Agent/ }).click();
    await page
      .getByRole("listbox", { name: "Agent" })
      .getByRole("option", { name: "Reviewer ACP" })
      .click();
    await expect(reviewer.getByRole("button")).toHaveText([
      "AgentReviewer ACP",
      "ModelChoose a model",
    ]);
    await reviewer.getByRole("button", { name: /Model/ }).click();
    await page
      .getByRole("listbox", { name: "Model" })
      .getByRole("option", { name: /Alpha/ })
      .click();
    await expect(reviewer.getByRole("button", { name: /Model/ })).toHaveText("ModelAlpha");
    await planner.getByRole("button", { name: /Fast mode/ }).click();
    await page
      .getByRole("listbox", { name: "Fast mode" })
      .getByRole("option", { name: "On" })
      .click();
    await expect(planner.getByRole("button", { name: /Fast mode/ })).toHaveText("Fast modeOn");
    await inbox.getByRole("button", { name: "Start", exact: true }).click();
    await expect(inbox).toBeHidden();
    const surface = page.locator('[data-surface="structured-agent"]');
    await expect(surface.locator(".pane-head .pane-run")).toHaveText("interview");
    await expect(surface.getByRole("button", { name: "Model Beta" })).toBeVisible();
    await expect(
      surface
        .locator(".agent-entry-notice")
        .filter({ hasText: "Workflow: interview runs on Beta, Fast On" }),
    ).toHaveCount(1);

    // Saved for every later start in this provider's sessions; a terminal session can't run the workflow at all.
    await page.locator(".session-rail-add").click();
    await provider.selectOption("fake-acp");
    await inbox.getByRole("button", { name: /^Workflow / }).click();
    await page
      .getByRole("listbox", { name: "Workflow" })
      .getByRole("option", { name: /^spec-driven/ })
      .click();
    // Every role is set, so the Roles card is one collapsed line until it is opened.
    const savedPlanner = inbox.getByRole("button", { name: /^planner role Beta/ });
    await expect(savedPlanner).toBeHidden();
    await inbox.getByRole("button", { name: "Expand Roles" }).click();
    await expect(savedPlanner).toHaveAttribute("aria-expanded", "false");
    await expect(
      inbox.getByRole("button", { name: "reviewer role Alpha · Reviewer ACP" }),
    ).toBeVisible();
    await provider.selectOption("claude");
    await inbox.getByRole("button", { name: /^Workflow / }).click();
    await expect(
      page
        .getByRole("listbox", { name: "Workflow" })
        .getByRole("option", { name: /^spec-driven.*runs in a terminal/ }),
    ).toHaveAttribute("aria-disabled", "true");
  });
});

test("workflow refresh reconsiders the current prompt after a suggestion or manual choice", async ({
  page,
  weavie,
}) => {
  await offerTiny(weavie.workspace, 0.72);
  await page.locator(".session-rail-add").click();
  const inbox = page.locator(".session-inbox");
  await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("fake-acp");
  const workflow = inbox.getByRole("button", { name: /^Workflow / });
  const refresh = inbox.getByRole("button", { name: "Suggest a workflow again" });
  const prompt = inbox.getByRole("textbox", { name: "Prompt for a new session" });
  await expect(refresh).toBeDisabled();
  await prompt.fill(DRAFT);
  await expect(workflow).toHaveText("tiny");

  await workflow.click();
  await page
    .getByRole("listbox", { name: "Workflow" })
    .getByRole("option", { name: /^No workflow/ })
    .click();
  await prompt.fill("Fix video playback");
  await expect(workflow).toHaveText("No workflow");
  await refresh.click();
  await expect(workflow).toHaveText("tiny");
  expect((await workflowReceipt(weavie.workspace)).evidence).toEqual({
    prompt: "Fix video playback",
  });

  await offerTiny(weavie.workspace, 0.05);
  await refresh.click();
  await expect(workflow).toHaveText("No workflow");
  await prompt.fill("");
  await expect(refresh).toBeDisabled();
});

test("session controls align with inset icons that preserve native input on desktop and phone", async ({
  page,
}) => {
  await page.locator(".session-rail-add").click();
  const inbox = page.locator(".session-inbox");
  // Equal grid tracks land one layout unit (1/64px) apart when their space doesn't divide evenly, as at 910.
  const sameTrack = (left: number, right: number): void =>
    expect(Math.abs(left - right)).toBeLessThanOrEqual(1 / 64);
  for (const viewport of [
    { width: 1280, height: 800 },
    { width: 910, height: 800 },
    { width: 390, height: 844 },
    { width: 320, height: 844 },
  ]) {
    await page.setViewportSize(viewport);
    await expect(inbox).toBeVisible();
    const geometry = await inbox.evaluate((element) => {
      const rect = (node: Element) => {
        const { x, y, width, height } = node.getBoundingClientRect();
        return { x, y, width, height };
      };
      return {
        fields: [...element.querySelectorAll(".session-composer-field .ui-field")].map(rect),
        suggestions: [...element.querySelectorAll(".session-composer-resuggest")].map((button) => ({
          button: rect(button),
          field: rect(button.parentElement!.querySelector(".ui-field")!),
        })),
        footers: [...element.querySelectorAll(".session-composer-options")].map((footer) =>
          [...footer.querySelectorAll("select:not(.session-repo), .session-composer-submit")].map(
            rect,
          ),
        ),
        repos: [...element.querySelectorAll(".session-composer-options select.session-repo")].map(
          rect,
        ),
        promptTextLeft: (() => {
          const prompt = element.querySelector(".session-composer textarea")!;
          return (
            prompt.getBoundingClientRect().x +
            Number.parseFloat(getComputedStyle(prompt).paddingLeft)
          );
        })(),
        icons: [...element.querySelectorAll(".session-composer-control")].map((wrapper) => {
          const control = wrapper.querySelector(".ui-field")!;
          const icon = wrapper.querySelector(".session-composer-control-icon")!;
          const bounds = icon.getBoundingClientRect();
          return {
            icon: rect(icon),
            control: rect(control),
            textLeft:
              control.getBoundingClientRect().x +
              Number.parseFloat(getComputedStyle(control).paddingLeft),
            hit: control.contains(
              document.elementFromPoint(bounds.x + bounds.width / 2, bounds.y + bounds.height / 2),
            ),
          };
        }),
        width: element.scrollWidth,
        visibleWidth: element.clientWidth,
      };
    });
    expect(geometry.fields.length).toBe(4);
    expect(new Set(geometry.fields.map((field) => field.x)).size).toBe(1);
    expect(geometry.promptTextLeft).toBe(geometry.fields[0].x);
    expect(geometry.suggestions).toHaveLength(2);
    for (const { button, field } of geometry.suggestions) {
      expect(button.height).toBe(field.height);
      expect(button.x).toBe(geometry.footers[0][2].x);
      expect(button.width).toBe(geometry.footers[0][2].width);
    }
    expect(geometry.footers).toHaveLength(2);
    for (const footer of geometry.footers) {
      expect(footer).toHaveLength(3);
      expect(footer[0].x).toBe(geometry.fields[0].x);
      expect(new Set(footer.map((control) => control.y)).size).toBe(1);
      expect(new Set(footer.map((control) => control.height)).size).toBe(1);
      sameTrack(footer[0].width, footer[1].width);
      expect(footer[0].x + footer[0].width).toBeLessThan(footer[1].x);
      expect(footer[1].x + footer[1].width).toBeLessThan(footer[2].x);
    }
    // The repository follows the agent on the row on desktop, and fills the row under it when narrow.
    expect(geometry.repos).toHaveLength(2);
    geometry.repos.forEach((repo, index) => {
      const [location, agent, action] = geometry.footers[index];
      expect(repo.height).toBe(location.height);
      if (viewport.width > 760) {
        expect(repo.y).toBe(location.y);
        sameTrack(repo.width, location.width);
        expect(repo.x).toBeGreaterThan(agent.x + agent.width);
        expect(repo.x + repo.width).toBeLessThan(action.x);
      } else {
        expect(repo.y).toBeGreaterThan(location.y);
        expect(repo.x).toBe(location.x);
        expect(repo.x + repo.width).toBe(action.x + action.width);
      }
    });
    expect(geometry.icons).toHaveLength(10);
    for (const { icon, control, textLeft, hit } of geometry.icons) {
      expect(icon.x).toBeGreaterThanOrEqual(control.x);
      expect(icon.y).toBeGreaterThanOrEqual(control.y);
      expect(icon.x + icon.width).toBeLessThanOrEqual(control.x + control.width);
      expect(icon.y + icon.height).toBeLessThanOrEqual(control.y + control.height);
      expect(textLeft).toBeGreaterThan(icon.x + icon.width);
      expect(hit).toBe(true);
    }
    expect(geometry.width).toBe(geometry.visibleWidth);
    const workflow = inbox.getByRole("button", { name: /^Workflow / });
    for (const control of [
      inbox.getByRole("textbox", { name: "Branch for the new session" }),
      workflow,
    ]) {
      await expect(control).toBeEnabled();
      const point = await control
        .locator("..")
        .locator(".session-composer-control-icon")
        .evaluate((icon) => {
          const bounds = icon.getBoundingClientRect();
          return { x: bounds.x + bounds.width / 2, y: bounds.y + bounds.height / 2 };
        });
      await page.mouse.click(point.x, point.y);
      await expect(control).toBeFocused();
    }
    await expect(page.getByRole("listbox", { name: "Workflow" })).toBeVisible();
    await page.keyboard.press("Escape");
  }
});

test.describe("manual workflow suggestions", () => {
  test.use({ automaticInference: false });

  test("an explicit refresh works with automatic inference disabled and a short prompt", async ({
    page,
    weavie,
  }) => {
    await offerTiny(weavie.workspace, 0.72);
    const surface = await createAcpSession(page, "manual-inference");
    await workflowTool(surface, "setSetting", { key: "inference.enabled", value: true });
    await page.locator(".session-rail-add").click();
    const inbox = page.locator(".session-inbox");
    await inbox.getByRole("combobox", { name: "Agent provider" }).selectOption("fake-acp");
    const prompt = inbox.getByRole("textbox", { name: "Prompt for a new session" });
    const refresh = inbox.getByRole("button", { name: "Suggest a workflow again" });
    const workflow = inbox.getByRole("button", { name: /^Workflow / });
    await expect(refresh).toBeDisabled();
    await prompt.fill("Fix video playback");
    await expect(refresh).toBeEnabled();
    await prompt.fill("");
    await expect(refresh).toBeDisabled();
    await prompt.fill("Fix video playback");
    await refresh.click();
    await expect(workflow).toHaveText("tiny");
    expect((await workflowReceipt(weavie.workspace)).evidence).toEqual({
      prompt: "Fix video playback",
    });
  });
});
