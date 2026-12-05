import { writeFile } from "node:fs/promises";
import { join } from "node:path";
import type { Locator } from "@playwright/test";
import { expect, test } from "../harness/fixtures";
import {
  answerWorkflow,
  createWorkflowSession,
  workflowReceipt,
  workflowTool,
  writeWorkflow,
} from "../harness/workflows";

const QUESTION = "Does the review meet its acceptance criteria?";
const DESCRIPTION = "The supplied review satisfies every acceptance criterion.";
const STAGES = `  - id: review
    run:
      prompt: Review the evidence.
    outputs: { result: text }
    then:
      ask: ${QUESTION}
      by: model
      choices:
        accept: { then: accepted, description: "${DESCRIPTION}" }
        revise: review
  - id: accepted
    run:
      prompt: The review was accepted.
`;

test.use({ inference: "workflow" });

async function reply(worktree: string, probabilities: Record<string, number>): Promise<void> {
  await writeFile(join(worktree, "inference-answer.json"), JSON.stringify(probabilities));
}

async function start(surface: Locator): Promise<string> {
  const response = await workflowTool(surface, "runCommand", {
    id: "weavie.workflow.run",
    args: { workflow: "confidence", inputs: {} },
  });
  return /Started run (r-[a-f0-9]+)/.exec(response)![1]!;
}

async function expectAsked(surface: Locator): Promise<void> {
  const asked = surface.locator(".agent-entry-message.agent-tone-assistant", {
    hasText: "Weavie now asks the user:",
  });
  await expect(asked).toContainText(`${QUESTION} (answers: accept, revise; question `);
  await expect(asked).toContainText(`accept (goes to stage “accepted”): ${DESCRIPTION}`);
}

const complete = (surface: Locator) =>
  workflowTool(surface, "completeStage", {
    outputs: { result: "Acceptance criteria checked." },
    summary: "Every acceptance criterion was reviewed.",
  });

test("confidence boundaries, live settings, described choices, and human feedback", async ({
  page,
  weavie,
}) => {
  const { surface, worktree, run } = await createWorkflowSession(
    page,
    weavie.home,
    weavie.workspace,
    "claude",
  );
  await writeWorkflow(
    worktree,
    "confidence",
    STAGES.replace("    run:", '    if: { ask: "Is the evidence ready?", by: model }\n    run:'),
  );
  await reply(worktree, { yes: 0.7, no: 0.3 });
  await start(surface);
  await expect(run).toHaveText("confidence · review");
  await expect(run).toHaveAttribute("title", /review · waiting on you/);
  const condition = await workflowReceipt(worktree);
  expect(condition.choices.map((choice: { label: string }) => choice.label)).toEqual(["yes", "no"]);

  await reply(worktree, { accept: 0.69, revise: 0.31 });
  await complete(surface);
  await expect(run).toHaveAttribute("title", /confidence 0\.69 is below the required 0\.7/);
  await expectAsked(surface);
  const input = await workflowReceipt(worktree);
  expect(Object.keys(input).sort()).toEqual(["choices", "evidence", "question"]);
  expect(input).toEqual({
    question: QUESTION,
    choices: [
      { label: "accept", description: DESCRIPTION },
      { label: "revise", description: null },
    ],
    evidence: {
      outputs: { result: "Acceptance criteria checked." },
      summary: "Every acceptance criterion was reviewed.",
      files: [],
    },
  });

  await answerWorkflow(surface, weavie.home, "revise", "Keep the concrete evidence in the review.");
  await expect(run).toHaveAttribute("title", /review · waiting on you/);
  await expect(
    surface.locator(".agent-entry-message.agent-tone-assistant", {
      hasText: "Keep the concrete evidence in the review.",
    }),
  ).toContainText("Revise the work accordingly");
  await workflowTool(surface, "setSetting", { key: "workflow.decisionConfidence", value: 0.69 });
  await reply(worktree, { accept: 0.69, revise: 0.31 });
  await complete(surface);
  await expect(run).toHaveText("confidence · accepted");
  await expect(surface.locator(".agent-entry-message.agent-tone-assistant").last()).toContainText(
    "The review was accepted.",
  );
});

test("if and then confidence overrides take precedence over the live setting", async ({
  page,
  weavie,
}) => {
  const { surface, worktree, run } = await createWorkflowSession(
    page,
    weavie.home,
    weavie.workspace,
    "workflow-acp",
  );
  await writeWorkflow(
    worktree,
    "confidence",
    STAGES.replace(
      "    run:",
      '    if: { ask: "Is the evidence ready?", by: model, confidence: 0.7 }\n    run:',
    ).replace("      by: model", "      by: model\n      confidence: 0.9"),
  );
  await reply(worktree, { yes: 0.7, no: 0.3 });
  await start(surface);
  await expect(run).toHaveAttribute("title", /review · waiting on you/);
  await workflowTool(surface, "setSetting", { key: "workflow.decisionConfidence", value: 0.5 });
  await reply(worktree, { accept: 0.85, revise: 0.15 });
  const root=join(weavie.home,".weavie","workspaces");
  const fs=await import("node:fs");
  const file=fs.readdirSync(root).map(d=>join(root,d,"workflow-run.json")).find(f=>fs.existsSync(f))!;
  const counts=new Map();let active=true;
  const observe=()=>{for(let i=0;i<4;i++){let state;if(!fs.existsSync(file))state="absent";else try{const d=JSON.parse(fs.readFileSync(file,"utf8"));state=d.run?.phase+":"+d.run?.asked?.id;}catch(e){state="read-"+e.code}
  counts.set(state,(counts.get(state)??0)+1);}if(active)setImmediate(observe)};
  observe();
  try {
  await complete(surface);
  await expect(run).toHaveAttribute("title", /confidence 0\.85 is below the required 0\.9/);
  const input = await workflowReceipt(worktree);
  expect(Object.keys(input).sort()).toEqual(["choices", "evidence", "question"]);
  expect(input.choices[0]).toEqual({ label: "accept", description: DESCRIPTION });
  await answerWorkflow(surface, weavie.home, "accept", "I checked the remaining criteria.");
  } finally {active=false;console.log("ACTUAL RUN READS",JSON.stringify(Object.fromEntries(counts)))}
  await expect(run).toHaveText("confidence · accepted");
  await expect(surface.locator(".agent-entry-message.agent-tone-assistant").last()).toContainText(
    "I checked the remaining criteria.",
  );
});

for (const scenario of [
  { name: "refusal", provider: "workflow-acp", answer: null, reason: /decision model refused/ },
  {
    name: "missing label",
    provider: "claude",
    answer: '{"accept":1}',
    reason: /InvalidResponse: The provider returned no probability for 'revise'/,
  },
  { name: "malformed JSON", provider: "claude", answer: '{"accept":', reason: /InvalidResponse/ },
  {
    name: "unknown label",
    provider: "workflow-acp",
    answer: '{"accept":0.1,"revise":0,"unknown":0.9}',
    reason: /InvalidResponse: The provider returned unknown label 'unknown'/,
  },
  {
    name: "out-of-range probability",
    provider: "workflow-acp",
    answer: '{"accept":1.2,"revise":0}',
    reason: /InvalidResponse: The provider returned a probability outside \[0, 1\]/,
  },
  {
    name: "non-numeric probability",
    provider: "claude",
    answer: '{"accept":"high","revise":0}',
    reason:
      /InvalidResponse: The provider returned JSON that does not match the declared response type/,
  },
]) {
  test(`${scenario.name} escalates with the same question and choices`, async ({
    page,
    weavie,
  }) => {
    const { surface, worktree, run } = await createWorkflowSession(
      page,
      weavie.home,
      weavie.workspace,
      scenario.provider,
    );
    await writeWorkflow(worktree, "confidence", STAGES);
    if (scenario.answer === null) {
      await writeFile(join(worktree, "inference-refuse"), "");
    } else {
      await writeFile(join(worktree, "inference-answer.json"), scenario.answer);
    }
    await start(surface);
    await expect(run).toHaveAttribute("title", /review · waiting on you/);
    await complete(surface);
    await expect(run).toHaveAttribute("title", /review · needs your answer/);
    await expect(run).toHaveAttribute("title", scenario.reason);
    await expectAsked(surface);
  });
}
