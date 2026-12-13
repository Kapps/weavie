import { describe, expect, it } from "vitest";
import {
  basename,
  canonicalFsPath,
  collapseDotSegments,
  displayPath,
  isOutsideWorkspace,
  isUnderRoot,
  normalizePath,
  repoRelativePath,
  samePath,
  uriHostPath,
} from "./fs-path";

describe("canonicalFsPath", () => {
  it("lowercases an uppercase drive letter, leaving the rest untouched", () => {
    expect(canonicalFsPath("C:/Users/Foo.ts")).toBe("c:/Users/Foo.ts");
    expect(canonicalFsPath("D:\\src\\Bar.ts")).toBe("d:\\src\\Bar.ts");
  });

  it("leaves an already-lowercase drive and non-drive paths unchanged", () => {
    expect(canonicalFsPath("c:/users/foo.ts")).toBe("c:/users/foo.ts");
    expect(canonicalFsPath("/usr/local/foo.ts")).toBe("/usr/local/foo.ts");
  });

  it("only touches the leading drive colon, not a later colon", () => {
    // A line:col-looking suffix has its own colon that must survive.
    expect(canonicalFsPath("C:/a/b:42")).toBe("c:/a/b:42");
  });
});

describe("uriHostPath", () => {
  it("passes a POSIX path through untouched, whatever the client OS", () => {
    // The regression: .fsPath on a Windows browser turns this into \home\user\a.ts, which a Linux host
    // can't resolve. uriHostPath must be client-platform-independent.
    expect(uriHostPath({ authority: "", path: "/home/user/a.ts" })).toBe("/home/user/a.ts");
  });

  it("renders a drive path without the URI's leading slash, lowercasing the drive", () => {
    expect(uriHostPath({ authority: "", path: "/C:/Users/foo.ts" })).toBe("c:/Users/foo.ts");
    expect(uriHostPath({ authority: "", path: "/c:/users/foo.ts" })).toBe("c:/users/foo.ts");
  });

  it("renders a drive root as c:/ (a bare c: would be drive-relative on Windows)", () => {
    expect(uriHostPath({ authority: "", path: "/C:" })).toBe("c:/");
  });

  it("keeps a UNC authority", () => {
    expect(uriHostPath({ authority: "server", path: "/share/foo.ts" })).toBe(
      "//server/share/foo.ts",
    );
  });

  it("preserves a literal backslash in a POSIX filename", () => {
    expect(uriHostPath({ authority: "", path: "/home/user/weird\\name.ts" })).toBe(
      "/home/user/weird\\name.ts",
    );
  });
});

describe("normalizePath", () => {
  it("unifies separators and folds case", () => {
    expect(normalizePath("C:\\Src\\Foo.TS")).toBe("c:/src/foo.ts");
  });

  it("keeps the exact spelling of POSIX paths including /mnt/<drive>", () => {
    expect(normalizePath("/mnt/c/Users/Foo")).toBe("/mnt/c/Users/Foo");
  });

  it("drops a trailing slash", () => {
    expect(normalizePath("C:/foo/")).toBe("c:/foo");
    expect(normalizePath("C:\\foo\\")).toBe("c:/foo");
  });
});

describe("basename", () => {
  it("returns the final segment for posix and windows paths", () => {
    expect(basename("/home/user/proj/app.ts")).toBe("app.ts");
    expect(basename("C:\\src\\Foo.cs")).toBe("Foo.cs");
  });

  it("ignores a trailing slash and falls back to the input when there's no segment", () => {
    expect(basename("/home/user/proj/")).toBe("proj");
    expect(basename("app.ts")).toBe("app.ts");
  });
});

describe("repoRelativePath", () => {
  it("strips the root prefix, keeping the original separators and casing", () => {
    expect(repoRelativePath("/home/user/proj", "/home/user/proj/src/App.ts")).toBe("src/App.ts");
    expect(repoRelativePath("C:\\Proj", "C:\\Proj\\src\\App.cs")).toBe("src\\App.cs");
  });

  it("matches the prefix case- and separator-insensitively", () => {
    expect(repoRelativePath("c:/proj", "C:\\Proj\\src\\App.cs")).toBe("src\\App.cs");
  });

  it("keeps POSIX sibling directories with different casing outside the repo", () => {
    expect(repoRelativePath("/Work", "/work/app.ts")).toBe("/work/app.ts");
    expect(repoRelativePath("/work/folder\\", "/work/folder\\/app.ts")).toBe("app.ts");
  });

  it("tolerates a trailing slash on the root", () => {
    expect(repoRelativePath("/home/user/proj/", "/home/user/proj/a.ts")).toBe("a.ts");
  });

  it("returns the file name when the path is the root itself", () => {
    expect(repoRelativePath("/home/user/proj", "/home/user/proj")).toBe("proj");
  });

  it("returns the untouched path when it lies outside the root", () => {
    expect(repoRelativePath("/home/user/proj", "/tmp/scratch.ts")).toBe("/tmp/scratch.ts");
    expect(repoRelativePath("/home/user/proj", "/home/user/project/a.ts")).toBe(
      "/home/user/project/a.ts",
    );
  });
});

describe("samePath", () => {
  it("keeps different POSIX filenames distinct, including literal backslashes", () => {
    expect(samePath("/work/Release.txt", "/work/release.txt")).toBe(false);
    expect(samePath("/work/a\\b", "/work/a/b")).toBe(false);
  });

  it("folds case and separators for UNC paths", () => {
    expect(samePath("\\\\server\\Share\\File.txt", "//SERVER/share/file.txt")).toBe(true);
  });

  it("treats drive-letter case, separators, and filename case as the same file", () => {
    expect(samePath("C:\\Foo\\Bar.ts", "c:/foo/bar.ts")).toBe(true);
  });

  it("distinguishes genuinely different files", () => {
    expect(samePath("c:/foo/a.ts", "c:/foo/b.ts")).toBe(false);
  });
});

describe("isOutsideWorkspace", () => {
  it("treats a file under the root as inside", () => {
    expect(isOutsideWorkspace("/ws/src/a.ts", "/ws")).toBe(false);
    expect(isOutsideWorkspace("/ws", "/ws")).toBe(false);
  });

  it("treats a file elsewhere as outside", () => {
    expect(isOutsideWorkspace("/elsewhere/a.ts", "/ws")).toBe(true);
  });

  it("does not mistake a sibling sharing the root's prefix for a child", () => {
    expect(isOutsideWorkspace("/ws-evil/a.ts", "/ws")).toBe(true);
  });

  it("folds separators and the drive letter the way the LSP root gate does", () => {
    expect(isOutsideWorkspace("C:\\ws\\src\\a.ts", "c:/ws")).toBe(false);
  });

  it("reports unknown as inside, so nothing is flagged before the index arrives", () => {
    expect(isOutsideWorkspace("/elsewhere/a.ts", null)).toBe(false);
  });
});

describe("isUnderRoot", () => {
  it("folds Windows drive, folder and UNC case, at a separator boundary", () => {
    expect(isUnderRoot("c:/repo/x.ts", "C:\\Repo")).toBe(true);
    expect(isUnderRoot("c:/repo2/x.ts", "C:\\Repo")).toBe(false);
    expect(isUnderRoot("//server/share/repo/a.ts", "\\\\Server\\Share\\Repo")).toBe(true);
  });

  it("keeps İ, whose lowercase is longer, apart from i so the cut lands on the separator", () => {
    expect(repoRelativePath("C:\\İX", "c:/İx/a.ts")).toBe("a.ts");
    expect(repoRelativePath("C:\\İX", "c:/i\u0307x/a.ts")).toBe("c:/i\u0307x/a.ts");
  });
});

describe("displayPath", () => {
  it("reads relative inside the checkout, even when the checkout lies under home", () => {
    expect(displayPath("/home/user/proj/src/App.ts", "/home/user/proj", "/home/user")).toBe(
      "src/App.ts",
    );
  });

  it("reads home-relative outside the checkout, keeping the path's own separators", () => {
    expect(displayPath("/home/user/.config/app.json", "/home/user/proj", "/home/user")).toBe(
      "~/.config/app.json",
    );
    expect(displayPath("C:\\Users\\Me\\notes.md", null, "c:/users/me")).toBe("~\\notes.md");
  });

  it("keeps a path outside both whole", () => {
    expect(displayPath("/tmp/scratch.ts", "/home/user/proj", "/home/user")).toBe("/tmp/scratch.ts");
    expect(displayPath("/home/user/a.ts", null, null)).toBe("/home/user/a.ts");
  });
});

describe("collapseDotSegments", () => {
  it("resolves a document-relative link to a plain path", () => {
    expect(collapseDotSegments("/repo/docs/./a.md")).toBe("/repo/docs/a.md");
    expect(collapseDotSegments("/repo/docs/../a.md")).toBe("/repo/a.md");
    expect(collapseDotSegments("C:\\repo\\docs\\..\\a.md")).toBe("C:\\repo\\a.md");
    expect(collapseDotSegments("/repo/a.md")).toBe("/repo/a.md");
  });
});
