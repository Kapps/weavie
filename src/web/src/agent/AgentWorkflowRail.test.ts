import { describe, expect, it } from "vitest";
import type { AgentWorkflowVisitRow } from "../bridge";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { emptyTranscript } from "./AgentTranscriptSnapshot";
import { composeRail, foldableStages } from "./AgentWorkflowRail";
import { headline } from "./AgentWorkflowRailSteps";

const row = (id: string, fields: Partial<AgentTranscriptEntry> = {}): AgentTranscriptEntry => ({
  actionMessage: null,
  detailCount: 0,
  details: [],
  id,
  kind: "message",
  label: "Agent",
  status: null,
  streaming: false,
  summary: null,
  text: id,
  tone: "assistant",
  ...fields,
});

const visit = (id: number, fields: Partial<AgentWorkflowVisitRow> = {}): AgentWorkflowVisitRow => ({
  run: "r",
  id,
  parent: 0,
  stage: `s${id}`,
  kind: "work",
  task: 0,
  item: "",
  pass: 1,
  state: "done",
  summary: "",
  reason: "",
  role: null,
  ownConversation: false,
  startedAtMs: 0,
  endedAtMs: null,
  attempts: 0,
  ...fields,
});

const stage = (row_: AgentWorkflowVisitRow) =>
  row(`visit:r/${row_.id}`, { kind: "stage", label: row_.stage, workflowVisit: row_ });

const snapshot = (
  entries: AgentTranscriptEntry[],
  pendingRowIndexes: number[] = [],
): AgentTranscriptSnapshot => ({
  ...emptyTranscript,
  entries,
  entryIndexes: new Map(entries.map((entry, index) => [entry.id, index])),
  pendingRowIndexes,
});

const view = (
  folded: string[],
  opened: string[] = [],
  conversation: AgentTranscriptSnapshot | null = null,
) => ({
  folded: new Set(folded),
  opened: new Set(opened),
  conversation: () => conversation,
  journal: {
    positions: new Map<string, number>(),
    resolutions: new Map<string, number>(),
    runEnds: new Map<string, number>(),
  },
});

const shown = (composed: AgentTranscriptSnapshot) =>
  composed.entries.map((entry) =>
    entry.kind === "stage" ? `${entry.label}:${entry.railState}:${entry.railDepth}` : entry.id,
  );

describe("foldableStages", () => {
  it("folds a finished stage once a later one has started, and every finished one once the run ended", () => {
    const entries = [
      stage(visit(1)),
      stage(visit(2, { state: "asking" })),
      stage(visit(3, { state: "running" })),
    ];
    expect([...foldableStages(entries)]).toEqual(["r/1"]);

    const ended = row("run:r", {
      kind: "run",
      workflowRun: {
        id: "r",
        workflow: "w",
        state: "done",
        startedAtMs: 0,
        endedAtMs: 1,
        prompt: "",
        images: [],
      },
    });
    expect([...foldableStages([ended, stage(visit(1)), stage(visit(2))])]).toEqual(["r/1", "r/2"]);
  });

  it("folds a finished stage once a group after it starts deciding its if, and a group only once a stage after it starts", () => {
    const entries = [
      stage(visit(1)),
      stage(visit(2, { kind: "group", stage: "reviewed", state: "asking" })),
    ];
    expect([...foldableStages(entries)]).toEqual(["r/1"]);

    const group = [
      stage(visit(1, { kind: "group", stage: "reviewed" })),
      stage(visit(2, { parent: 1, stage: "review" })),
    ];
    expect([...foldableStages(group)]).toEqual([]);
    expect([
      ...foldableStages([...group, stage(visit(3, { stage: "ship", state: "running" }))]),
    ]).toEqual(["r/1", "r/2"]);
  });

  it("folds a group's last stage once the group asks after it, and the decision once a stage starts", () => {
    const asking = [
      stage(visit(1, { kind: "group", stage: "reviewed", state: "asking" })),
      stage(visit(2, { parent: 1, stage: "review" })),
      row("review work", { visit: "r/2" }),
      row("question", { visit: "r/1" }),
    ];
    expect([...foldableStages(asking)]).toEqual(["r/2"]);

    // Answered, it stays open for the rest of the turn that relayed the answer.
    const group = visit(1, { kind: "group", stage: "reviewed", reason: "you answered approve" });
    const answered = [stage(group), ...asking.slice(1)];
    expect([...foldableStages(answered)]).toEqual(["r/2"]);
    const next = stage(visit(3, { stage: "ship", state: "running" }));
    expect([...foldableStages([...answered, next])]).toEqual(["r/1", "r/2", "r/1#1"]);
  });

  it("never folds a skipped stage, which has nothing to open", () => {
    const skipped = stage(visit(1, { state: "skipped" }));
    expect([...foldableStages([skipped, stage(visit(2, { state: "running" }))])]).toEqual([]);
  });

  it("folds a skipped stage that holds the question and answer that skipped it", () => {
    const entries = [
      stage(visit(1, { state: "skipped" })),
      row("question", { visit: "r/1" }),
      stage(visit(2, { state: "running" })),
    ];
    expect([...foldableStages(entries)]).toEqual(["r/1"]);
  });
});

describe("composeRail", () => {
  const main = snapshot([
    row("prompt", { tone: "user", label: "You" }),
    stage(visit(1)),
    row("change work", { visit: "r/1" }),
    row("change reply", { visit: "r/1" }),
    stage(visit(2, { state: "running" })),
    row("address work", { visit: "r/2" }),
  ]);

  it("leaves a transcript with no run as it is", () => {
    const plain = snapshot([row("a")]);
    expect(composeRail(plain, view([]))).toBe(plain);
  });

  it("folds a stage to its row and frames an opened one's rows and the working stage's", () => {
    expect(shown(composeRail(main, view(["r/1"])))).toEqual([
      "prompt",
      "s1:folded:0",
      "s2:live:0",
      "address work",
    ]);

    const opened = composeRail(main, view(["r/1"], ["r/1"]));
    expect(shown(opened)).toEqual([
      "prompt",
      "s1:opened:0",
      "change work",
      "change reply",
      "s2:live:0",
      "address work",
    ]);
    expect(opened.entries.map((entry) => entry.railFrame ?? null)).toEqual([
      null,
      { head: "visit:r/1", tone: "past" },
      { head: "visit:r/1", tone: "past" },
      { head: "visit:r/1", tone: "past" },
      { head: "visit:r/2", tone: "live" },
      { head: "visit:r/2", tone: "live" },
    ]);
    expect(opened.entries.map((entry) => entry.railFold ?? null)).toEqual([
      null,
      "r/1",
      null,
      null,
      null,
      null,
    ]);
  });

  it("gives a stage with nothing to show no fold, and frames the working stage by what it waits on", () => {
    const empty = composeRail(
      snapshot([stage(visit(1)), stage(visit(2, { state: "asking" }))]),
      view(["r/1"]),
    );
    expect(shown(empty)).toEqual(["s1:folded:0", "s2:live:0"]);
    expect(empty.entries[0]!.railFold).toBeUndefined();
    expect(empty.entries[1]!.railFrame).toEqual({ head: "visit:r/2", tone: "asking" });
  });

  it("draws a group as a label over its steps, its own rows as a decision step inside it", () => {
    const group = visit(1, {
      kind: "group",
      stage: "reviewed",
      state: "running",
      reason: "you answered yes",
    });
    const entries = [
      stage(group),
      row("question", { visit: "r/1" }),
      row("answer", { visit: "r/1", tone: "user" }),
      stage(visit(2, { parent: 1, stage: "review", state: "running" })),
      row("review work", { visit: "r/2" }),
    ];
    expect([...foldableStages(entries)]).toEqual(["r/1#1"]);
    const folded = composeRail(snapshot(entries), view(["r/1#1"]));
    expect(shown(folded)).toEqual([
      "reviewed:live:0",
      "reviewed:folded:1",
      "review:live:1",
      "review work",
    ]);
    expect(folded.entries[0]).toMatchObject({ railLabel: true });
    expect(folded.entries[0]!.railFrame).toBeUndefined();
    expect(folded.entries[1]).toMatchObject({
      id: "visit:r/1#1",
      railDecision: true,
      railFold: "r/1#1",
      railAnswer: "you answered yes",
    });

    const opened = composeRail(snapshot(entries), view(["r/1#1"], ["r/1#1"]));
    expect(shown(opened)).toEqual([
      "reviewed:live:0",
      "reviewed:opened:1",
      "question",
      "answer",
      "review:live:1",
      "review work",
    ]);
    expect(opened.entries[2]!.railFrame).toEqual({ head: "visit:r/1#1", tone: "past" });

    // Still waiting on it: the decision is an open step like any other, and nothing folds it.
    const asking = [stage({ ...group, state: "asking" }), row("question", { visit: "r/1" })];
    expect([...foldableStages(asking)]).toEqual([]);
    const waiting = composeRail(snapshot(asking), view([]));
    expect(shown(waiting)).toEqual(["reviewed:live:0", "reviewed:live:1", "question"]);
    expect(waiting.entries[2]!.railFrame).toEqual({ head: "visit:r/1#1", tone: "past" });
    expect(waiting.entries[1]!.railAnswer).toBe("");

    // The group's one recorded answer is its latest decision's, so an earlier step shows none.
    const twice = composeRail(
      snapshot([
        stage({ ...group, state: "done", reason: "you answered approve" }),
        row("if question", { visit: "r/1" }),
        stage(visit(2, { parent: 1, stage: "review" })),
        row("then question", { visit: "r/1" }),
      ]),
      view([]),
    );
    expect(
      twice.entries.filter((entry) => entry.railDecision).map((entry) => entry.railAnswer),
    ).toEqual(["", "you answered approve"]);
  });

  it("marks a stage that holds nothing, whether or not it may fold", () => {
    const list = visit(1, { kind: "list", stage: "propose" });
    const empty = composeRail(
      snapshot([stage(list), stage(visit(2, { state: "running" }))]),
      view([]),
    );
    expect(empty.entries[0]).toMatchObject({ railEmpty: true, railState: "open" });
    const held = composeRail(
      snapshot([stage(list), stage(visit(2, { parent: 1, kind: "task" }))]),
      view([]),
    );
    expect(held.entries[0]!.railEmpty).toBeUndefined();
    expect(held.entries[0]!.railFold).toBeUndefined();
  });

  it("draws a BTW card asked just before a stage inside that stage", () => {
    const early = snapshot([
      stage(visit(1)),
      row("btw", { kind: "aside", visit: "r/2" }),
      stage(visit(2, { state: "running" })),
      row("work", { visit: "r/2" }),
    ]);
    expect(shown(composeRail(early, view(["r/1"])))).toEqual([
      "s1:folded:0",
      "s2:live:0",
      "btw",
      "work",
    ]);
  });

  it("keeps a BTW card in a live stage's frame reading its live state", () => {
    let status: string | null = "thinking";
    const card = row("btw", { kind: "aside", visit: "r/1" });
    Object.defineProperty(card, "status", { enumerable: true, get: () => status });
    const entries = snapshot([stage(visit(1, { state: "running" })), card]);
    const drawn = composeRail(entries, view([])).entries[1]!;
    expect(drawn.railFrame).toEqual({ head: "visit:r/1", tone: "live" });
    status = null;
    expect(drawn.status).toBeNull();
    expect(composeRail(entries, view([])).entries[1]!.status).toBeNull();
  });

  it("folds nothing when folding is off", () => {
    expect(shown(composeRail(main, view([])))).toEqual([
      "prompt",
      "s1:open:0",
      "change work",
      "change reply",
      "s2:live:0",
      "address work",
    ]);
  });

  it("indents a group's stages and folds them with it", () => {
    const nested = snapshot([
      stage(visit(1, { kind: "group", stage: "reviewed" })),
      stage(visit(2, { parent: 1, stage: "review" })),
      row("review work", { visit: "r/2" }),
      stage(visit(3, { parent: 1, stage: "address", state: "running" })),
      row("address work", { visit: "r/3" }),
    ]);
    expect(shown(composeRail(nested, view(["r/2"])))).toEqual([
      "reviewed:open:0",
      "review:folded:1",
      "address:live:1",
      "address work",
    ]);
    expect(shown(composeRail(nested, view(["r/1", "r/2"])))).toEqual(["reviewed:folded:0"]);
  });

  it("carries only pending controls out of a folded parent group", () => {
    const entries = [
      stage(visit(1, { kind: "group" })),
      stage(visit(2, { parent: 1 })),
      row("work", { visit: "r/2" }),
      stage(visit(3, { state: "running" })),
      row("question", { kind: "request", visit: "r/2", status: "pending" }),
    ];
    const folded = composeRail(snapshot(entries, [4]), view(["r/1"]));
    expect(shown(folded)).toEqual(["s1:folded:0", "s3:live:0", "question"]);
    expect(folded.pendingRowIndexes).toEqual([2]);
  });

  it("brings in a stage's own conversation while it works, and while opened once folded", () => {
    const review = visit(2, { ownConversation: true, state: "running", stage: "review" });
    const elsewhere = snapshot(
      [
        row("kickoff work", { visit: "r/2" }),
        row("approval", { visit: "r/2", kind: "request" }),
        row("other visit", { visit: "r/9" }),
      ],
      [1],
    );
    const live = composeRail(
      snapshot([stage(visit(1)), stage(review), row("after")]),
      view([], [], elsewhere),
    );
    expect(shown(live)).toEqual([
      "s1:open:0",
      "review:live:0",
      "kickoff work",
      "approval",
      "after",
    ]);
    expect(live.pendingRowIndexes).toEqual([3]);
    expect(live.entryIndexes.get("after")).toBe(4);

    const finished = { ...review, state: "done" as const };
    const transcript = snapshot([stage(finished), row("after")]);
    expect(shown(composeRail(transcript, view(["r/2"], [], elsewhere)))).toEqual([
      "review:folded:0",
      "after",
      "approval",
    ]);
    const opened = composeRail(transcript, view(["r/2"], ["r/2"], elsewhere));
    expect(shown(opened)).toEqual(["review:opened:0", "kickoff work", "approval", "after"]);
    expect(opened.entries[1]!.railFrame).toEqual({ head: "visit:r/2", tone: "past" });
  });

  it("keeps each drawn row's identity while it is drawn the same way", () => {
    const first = composeRail(main, view(["r/1"], ["r/1"]));
    const again = composeRail(main, view(["r/1"], ["r/1"]));
    expect(again.entries).toEqual(first.entries);
    for (const [index, entry] of again.entries.entries()) expect(entry).toBe(first.entries[index]);
  });
});

describe("headline", () => {
  it("is the first sentence of the first line, and never cuts at an abbreviation or a version", () => {
    expect(headline("Committed it. Tests pass.\nMore.")).toBe("Committed it.");
    expect(headline("Fixed e.g. the toast. Done.")).toBe("Fixed e.g. the toast.");
    expect(headline("Read v1. 2 of the spec")).toBe("Read v1. 2 of the spec");
  });
});
