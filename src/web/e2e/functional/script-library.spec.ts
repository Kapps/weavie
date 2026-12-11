import { mkdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { createAcpSession } from "../harness/acp-session";
import { runCommand } from "../harness/actions";
import { expect, test } from "../harness/fixtures";
import { sessionWorktrees } from "../harness/git-workspace";
import { workflowTool } from "../harness/workflows";

async function writeEntry(folder: string, name: string, header: string): Promise<string> {
  const entry = join(folder, name);
  await mkdir(entry, { recursive: true });
  await writeFile(join(entry, "SCRIPT.md"), header);
  return entry;
}

const header = (description: string, run: string, extra: string): string =>
  `---\ndescription: ${description}\nrun: '${run}'\ninterval: once\ntimeLimitSeconds: 30\n${extra}---\n`;

test("an agent arms a library entry, whose row and tab name the entry and open its copied files", async ({
  page,
  weavie,
}) => {
  const surface = await createAcpSession(page, "script-library-arm");
  const run =
    process.platform === "win32"
      ? 'type "%WEAVIE_SCRIPT_DIR%\\note.txt" & echo pr=%pr%'
      : 'cat "$WEAVIE_SCRIPT_DIR/note.txt"; echo "pr=$pr"';
  const entry = await writeEntry(
    join(sessionWorktrees(weavie.workspace)[0]!, ".weavie", "scripts"),
    "note",
    header("Prints its note.", run, "parameters:\n  pr:\n    description: A PR.\n"),
  );
  await writeFile(join(entry, "note.txt"), "from the copy\n");

  await workflowTool(surface, "armScript", {
    name: "note-1395",
    library: "note",
    parameters: { pr: 1395 },
  });

  await surface.getByRole("button", { name: "Expand Background Work", exact: true }).click();
  const row = surface.locator("[data-agent-background-work] [data-script]");
  await expect(row).toHaveAttribute("data-state", "done");
  await expect(row.locator(".agent-subagent-name")).toHaveText("note-1395 · note");
  await row.locator(".agent-subagent-select").click();
  const view = page.locator('.editor-agent-view [data-agent-script][data-state="done"]');
  await expect(view.locator(".agent-task-facts").first()).toContainText("note (repository)");
  await expect(view.locator("[data-script-text]")).toHaveText(run);
  await expect(
    view.locator(".agent-task-tool", { hasText: "Parameters" }).locator(".agent-task-facts"),
  ).toContainText("pr1395");
  await expect(view.locator('[data-script-run="succeeded"]')).toContainText("from the copy");
  await expect(view.locator('[data-script-run="succeeded"]')).toContainText("pr=1395");

  await view.locator('[data-script-library="note"] [data-script-file="note.txt"]').click();
  await expect(page.locator(".editor-tab.active")).toContainText("note.txt");
  await expect(page.locator(".monaco-editor .view-lines").first()).toContainText("from the copy");
});

test("Show Script Library lists valid, shadowed and invalid entries and opens the picked SCRIPT.md", async ({
  page,
  weavie,
}) => {
  await createAcpSession(page, "script-library-show");
  const repository = join(sessionWorktrees(weavie.workspace)[0]!, ".weavie", "scripts");
  await writeEntry(repository, "watch-pr", header("Watch a PR.", "exit 0", ""));
  await writeEntry(
    join(weavie.home, ".weavie", "scripts"),
    "watch-pr",
    header("My own watch.", "exit 0", ""),
  );
  await mkdir(join(repository, "broken"), { recursive: true });
  await writeFile(join(repository, "broken", "notes.txt"), "no header yet");

  await runCommand(page, "Show Script Library");

  const picker = page.getByRole("listbox", { name: "Show Script Library" });
  const options = picker.getByRole("option");
  await expect(options).toHaveCount(3);
  await expect(options.nth(0)).toContainText("repository · The entry has no SCRIPT.md.");
  await expect(options.nth(0)).toHaveAttribute("aria-disabled", "true");
  await expect(options.nth(1)).toContainText("repository · Watch a PR.");
  await expect(options.nth(2)).toContainText("personal · Shadowed · My own watch.");

  await options.nth(1).click();
  await expect(page.locator(".editor-tab.active")).toContainText("SCRIPT.md");
  await expect(page.locator(".monaco-editor .view-lines").first()).toContainText(
    "description: Watch a PR.",
  );
});
