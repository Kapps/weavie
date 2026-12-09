import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator } from "@playwright/test";
import { submitAcpDraft } from "./acp-session";
import { expect, test } from "./fixtures";
import { fakeAcpProgram } from "./test-programs";
import type { LaunchOptions } from "./weavie-host";

/** Offers `tiny`, a workflow of the repository at `workspace` that needs no role, so any provider can start it. */
export async function offerTinyWorkflow(workspace: string): Promise<void> {
  await mkdir(join(workspace, ".weavie", "workflows"), { recursive: true });
  await writeFile(
    join(workspace, ".weavie", "workflows", "tiny.yaml"),
    'id: tiny\ndescription: A tiny change.\nstages:\n  - id: implement\n    run: { prompt: "Implement the task below. {{run.prompt}}" }\n',
  );
}

type WorkflowProvider = "claude" | "workflow-acp";

// Installs the fake ACP agent once more under `id`, started with `args` after its own.
async function installAcpAgent(home: string, id: string, name: string, args: readonly string[]) {
  const path = join(home, ".weavie", "acp", "custom.json");
  const registry = JSON.parse(await readFile(path, "utf8"));
  registry.agents.push({
    id,
    name,
    command: fakeAcpProgram.command,
    args: [...fakeAcpProgram.args, ...args],
    env: {},
  });
  await writeFile(path, JSON.stringify(registry));
}

/** A second installed agent, `reviewer-acp`, for a stage or a role to run on beside the session's own. */
export const reviewerAcp: NonNullable<LaunchOptions["workspaceSeed"]> = {
  run: (_workspace, { home }) => installAcpAgent(home, "reviewer-acp", "Reviewer ACP", []),
};

/** Sets up the session agent and its separate decision provider before the isolated host starts. */
export function workflowProviders(
  session: "claude" | "fake-acp",
  inference: WorkflowProvider,
): Pick<LaunchOptions, "inference" | "workspaceSeed"> {
  return {
    inference: inference === "claude" ? "workflow" : "disabled",
    workspaceSeed: {
      async run(_workspace, { home, env }) {
        env.WEAVIE_AGENT_DEFAULTPROVIDER = session;
        env.WEAVIE_INFERENCE_ENABLED = "true";
        env.WEAVIE_INFERENCE_DEFAULTPROVIDER = inference;
        if (inference !== "workflow-acp") return;
        await installAcpAgent(home, inference, "Workflow ACP inference", ["inference", "workflow"]);
      },
    },
  };
}

export function workflowTest(provider: WorkflowProvider) {
  return test.extend<{ workflow: { surface: Locator; worktree: string; run: Locator } }>({
    ...workflowProviders("fake-acp", provider),
    workflow: async ({ page, weavie }, use) => {
      const surface = page.locator('[data-surface="structured-agent"]');
      await expect(surface.locator("[data-agent-composer]")).toHaveAttribute(
        "data-agent-controls-ready",
        "true",
      );
      await use({
        surface,
        worktree: weavie.workspace,
        run: surface.locator(".pane-head .pane-run"),
      });
    },
  });
}

/** Calls a registry tool through the interactive fake agent and waits for its successful reply. */
export async function workflowTool(surface: Locator, name: string, args: unknown): Promise<string> {
  return workflowReply(surface, name, `mcp:${name}:${JSON.stringify(args)}`);
}

/** Answers the question addressed to the interactive agent on this turn. */
export function answerWorkflow(
  surface: Locator,
  choice: string,
  feedback: string,
): Promise<string> {
  return workflowReply(
    surface,
    "runCommand",
    `answer-workflow:${JSON.stringify({ choice, feedback })}`,
  );
}

async function workflowReply(surface: Locator, name: string, prompt: string): Promise<string> {
  const replies = surface
    .locator(".agent-virtual-row:has(.agent-entry-message.agent-tone-assistant)")
    .filter({ hasText: new RegExp(`${name}( failed)?:`) });
  const seen = await replies.evaluateAll((rows) =>
    rows.map((row) => row.getAttribute("data-transcript-entry")),
  );
  await submitAcpDraft(surface, prompt);
  let reply: string | null | undefined;
  await expect
    .poll(async () => {
      reply = await replies.evaluateAll(
        (rows, ids) =>
          rows.find((row) => !ids.includes(row.getAttribute("data-transcript-entry")))?.textContent,
        seen,
      );
      return reply;
    })
    .toBeTruthy();
  expect(reply).not.toContain(`${name} failed:`);
  return reply!;
}

/** Saves a workflow in the session worktree. */
export async function writeWorkflow(worktree: string, id: string, stages: string): Promise<void> {
  await writeWorkflowSource(
    worktree,
    id,
    `id: ${id}\ndescription: Exercise workflow decisions.\nstages:\n${stages}`,
  );
}

/** Saves a complete workflow definition, including inputs, in the session worktree. */
export async function writeWorkflowSource(
  worktree: string,
  id: string,
  source: string,
): Promise<void> {
  const directory = join(worktree, ".weavie", "workflows");
  await mkdir(directory, { recursive: true });
  await writeFile(join(directory, `${id}.yaml`), source);
}

/** The latest complete receipt published by a fake inference process in this workspace. */
export async function latestWorkflowReceipt(worktree: string): Promise<string | undefined> {
  const files = await readdir(worktree);
  return files
    .filter((name) => /^inference-receipt-\d+-[a-f0-9]+\.txt$/.test(name))
    .sort()
    .at(-1);
}

/** Reads only the feature's input JSON from the provider's complete process receipt. */
export async function workflowReceipt(worktree: string) {
  const name = await latestWorkflowReceipt(worktree);
  if (name === undefined) throw new Error(`No inference receipt in ${worktree}`);
  const receipt = await readFile(join(worktree, name), "utf8");
  return JSON.parse(receipt.split("Input JSON:\n")[1]!.split("\n\nRespond with exactly")[0]!);
}
