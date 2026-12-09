import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { WorkflowStartCatalog, WorkflowSuggestion } from "../bridge";
import {
  NewSessionWorkflowChoice,
  WORKFLOW_SAMPLE_MS,
  type WorkflowChoiceState,
  type WorkflowTarget,
} from "./new-session-workflow-choice";

const DRAFT = "the WebM video in the review pane fails to load whenever the diff is reopened twice";
const SHORT = "WebM fails to load";
const LOCAL: WorkflowTarget = {
  backendId: "local",
  origin: { sourceId: null, repo: null },
  providerId: "codex",
};
const REMOTE: WorkflowTarget = { ...LOCAL, backendId: "remote" };

const catalog = (overrides: Partial<WorkflowStartCatalog>): WorkflowStartCatalog => ({
  workflows: [
    { id: "broken", description: "", error: "run needs exactly one of prompt or skill", roles: [] },
    { id: "basic-task", description: "A small change.", error: null, roles: [] },
    { id: "spec-driven", description: "Requirements first.", error: null, roles: [] },
  ],
  providers: [],
  default: null,
  defaultProblem: null,
  automaticSuggestions: true,
  ...overrides,
});

const applies = (workflow: string | null): WorkflowSuggestion => ({
  applies: true,
  workflow,
  error: null,
});

interface Harness {
  choice: NewSessionWorkflowChoice;
  state: () => WorkflowChoiceState;
  suggestions: {
    target: WorkflowTarget;
    prompt: string;
    userInitiated: boolean;
    signal: AbortSignal;
  }[];
  answer: (result: WorkflowSuggestion) => Promise<void>;
  catalogs: Map<string, WorkflowStartCatalog>;
}

const harness = (): Harness => {
  const states: WorkflowChoiceState[] = [];
  const suggestions: Harness["suggestions"] = [];
  const answers: ((result: WorkflowSuggestion) => void)[] = [];
  const catalogs = new Map([
    ["local", catalog({})],
    [
      "remote",
      catalog({ workflows: [{ id: "remote-only", description: "", error: null, roles: [] }] }),
    ],
  ]);
  const choice = new NewSessionWorkflowChoice(
    async (target) =>
      catalogs.get(`${target.backendId}/${target.providerId}`) ??
      catalogs.get(target.backendId) ??
      Promise.reject(new Error("offline")),
    (target, prompt, userInitiated, signal) => {
      suggestions.push({ target, prompt, userInitiated, signal });
      return new Promise((resolve) => answers.push(resolve));
    },
    (state) => states.push(state),
  );
  return {
    choice,
    state: () => states.at(-1) as WorkflowChoiceState,
    suggestions,
    catalogs,
    answer: async (result) => {
      answers.at(-1)?.(result);
      await vi.advanceTimersByTimeAsync(0);
    },
  };
};

const settle = (): Promise<unknown> => vi.advanceTimersByTimeAsync(WORKFLOW_SAMPLE_MS);

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

describe("NewSessionWorkflowChoice", () => {
  it("starts on the configured default and reports why a default can't be used", async () => {
    const { choice, state, catalogs } = harness();
    catalogs.set("local", catalog({ default: "basic-task" }));
    choice.retarget(LOCAL);
    expect(state().status).toBe("loading");
    await vi.advanceTimersByTimeAsync(0);
    expect(state()).toMatchObject({ workflow: "basic-task", problem: null, status: "ready" });

    catalogs.set("remote", catalog({ defaultProblem: 'The default workflow "x" is invalid.' }));
    choice.retarget(REMOTE);
    await vi.advanceTimersByTimeAsync(0);
    expect(state()).toMatchObject({
      workflow: null,
      problem: 'The default workflow "x" is invalid.',
    });

    choice.retarget({ ...LOCAL, backendId: "gone" });
    await vi.advanceTimersByTimeAsync(0);
    expect(state()).toMatchObject({ options: [], problem: "Couldn't list workflows: offline" });
  });

  it("reads the catalog again when the repo the session is created in changes", async () => {
    const { choice, state } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    expect(state().status).toBe("ready");

    choice.retarget({ ...LOCAL, origin: { sourceId: null, repo: "/code/infra" } });
    expect(state()).toMatchObject({ options: [], status: "loading" });
  });

  it("samples the latest text while typing and stops after a concrete workflow", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    choice.draft("fix");
    await vi.advanceTimersByTimeAsync(WORKFLOW_SAMPLE_MS - 1);
    choice.draft(SHORT);
    expect(suggestions).toEqual([]);
    await vi.advanceTimersByTimeAsync(1);
    expect(suggestions).toMatchObject([{ target: LOCAL, prompt: SHORT, userInitiated: false }]);
    await answer({ applies: false, workflow: null, error: null });
    await settle();
    expect(suggestions).toHaveLength(1);

    choice.draft(DRAFT);
    await settle();
    choice.draft(`${DRAFT} twice`);
    await settle();
    // A slow decision coalesces edits into one sample when it returns.
    expect(suggestions).toHaveLength(2);
    await answer({ applies: false, workflow: null, error: null });
    expect(suggestions.map((s) => s.prompt)).toEqual([SHORT, DRAFT, `${DRAFT} twice`]);
    choice.draft(`${DRAFT} twice today`);
    await answer(applies("basic-task"));
    expect(state().workflow).toBe("basic-task");
    await settle();
    choice.flush();
    expect(suggestions).toHaveLength(3);
  });

  it("keeps the default while automatic suggestions are off and still accepts a manual refresh", async () => {
    const { choice, catalogs, suggestions, answer } = harness();
    catalogs.set("local", catalog({ automaticSuggestions: false, default: "spec-driven" }));
    choice.retarget(LOCAL);
    choice.draft(SHORT);
    await settle();
    choice.draft(DRAFT);
    choice.flush();
    await expect(choice.resolve()).resolves.toEqual({ workflow: "spec-driven" });
    expect(suggestions).toHaveLength(0);
    choice.refresh();
    expect(suggestions).toMatchObject([{ prompt: DRAFT, userInitiated: true }]);
    await answer({ applies: false, workflow: null, error: "Unavailable" });
    await expect(choice.resolve()).resolves.toBeNull();
    choice.refresh();
    await answer(applies("basic-task"));
    await expect(choice.resolve()).resolves.toEqual({ workflow: "basic-task" });
  });

  it("cancels automatic sampling when policy changes and resumes on opt-in", async () => {
    const { choice, catalogs, suggestions, answer, state } = harness();
    choice.retarget(LOCAL);
    choice.draft(SHORT);
    await settle();
    const start = choice.resolve();
    catalogs.set("local", catalog({ automaticSuggestions: false }));
    choice.retarget(LOCAL);
    await settle();
    expect(suggestions[0]?.signal.aborted).toBe(true);
    await answer(applies("spec-driven"));
    await expect(start).resolves.toEqual({ workflow: null });
    expect(state()).toMatchObject({ status: "ready", workflow: null });
    catalogs.set("local", catalog({ automaticSuggestions: true }));
    choice.retarget(LOCAL);
    await settle();
    expect(suggestions.map((s) => s.prompt)).toEqual([SHORT, SHORT]);
  });

  it("judges restored text on Start after discarding its earlier answer", async () => {
    const { choice, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    choice.draft(SHORT);
    await settle();
    choice.draft("a different task");
    await answer(applies("spec-driven"));
    choice.draft(SHORT);
    const start = choice.resolve();
    expect(suggestions.map((s) => s.prompt)).toEqual([SHORT, SHORT]);
    await answer(applies("basic-task"));
    await expect(start).resolves.toEqual({ workflow: "basic-task" });
  });

  it("keeps sampling after an edit and undo during an unresolved request", async () => {
    const { choice, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    choice.draft(SHORT);
    await settle();
    choice.draft(DRAFT);
    await settle();
    choice.draft(SHORT);
    await answer({ applies: false, workflow: null, error: null });
    choice.draft("a different task");
    await settle();
    expect(suggestions.map((s) => s.prompt)).toEqual([SHORT, "a different task"]);
  });

  it.each([
    null,
    "basic-task",
  ])("keeps a settled choice (%s) through edits, blur and Start", async (workflow) => {
    const { choice, answer, suggestions } = harness();
    choice.retarget(LOCAL);
    choice.draft(SHORT);
    await settle();
    await answer(applies(workflow));
    choice.draft(DRAFT);
    await settle();
    choice.flush();
    await expect(choice.resolve()).resolves.toEqual({ workflow });
    expect(suggestions).toHaveLength(1);
    choice.draft("");
    choice.draft("a fresh draft");
    await settle();
    expect(suggestions).toHaveLength(2);
  });

  it("discards an answer for replaced text and lets Start supersede a pending sample", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    choice.draft(SHORT);
    await settle();
    choice.draft("new task");
    await answer(applies("spec-driven"));
    expect(state().workflow).toBeNull();
    await settle();
    expect(suggestions[1]?.prompt).toBe("new task");
    choice.draft("new task with final detail");
    const start = choice.resolve();
    expect(suggestions[1]?.signal.aborted).toBe(true);
    expect(suggestions[2]?.prompt).toBe("new task with final detail");
    await answer(applies("basic-task"));
    await expect(start).resolves.toEqual({ workflow: "basic-task" });
  });

  it("explicitly reconsiders a manual pick using the latest, even short, prompt", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();
    await answer(applies("basic-task"));
    choice.pick("spec-driven");
    choice.draft(SHORT);
    choice.claim();

    expect(choice.canRefresh).toBe(true);
    choice.refresh();
    expect(suggestions).toHaveLength(2);
    expect(suggestions[1]).toMatchObject({ prompt: SHORT, userInitiated: true });
    expect(state()).toMatchObject({ workflow: "spec-driven", status: "suggesting" });
    expect(choice.canRefresh).toBe(false);
    choice.refresh();
    expect(suggestions).toHaveLength(2);
    await answer(applies("basic-task"));
    expect(state()).toMatchObject({ workflow: "basic-task", status: "ready" });
    choice.release();
    choice.flush();
    await settle();
    expect(suggestions).toHaveLength(2);
  });

  it("retries a failed suggestion but never overwrites a later pick", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(SHORT);
    choice.refresh();
    await answer({ applies: false, workflow: null, error: "Unavailable" });
    expect(state().problem).toContain("Unavailable");

    choice.refresh();
    expect(state().problem).toBeNull();
    choice.pick("spec-driven");
    expect(suggestions[1]?.signal.aborted).toBe(true);
    await answer(applies("basic-task"));
    expect(state().workflow).toBe("spec-driven");

    await expect(choice.resolve()).resolves.toEqual({ workflow: "spec-driven" });
    expect(suggestions).toHaveLength(2);
  });

  it("cannot refresh without a prompt, an online host, or a loaded startable catalog", async () => {
    const { choice, suggestions, catalogs } = harness();
    choice.draft(SHORT);
    choice.retarget(LOCAL);
    expect(choice.canRefresh).toBe(false);
    choice.refresh();
    await vi.advanceTimersByTimeAsync(0);
    choice.draft("");
    expect(choice.canRefresh).toBe(false);
    choice.refresh();
    choice.draft(SHORT);
    choice.retarget(null);
    expect(choice.canRefresh).toBe(false);
    choice.refresh();
    catalogs.set("remote", catalog({ workflows: [] }));
    choice.retarget(REMOTE);
    await vi.advanceTimersByTimeAsync(0);
    expect(choice.canRefresh).toBe(false);
    choice.refresh();
    expect(suggestions).toEqual([]);
  });

  it("asks at once when focus leaves a draft worth judging", async () => {
    const { choice, suggestions } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);

    choice.draft(DRAFT);
    choice.flush();

    expect(suggestions).toHaveLength(1);
  });

  it("leaves the value alone below the threshold and shows why a suggestion failed", async () => {
    const { choice, state, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();

    await answer({
      applies: false,
      workflow: null,
      error: "The decision exceeded its time budget.",
    });

    expect(state()).toMatchObject({
      workflow: null,
      status: "ready",
      problem: "Workflow suggestion failed: The decision exceeded its time budget.",
    });
  });

  it("ignores a suggestion the catalog doesn't offer as startable", async () => {
    const { choice, state, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();

    await answer(applies("broken"));

    expect(state().workflow).toBeNull();
  });

  it("never lets a suggestion land over the user's pick", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();

    choice.pick("spec-driven");
    expect(suggestions[0]?.signal.aborted).toBe(true);
    await answer(applies("basic-task"));
    expect(state()).toMatchObject({ workflow: "spec-driven", status: "ready" });

    choice.pick(null);
    choice.draft(`${DRAFT} again`);
    await settle();
    expect(suggestions).toHaveLength(1);
    expect(state().workflow).toBeNull();
  });

  it("asks and applies nothing while the user is on the field", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.claim();
    await settle();
    expect(suggestions).toEqual([]);

    choice.release();
    await settle();
    expect(suggestions).toHaveLength(1);
    choice.claim();
    await answer(applies("basic-task"));
    expect(state()).toMatchObject({ workflow: null, status: "ready" });
  });

  it("a start waits for the suggestion on its way and runs what it applies", async () => {
    const { choice, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();

    const start = choice.resolve();
    await answer(applies("basic-task"));

    await expect(start).resolves.toEqual({ workflow: "basic-task" });
    expect(suggestions).toHaveLength(1);
  });

  it("refuses a start whose pending suggestion was retired on disconnect", async () => {
    const { choice, answer } = harness();
    choice.retarget(LOCAL);
    choice.draft(SHORT);
    await settle();
    const start = choice.resolve();
    choice.retarget(null);
    await answer(applies("basic-task"));
    await expect(start).resolves.toBeNull();
  });

  it("a start asks about a draft of any length that no suggestion has judged", async () => {
    const { choice, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(SHORT);

    const first = choice.resolve();
    expect(suggestions.map(({ prompt, userInitiated }) => [prompt, userInitiated])).toEqual([
      [SHORT, false],
    ]);
    await answer({ applies: false, workflow: null, error: null });
    await expect(first).resolves.toEqual({ workflow: null });

    // The same draft is not asked about twice; an edited one is, and the older answer no longer counts.
    await expect(choice.resolve()).resolves.toEqual({ workflow: null });
    choice.draft(DRAFT);
    const second = choice.resolve();
    expect(suggestions).toHaveLength(2);
    await answer(applies("spec-driven"));
    await expect(second).resolves.toEqual({ workflow: "spec-driven" });
  });

  it("a start is refused when its suggestion fails, and asks nothing with no prompt", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    await expect(choice.resolve()).resolves.toEqual({ workflow: null });
    expect(suggestions).toHaveLength(0);

    choice.draft(SHORT);
    const start = choice.resolve();
    await answer({ applies: false, workflow: null, error: "Unavailable" });

    await expect(start).resolves.toBeNull();
    expect(state().problem).toContain("Unavailable");

    // Pressing Start again asks again, and an earlier draft's failure never refuses a start that asks nothing.
    const again = choice.resolve();
    expect(suggestions).toHaveLength(2);
    expect(state().problem).toBeNull();
    await answer({ applies: false, workflow: null, error: "Unavailable" });
    await expect(again).resolves.toBeNull();
    choice.draft("");
    await expect(choice.resolve()).resolves.toEqual({ workflow: null });
    expect(suggestions).toHaveLength(2);
  });

  it("re-reads a moved target without asking again, keeping only a value it still offers", async () => {
    const { choice, state, suggestions, answer, catalogs } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();
    await answer(applies("basic-task"));

    choice.retarget(REMOTE);
    await vi.advanceTimersByTimeAsync(0);
    expect(state().workflow).toBeNull();

    choice.pick("remote-only");
    catalogs.set(
      "local",
      catalog({ workflows: [{ id: "remote-only", description: "", error: null, roles: [] }] }),
    );
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    expect(state().workflow).toBe("remote-only");
    choice.flush();
    expect(suggestions).toHaveLength(1);
  });

  it("waits out an unreachable host without asking again or losing the applied suggestion", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();
    await answer(applies("basic-task"));

    choice.retarget(null);
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);

    expect(suggestions).toHaveLength(1);
    expect(state()).toMatchObject({ workflow: "basic-task", status: "ready" });
  });

  it("uses the latest draft when a requested sample is waiting on the catalog", async () => {
    const { choice, suggestions } = harness();
    choice.retarget(LOCAL);
    choice.draft(DRAFT);
    choice.flush();
    choice.draft(SHORT);
    await vi.advanceTimersByTimeAsync(0);
    expect(suggestions).toMatchObject([{ prompt: SHORT }]);
  });

  it("keeps a suggested workflow the new provider offers without requesting another suggestion", async () => {
    const { choice, state, suggestions, answer } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();
    await answer(applies("basic-task"));

    choice.retarget({ ...LOCAL, providerId: "another-acp" });
    await settle();

    expect(state().workflow).toBe("basic-task");
    await expect(choice.resolve()).resolves.toEqual({ workflow: "basic-task" });
    expect(suggestions).toHaveLength(1);
  });

  it("re-reads for another provider and drops a workflow that provider can't run", async () => {
    const { choice, state, catalogs } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.pick("spec-driven");
    catalogs.set(
      "local/claude",
      catalog({
        workflows: [{ id: "spec-driven", description: "", error: "runs in a terminal", roles: [] }],
      }),
    );

    choice.retarget({ ...LOCAL, providerId: "claude" });
    await vi.advanceTimersByTimeAsync(0);

    expect(state().options.map((option) => option.error)).toEqual(["runs in a terminal"]);
    expect(state().workflow).toBeNull();
  });

  it("keeps what it read, and the pick, when a re-read fails", async () => {
    const { choice, state, catalogs } = harness();
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.pick("basic-task");

    catalogs.delete("local");
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);

    expect(state()).toMatchObject({
      workflow: "basic-task",
      problem: "Couldn't list workflows: offline",
      status: "ready",
    });
    expect(state().options).toHaveLength(3);
  });

  it("owes the next draft its own suggestion once this one is submitted", async () => {
    const { choice, state, suggestions, answer, catalogs } = harness();
    catalogs.set("local", catalog({ default: "spec-driven" }));
    choice.retarget(LOCAL);
    await vi.advanceTimersByTimeAsync(0);
    choice.draft(DRAFT);
    choice.flush();
    await answer(applies("basic-task"));

    choice.reset();
    expect(state().workflow).toBe("spec-driven");
    choice.draft(DRAFT);
    choice.flush();

    expect(suggestions).toHaveLength(2);
  });
});
