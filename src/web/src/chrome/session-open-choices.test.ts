import { describe, expect, it } from "vitest";
import { opensFolder, sessionOpenChoices } from "./session-open-choices";

const known = {
  folder: { path: "/src/monorepo", branch: "work" },
  branches: ["main", "release/2.1", "docs/workflow"],
};
const values = (typed: string): string[] =>
  sessionOpenChoices(known, typed).map((choice) => choice.value);

describe("sessionOpenChoices", () => {
  it("lists the folder first, with its branch, before anything is typed", () => {
    expect(sessionOpenChoices(known, "")).toEqual([
      { value: "/src/monorepo", note: "Folder, on work" },
      { value: "main", note: null },
      { value: "release/2.1", note: null },
      { value: "docs/workflow", note: null },
    ]);
  });

  it("finds the folder by its path and by the branch checked out there", () => {
    expect(values("mono")).toEqual(["/src/monorepo"]);
    expect(values("WORK")).toEqual(["/src/monorepo", "docs/workflow"]);
    expect(values("work")).toEqual(["/src/monorepo", "docs/workflow"]);
    expect(values("release")).toEqual(["release/2.1"]);
  });

  it("leaves out what is already typed in full", () => {
    expect(values("main")).toEqual([]);
    expect(values(" /src/monorepo ")).toEqual([]);
  });

  it("names a folder with no branch plainly", () => {
    const detached = { ...known, folder: { path: "/src/monorepo", branch: null } };
    expect(sessionOpenChoices(detached, "mono")).toEqual([
      { value: "/src/monorepo", note: "Folder" },
    ]);
  });

  it("lists nothing until the repo has answered", () => {
    expect(sessionOpenChoices(null, "")).toEqual([]);
  });
});

describe("opensFolder", () => {
  it("is the folder only when its whole path is typed", () => {
    expect(opensFolder(known, " /src/monorepo ")).toBe(true);
    expect(opensFolder(known, "/src/monorepo/")).toBe(true);
    expect(opensFolder(known, "work")).toBe(false);
    expect(opensFolder(null, "/src/monorepo")).toBe(false);
  });
});
