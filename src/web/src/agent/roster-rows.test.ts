import { describe, expect, it } from "vitest";
import { rosterRows } from "./roster-rows";

const row = (key: string, running: boolean) => ({ key, running });

describe("roster rows", () => {
  it("lists running rows first, keeping tasks and scripts in order within each half", () => {
    const keys = rosterRows(
      [row("task:t", true), row("task:u", false)],
      [row("script:armed", false), row("script:run", true)],
    ).map((entry) => entry.key);
    expect(keys).toEqual(["task:t", "script:run", "task:u", "script:armed"]);
  });
});
