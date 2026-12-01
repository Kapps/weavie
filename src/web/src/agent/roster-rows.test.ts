import { describe, expect, it } from "vitest";
import { rosterRows } from "./roster-rows";

const row = (key: string, running: boolean) => ({ key, running, pending: false });

describe("roster rows", () => {
  it("lists running rows first, keeping subagents, tasks and scripts in order within each half", () => {
    const keys = rosterRows(
      [row("subagent:a", false), row("subagent:b", true)],
      [row("task:t", true), row("task:u", false)],
      [row("script:armed", false), row("script:run", true)],
    ).map((entry) => entry.key);
    expect(keys).toEqual([
      "subagent:b",
      "task:t",
      "script:run",
      "subagent:a",
      "task:u",
      "script:armed",
    ]);
  });
});
