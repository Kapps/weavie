import { mkdir, writeFile } from "node:fs/promises";
import { join } from "node:path";
import { expectRevealed, openFile } from "../harness/actions";
import { expect, test } from "../harness/fixtures";

test.use({ markdownView: "preview" });

test("a runbook link opens the named heading in the target tab's current view", async ({
  page,
  weavie,
}) => {
  const filename = "Runbook #1.md";
  const playbook =
    "## Rollback\n\n" +
    Array.from({ length: 55 }, (_, i) => `Checkpoint ${i + 1}\n\n`).join("") +
    "## Rollback\n\nRestore the production backup.\n";
  const targetLine = playbook.split("\n").lastIndexOf("## Rollback") + 1;
  await writeFile(join(weavie.workspace, filename), playbook);
  await writeFile(
    join(weavie.workspace, "handoff.md"),
    "[Production rollback](./Runbook%20%231.md#rollback-1)\n\n[Retired procedure](./Runbook%20%231.md#retired)\n",
  );
  await openFile(page, "handoff.md");
  await page.getByRole("link", { name: "Production rollback" }).click();
  const destination = page.getByRole("heading", { name: "Rollback", exact: true }).nth(1);
  await expect(destination).toBeInViewport();
  await expectRevealed(page, filename, targetLine);

  await page.locator(".editor-preview-toggle").click();
  await page.locator(".editor-tab").filter({ hasText: filename }).dblclick();
  await openFile(page, "handoff.md");
  await page.getByRole("link", { name: "Production rollback" }).click();
  await expect(page.locator(".editor-preview-body")).toBeHidden();
  await expectRevealed(page, filename, targetLine);

  await openFile(page, "handoff.md");
  await page.getByRole("link", { name: "Retired procedure" }).click();
  await expect(page.getByText(`Couldn't find #retired in ${filename}.`)).toBeVisible();
  await expectRevealed(page, filename, targetLine);
});

test("a local GitHub line range selects the referenced source lines", async ({ page, weavie }) => {
  await mkdir(join(weavie.workspace, "lib"));
  const code = Array.from({ length: 72 }, (_, index) => `// retry step ${index + 1}`);
  await writeFile(join(weavie.workspace, "lib", "retry.ts"), code.join("\n"));
  await writeFile(
    join(weavie.workspace, "retry-guide.md"),
    "[Retry decision](./lib/retry.ts#L30-L33)\n",
  );
  await openFile(page, "retry-guide.md");
  await page.getByRole("link", { name: "Retry decision" }).click();
  await expect(page.locator(".editor")).toHaveAttribute("data-active-file", /[/\\]retry\.ts$/);
  await expect
    .poll(() =>
      page.evaluate(() => {
        const editor = window.__WEAVIE_EDITOR__;
        const selection = editor?.getSelection();
        return selection && editor?.getModel()?.getValueInRange(selection);
      }),
    )
    .toBe(code.slice(29, 33).join("\n"));
});
