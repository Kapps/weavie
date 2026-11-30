import { expect, type Locator, type Route } from "@playwright/test";
import { agentTurns, test } from "./harness/agent-pane";
import { deferredPhase, describeSample, frames, measureRender } from "./harness/render-budget";

const diagramReply = (id: string) => ({
  providerId: "acp",
  type: "item-completed",
  turnId: id,
  itemId: id,
  itemType: "agentMessage",
  status: "completed",
  text: ["```mermaid", "flowchart LR", ` A[${id}] --> B --> C`, "```"].join("\n"),
});

async function expectWheelWithoutHeightReads(target: Locator): Promise<void> {
  const page = target.page();
  await target.hover();
  const wheel = await measureRender(page, 1, Infinity, async () => {
    await page.mouse.wheel(0, 30);
    await frames(page, 2);
  });
  expect(wheel.apiReads.clientHeight ?? 0, describeSample(wheel)).toBe(0);
  expect(wheel.apiReads.scrollHeight ?? 0, describeSample(wheel)).toBe(0);
}

test("scrolling past Mermaid replies defers first layout and reuses measured diagrams @perf", async ({
  page,
  openPanes,
}) => {
  await deferredPhase.run(page);
  await page.emulateMedia({ colorScheme: "light" });
  const pane = await openPanes({
    diagrams: [diagramReply("first"), ...agentTurns(60), diagramReply("last")],
  });
  const diagram = pane.body.locator(".mermaid-rendered > svg");
  const last = diagram.filter({ hasText: "last" });
  await expect(last).toBeVisible();

  await pane.body.locator(".agent-mermaid-toggle").focus();

  // Keep moving across the first (never rendered) diagram, then let it settle in view.
  const pending = await pane.body.evaluate(async (body) => {
    body.scrollTop = -body.scrollHeight;
    for (let step = 0; step < 12; step++) {
      await new Promise(requestAnimationFrame);
      body.scrollTop += 1;
    }
    return body.querySelector("pre.mermaid-pending")?.textContent;
  });
  await expect(pane.body).toBeFocused();
  expect(pending).toContain("A[first]");
  const first = diagram.filter({ hasText: "first" });
  await expect(first).toBeVisible();
  const firstId = await first.getAttribute("id");

  const sample = await measureRender(page, 1, Infinity, async () => {
    await pane.body.evaluate((body) => {
      body.scrollTop = 0;
    });
    await expect(last).toBeVisible();
  });
  expect(sample.apiReads.getBBox ?? 0, describeSample(sample)).toBe(0);

  await expectWheelWithoutHeightReads(last);

  // A theme switch invalidates the diagrams both on screen and in history.
  const lastId = await last.getAttribute("id");
  await page.emulateMedia({ colorScheme: "dark" });
  await expect(last).toBeVisible();
  await expect(last).not.toHaveAttribute("id", lastId!);
  await pane.body.evaluate((body) => {
    body.scrollTop = -body.scrollHeight;
  });
  await expect(first).toBeVisible();
  await expect(first).not.toHaveAttribute("id", firstId!);
});

for (const chunk of ["mermaid.core", "flowDiagram", "dagre"]) {
  test(`loading ${chunk} during a scroll keeps pending fences off the layout path @perf`, async ({
    page,
    openPanes,
  }) => {
    await deferredPhase.run(page);
    const held = Promise.withResolvers<Route>();
    await page.route(`**/${chunk}-*.js`, (route) => held.resolve(route), { times: 1 });
    const reply = diagramReply("last");
    reply.text = ["```mermaid", "sequenceDiagram", " A->>B: Start", "```", "", reply.text].join(
      "\n",
    );
    const { body } = await openPanes({ diagrams: [...agentTurns(60), reply] });
    const request = await held.promise;
    const pending = body.locator("pre.mermaid-pending").last();

    await expectWheelWithoutHeightReads(pending);

    const stop = await body.evaluateHandle((element) => {
      let frame: number;
      const move = () => {
        element.scrollTop = element.scrollTop === -1 ? -2 : -1;
        frame = requestAnimationFrame(move);
      };
      move();
      return () => cancelAnimationFrame(frame);
    });
    await frames(page, 2);
    const layout = await measureRender(page, 1, Infinity, async () => {
      await request.continue();
      // Let the released module and any diagram modules it requests finish loading during motion.
      await page.evaluate((url) => import(url).then(() => undefined), request.request().url());
      await page.waitForLoadState("networkidle");
    });
    expect(layout.apiReads.getBBox ?? 0, describeSample(layout)).toBe(0);
    await expect(pending).toContainText("A[last]");
    await expect(page.locator('body > [id^="dweavie-mermaid-"]')).toHaveCount(0);

    await stop.evaluate((cancel) => cancel());
    await expect(body.locator(".agent-mermaid-block .mermaid-rendered > svg")).toHaveCount(2);
  });
}
