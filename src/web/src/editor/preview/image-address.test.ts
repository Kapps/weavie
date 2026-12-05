import { describe, expect, it } from "vitest";
import { isWorkspaceAddress, workspaceImagePath } from "./image-address";

const path = (address: string) => workspaceImagePath(address, "/repo/docs/guide.md", "/repo");

describe("workspace image addresses", () => {
  it("leaves addresses the browser loads to the browser", () => {
    expect(isWorkspaceAddress("https://example.com/a.png")).toBe(false);
    expect(isWorkspaceAddress("data:image/png;base64,AAAA")).toBe(false);
    expect(isWorkspaceAddress("//example.com/a.png")).toBe(false);
    expect(isWorkspaceAddress("images/a.png")).toBe(true);
    expect(isWorkspaceAddress("C:\\repo\\a.png")).toBe(true);
  });

  it("resolves a relative address against the document's folder", () => {
    expect(path("images/app.png")).toBe("/repo/docs/images/app.png");
    expect(path("./images/app.png")).toBe("/repo/docs/images/app.png");
    expect(path("../assets/app.png")).toBe("/repo/assets/app.png");
    expect(workspaceImagePath("a.png", "C:\\repo\\README.md", null)).toBe("C:\\repo/a.png");
  });

  it("decodes the address and drops its query and fragment", () => {
    expect(path("images/my%20shot.png?raw=true#top")).toBe("/repo/docs/images/my shot.png");
    expect(path("images/my shot.png")).toBe("/repo/docs/images/my shot.png");
    expect(path("images/100%.png")).toBe("/repo/docs/images/100%.png");
  });

  it("reads a leading slash as the workspace root, and keeps a path already under it", () => {
    expect(path("/docs/images/app.png")).toBe("/repo/docs/images/app.png");
    expect(path("/repo/temp/shot.png")).toBe("/repo/temp/shot.png");
    expect(workspaceImagePath("/docs/app.png", "/repo/README.md", null)).toBeNull();
  });

  it("keeps a drive path as written", () => {
    expect(path("C:/shots/a.png")).toBe("C:/shots/a.png");
  });
});
