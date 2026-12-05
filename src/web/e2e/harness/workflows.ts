import { existsSync } from "node:fs";
import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator, Page } from "@playwright/test";
import { createAcpSession, reloadAcpProviders, submitAcpDraft } from "./acp-session";
import { expect } from "./fixtures";
import { sessionWorktrees } from "./git-workspace";
import { fakeAcpProgram } from "./test-programs";

/** Offers `tiny`, a workflow of the repository at `workspace` that needs no role, so any provider can start it. */
export async function offerTinyWorkflow(workspace: string): Promise<void> {
  await mkdir(join(workspace, ".weavie", "workflows"), { recursive: true });
  await writeFile(
    join(workspace, ".weavie", "workflows", "tiny.yaml"),
    'id: tiny\ndescription: A tiny change.\nstages:\n  - id: implement\n    run: { prompt: "Implement the task below. {{run.prompt}}" }\n',
  );
}

/** Installs the isolated workflow inference fake independently of the interactive agent. */
export async function installWorkflowInference(page: Page, home: string): Promise<void> {
  const path = join(home, ".weavie", "acp", "custom.json");
  const registry = JSON.parse(await readFile(path, "utf8"));
  registry.agents.push({
    id: "workflow-acp",
    name: "Workflow ACP inference",
    command: fakeAcpProgram.command,
    args: [...fakeAcpProgram.args, "inference", "workflow"],
    env: {},
  });
  await writeFile(path, JSON.stringify(registry));
  await reloadAcpProviders(page);
}

/** Creates an interactive session with isolated workflow inference enabled. */
export async function createWorkflowSession(
  page: Page,
  home: string,
  workspace: string,
  provider: string,
) {
  if (provider === "workflow-acp") await installWorkflowInference(page, home);
  const surface = await createAcpSession(page, "workflow-test");
  const worktree = sessionWorktrees(workspace)[0]!;
  await workflowTool(surface, "setSetting", { key: "inference.enabled", value: true });
  await workflowTool(surface, "setSetting", { key: "inference.defaultProvider", value: provider });
  return { surface, worktree, run: surface.locator(".pane-head .pane-run") };
}

/** Calls a registry tool through the interactive fake agent and waits for its successful reply. */
export async function workflowTool(surface: Locator, name: string, args: unknown): Promise<string> {
  const replies = surface
    .locator(".agent-virtual-row:has(.agent-entry-message.agent-tone-assistant)")
    .filter({ hasText: new RegExp(`${name}( failed)?:`) });
  const seen = await replies.evaluateAll((rows) =>
    rows.map((row) => row.getAttribute("data-transcript-entry")),
  );
  await submitAcpDraft(surface, `mcp:${name}:${JSON.stringify(args)}`);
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

/** The id of the workflow run saved for the session worktree, under `home`. */
export async function savedRun(
  home: string,
): Promise<{ id: string; asked: { id: number } | null }> {
  const workspaces = join(home, ".weavie", "workspaces");
  for (const dir of await readdir(workspaces)) {
    const file = join(workspaces, dir, "workflow-run.json");
    const run = existsSync(file) ? JSON.parse(await readFile(file, "utf8")).run : null;
    if (run) return run;
  }
  throw new Error("No workflow run was persisted.");
}

/** Gives `choice` to the question run `run` is asking, by the number Weavie saved for it. */
export function answerArgs(run: string, question: number, choice: string, feedback: string) {
  return { id: "weavie.workflow.answer", args: { run, question, choice, feedback } };
}

/** Answers the question the session's run is asking through the interactive fake agent. */
export async function answerWorkflow(
  surface: Locator,
  home: string,
  choice: string,
  feedback: string,
): Promise<string> {
  const run = await savedRun(home);
  if (run.asked === null) throw new Error(`Run ${run.id} is asking no question.`);
  return workflowTool(surface, "runCommand", answerArgs(run.id, run.asked.id, choice, feedback));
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
