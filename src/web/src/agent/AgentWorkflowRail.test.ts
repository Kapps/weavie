import { describe, expect, it } from "vitest";
import type { AgentWorkflowVisitRow } from "../bridge";
import type { AgentTranscriptEntry, AgentTranscriptSnapshot } from "./AgentPaneTranscriptTypes";
import { emptyTranscript } from "./AgentTranscriptSnapshot";
import { composeRail, foldableStages } from "./AgentWorkflowRail";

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

  it("folds a stage to its row and shows an opened one's rows on its panel", () => {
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
    expect(opened.entries.filter((entry) => entry.railPanel).map((entry) => entry.id)).toEqual([
      "change work",
      "change reply",
    ]);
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
    ]);
    const opened = composeRail(transcript, view(["r/2"], ["r/2"], elsewhere));
    expect(shown(opened)).toEqual(["review:opened:0", "kickoff work", "approval", "after"]);
    expect(opened.entries[1]!.railPanel).toBe(true);
  });

  it("keeps each drawn row's identity while it is drawn the same way", () => {
    const first = composeRail(main, view(["r/1"], ["r/1"]));
    const again = composeRail(main, view(["r/1"], ["r/1"]));
    expect(again.entries).toEqual(first.entries);
    for (const [index, entry] of again.entries.entries()) expect(entry).toBe(first.entries[index]);
  });
});
