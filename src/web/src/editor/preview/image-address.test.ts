import { describe, expect, it } from "vitest";
import { isWorkspaceAddress, srcsetCandidates, workspaceImagePath } from "./image-address";

const path = (address: string) => workspaceImagePath(address, "/repo/docs/guide.md", "/repo");

describe("workspace image addresses", () => {
  it("leaves addresses the browser loads to the browser", () => {
    expect(isWorkspaceAddress("https://example.com/a.png")).toBe(false);
    expect(isWorkspaceAddress("data:image/png;base64,AAAA")).toBe(false);
    expect(isWorkspaceAddress("//example.com/a.png")).toBe(false);
    expect(isWorkspaceAddress("images/a.png")).toBe(true);
  });

  it.each([
    ["images/app.png", "/repo/docs/images/app.png"],
    ["./images/app.png", "/repo/docs/images/app.png"],
    ["../assets/app.png", "/repo/assets/app.png"],
    ["images/my%20shot.png?raw=true#top", "/repo/docs/images/my shot.png"],
    ["images/my shot.png", "/repo/docs/images/my shot.png"],
    ["images/100%.png", "/repo/docs/images/100%.png"],
    ["/docs/images/app.png", "/repo/docs/images/app.png"],
    ["/tmp/shot.png", "/repo/tmp/shot.png"],
    ["/docs/../images/app.png", "/repo/images/app.png"],
    ["images//app.png", "/repo/docs/images/app.png"],
    ["/docs//images/app.png", "/repo/docs/images/app.png"],
    ["/../art/img.png", "/repo/art/img.png"],
    ["../../../art/img.png", "/repo/art/img.png"],
    ["\\tmp.png", "/repo/docs/tmp.png"],
  ])("reads %s as %s", (address, file) => {
    expect(path(address)).toBe(file);
  });

  it("names no file until the workspace root is known", () => {
    expect(workspaceImagePath("/docs/app.png", "/repo/README.md", null)).toBeNull();
    expect(workspaceImagePath("../../x.png", "/repo/d/a.md", null)).toBeNull();
  });

  it("clamps backslash segments at the root, and resolves beside a document outside it", () => {
    expect(workspaceImagePath("..%5C..%5Cx.png", "C:/repo/d/a.md", "C:/repo")).toBe(
      "C:/repo/x.png",
    );
    expect(workspaceImagePath("../x.png", "/notes/d/a.md", "/repo")).toBe("/notes/x.png");
  });

  it("splits a srcset as HTML does, keeping commas inside an address", () => {
    expect(srcsetCandidates("a.png 1x, dir/a,b.png 2x")).toEqual([
      ["a.png", "1x"],
      ["dir/a,b.png", "2x"],
    ]);
    expect(srcsetCandidates("a.png 1x,b.png 2x")).toEqual([
      ["a.png", "1x"],
      ["b.png", "2x"],
    ]);
    expect(srcsetCandidates("data:image/png;base64,AA 480w, b.png")).toEqual([
      ["data:image/png;base64,AA", "480w"],
      ["b.png"],
    ]);
  });
});
