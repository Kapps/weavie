import { execFileSync } from "node:child_process";
import { mkdirSync, writeFileSync } from "node:fs";
import { mkdir, writeFile } from "node:fs/promises";
import { dirname, join } from "node:path";

// Valid 8×8 solid-color PNGs (signature + IHDR + zlib IDAT + IEND, CRC-correct), for the media-pane
// journeys: PIXEL_RED seeds pixel.png; PIXEL_BLUE overwrites it to drive the fs-change refresh.
export const PIXEL_RED = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEklEQVR4nGP4z8CAFWEXHbQSACj/P8Fu7N9hAAAAAElFTkSuQmCC",
  "base64",
);
export const PIXEL_BLUE = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAAEElEQVR4nGNgYPiPAw0pCQCpcD/BFMrqcwAAAABJRU5ErkJggg==",
  "base64",
);
export const CLIP_WEBM = Buffer.from(
  "GkXfo59ChoEBQveBAULygQRC84EIQoKEd2VibUKHgQJChYECGFOAZwEAAAAAAAJkEU2bdLpNu4tTq4QVSalmU6yBoU27i1OrhBZUrmtTrIHWTbuMU6uEElTDZ1OsggEjTbuMU6uEHFO7a1OsggJO7AEAAAAAAABZAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVSalmsCrXsYMPQkBNgIxMYXZmNjEuNy4xMDNXQYxMYXZmNjEuNy4xMDNEiYhAaQAAAAAAABZUrmvIrgEAAAAAAAA/14EBc8WILUl/TyUyNf+cgQAitZyDdW5kiIEAhoVWX1ZQOYOBASPjg4QCYloA4JCwgRC6gRCagQJVsIRVuYEBElTDZ0B/c3OfY8CAZ8iZRaOHRU5DT0RFUkSHjExhdmY2MS43LjEwM3Nz2mPAi2PFiC1Jf08lMjX/Z8ilRaOHRU5DT0RFUkSHmExhdmM2MS4xOS4xMDEgbGlidnB4LXZwOWfIoUWjiERVUkFUSU9ORIeTMDA6MDA6MDAuMjAwMDAwMDAwAB9DtnVAoOeBAKPHgQAAgIJJg0IAAPAA9gY4JBwYQgAAIEAAIpv//37W51kbEm4xKqCivVWz88y7B/L1AqpCjvQBJjHYEQL////5+sf///bZAACjk4EAKACGAECSnChJQAADcAAAQkCjk4EAUACGAECSnCxKwAADcAAAQkCjk4EAeACGAECSnCxJwAADcAAAQkCjk4EAoACGAECSnChIoAADcAAAQkAcU7trkbuPs4EAt4r3gQHxggGo8IED",
  "base64",
);

/**
 * A small inline 200×80 PNG so seeded/injected images render with no network. It must be data:image/png
 * (or gif/jpeg/webp): markdown-it's validateLink rejects every other data: URI (data:image/svg+xml never
 * renders); DOMPurify then also allows data: on <img src>. Wide enough that the image's hover point (its
 * center) stays clear of the embed-zoom corner magnifier.
 */
export const ZOOM_IMAGE_SRC =
  "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAMgAAABQCAIAAADTD63nAAAAqElEQVR42u3SMQ0AAAgEsVeFOmQiiAELjE2q4HKpHngXCTAWxsJYYCyMhbHAWBgLY4GxMBbGAmNhLIwFxsJYGAuMhbEwFhgLY2EsMBbGwlhgLIyFscBYGAtjgbEwFsYCY2EsjAXGwlgYC4yFsTAWGAtjYSwwFsbCWGAsjIWxwFgYC2OBsTAWxgJjYSyMBcbCWBgLjIWxMBYYC2NhLDAWxsJYYCyMhbHgLARVPJITwkh1AAAAAElFTkSuQmCC";

// Seed files every journey can rely on: a markdown doc (preview), one with image + diagram embeds
// (embed-zoom — seeded rather than typed, so no spec races a multi-hundred-char data URI through Monaco),
// a TypeScript file (syntax highlight + edit/persist + LSP), a plain-text file, and media files (the
// image/video pane). Kept tiny and deterministic.
const SEED: Record<string, string | Buffer> = {
  "README.md":
    "# Sample project\n\nHello **world** — this is _markdown_.\n\n" +
    "```mermaid\ngraph TD\n  A[Start] --> B[End]\n```\n\n" +
    "```ts\nconst answer: number = 42;\n```\n",
  "tasks.md": "- first\n- second\n- third\n",
  "zoom.md": `# Zoomables\n\n![block](${ZOOM_IMAGE_SRC})\n\n\`\`\`mermaid\ngraph LR\n  A[One] --> B[Two]\n\`\`\`\n`,
  "sample.svg":
    '<svg xmlns="http://www.w3.org/2000/svg" width="240" height="120" viewBox="0 0 240 120">\n' +
    '  <rect width="240" height="120" rx="12" fill="#54c6a4" />\n' +
    '  <text x="120" y="68" text-anchor="middle" font-size="24">SVG preview</text>\n' +
    "  <script>window.__weavieSvgScriptRan = true;</script>\n" +
    "</svg>\n",
  "hello.ts":
    "export function greet(name: string): string {\n" +
    "  return `Hello, ${name}!`;\n" +
    "}\n\n" +
    'const message = greet("weavie");\n' +
    "console.log(message);\n",
  "notes.txt": "just plain text\n",
  // 160 lines so scroll-position journeys can put two hunks more than a viewport apart.
  "long.ts": `${Array.from({ length: 160 }, (_, i) => `// line ${i + 1}`).join("\n")}\n`,
  "pixel.png": PIXEL_RED,
  "clip.webm": CLIP_WEBM,
};

// A throwaway git repo under `parent` so HostCore can create sessions/worktrees off HEAD. Returns its path.
export async function createGitWorkspace(parent: string): Promise<string> {
  const dir = join(parent, "workspace");
  await mkdir(dir);
  for (const [name, content] of Object.entries(SEED)) {
    await writeFile(join(dir, name), content);
  }
  const git = (...args: string[]) => execFileSync("git", args, { cwd: dir, stdio: "ignore" });
  git("init", "-q", "-b", "main");
  git("config", "user.email", "e2e@example.com");
  git("config", "user.name", "Weavie E2E");
  // Keep line endings LF regardless of the runner's global git config (GitHub's Windows image defaults
  // core.autocrlf=true), so seeded/worktree content matches the LF the specs assert on across every OS.
  git("config", "core.autocrlf", "false");
  git("add", "-A");
  git("commit", "-q", "-m", "seed");
  return dir;
}

// One canned PR for the Open-PR harness, matching a branch in the PR workspace below. Mirrors the
// WEAVIE_FAKE_PRS JSON the headless host reads (FakePullRequests.FromFile).
export interface PrSeed {
  number: number;
  title: string;
  author: string;
  headRef: string;
  baseRef: string;
  baseSha: string;
  url: string;
  draft: boolean;
  fork: boolean;
  headSha: string;
  /** The PR's overview: description, reviewers, PR-level conversation, and checks (wire state names). */
  overview: {
    body: string;
    createdAt: string;
    reviewers: { login: string; state: string }[];
    conversation: { id: string; author: string; body: string; review: string; createdAt: string }[];
    checks: { name: string; state: string; url: string }[];
  };
}

// A git workspace wired for the Open-PR flow: a local bare repo stands in for `origin` (reached via an
// insteadOf rewrite of a github.com URL, so `git remote get-url` still parses to owner/repo while every fetch
// stays offline), a base branch (main) and a head branch with a real multi-file diff. The head branch is
// pushed then deleted locally, so opening the PR exercises the real fetch-into-a-local-branch path. Returns the
// working tree plus the canned PR that points at the head branch.
// One canned review thread for the Open-PR harness, anchored to a line of the head-branch diff.
export interface ThreadSeed {
  id: string;
  number: number;
  path: string;
  line: number;
  side: "left" | "right";
  outdated: boolean;
  resolved: boolean;
  comments: {
    id: string;
    author: string;
    avatarUrl: string;
    url: string;
    body: string;
    createdAt: string;
    updatedAt: string;
    pending: boolean;
  }[];
}

// An offline stand-in for a forge profile photo.
const avatar = (color: string): string =>
  `data:image/svg+xml,${encodeURIComponent(`<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 8 8"><rect width="8" height="8" fill="${color}"/><circle cx="4" cy="3" r="1.6" fill="#fff"/><rect x="1.5" y="5.2" width="5" height="3" rx="1.5" fill="#fff"/></svg>`)}`;

/** A GitHub attachment URL; the PR scenario serves #1 as an image and #2 as a video. */
export const githubAsset = (id: number): string =>
  `https://github.com/user-attachments/assets/00000000-0000-4000-8000-${String(id).padStart(12, "0")}`;

export async function createPrWorkspace(parent: string): Promise<{
  dir: string;
  prs: PrSeed[];
  threads: ThreadSeed[];
  viewer: string;
  viewerAvatarUrl: string;
  attachments: Record<string, "image" | "video">;
}> {
  // No dot in the bare dir name: it becomes a git config subsection (url.<path>.insteadOf), where a dot would
  // be misparsed as a key separator.
  const bare = join(parent, "origin");
  const dir = join(parent, "workspace");
  await Promise.all([mkdir(bare), mkdir(dir)]);
  const originUrl = "https://github.com/acme/demo.git";
  const headRef = "pr-branch";
  const g = (cwd: string, ...args: string[]) => execFileSync("git", args, { cwd, stdio: "ignore" });
  // Publishes the checked-out head as GitHub does (refs/pull/N/head) and returns its sha.
  const publishPull = (branch: string, number: number): string => {
    g(dir, "push", "-q", "origin", branch, `${branch}:refs/pull/${number}/head`);
    return execFileSync("git", ["rev-parse", "HEAD"], { cwd: dir, encoding: "utf8" }).trim();
  };

  g(bare, "init", "-q", "--bare");
  for (const [name, content] of Object.entries(SEED)) {
    await writeFile(join(dir, name), content);
  }
  g(dir, "init", "-q", "-b", "main");
  g(dir, "config", "user.email", "e2e@example.com");
  g(dir, "config", "user.name", "Weavie E2E");
  g(dir, "config", "core.autocrlf", "false"); // LF regardless of the runner's global config (see createGitWorkspace)
  // origin's stored URL is a github.com one (so RepoRef parses owner/repo), rewritten to the local bare repo for
  // every transport — no network, fully deterministic.
  g(dir, "remote", "add", "origin", originUrl);
  g(dir, "config", `url.${bare}.insteadOf`, originUrl);
  g(dir, "add", "-A");
  g(dir, "commit", "-q", "-m", "seed");
  g(dir, "push", "-q", "-u", "origin", "main");
  const baseSha = execFileSync("git", ["rev-parse", "HEAD"], { cwd: dir, encoding: "utf8" }).trim();

  // The PR's head branch: a modified file (a two-hunk diff) plus a new file — a multi-file changeset to walk.
  g(dir, "checkout", "-q", "-b", headRef);
  await writeFile(
    join(dir, "hello.ts"),
    "export function greet(name: string): string {\n" +
      "  return `Hi there, ${name}!`;\n" +
      "}\n\n" +
      'const message = greet("pull request");\n' +
      "console.log(message);\n",
  );
  await writeFile(join(dir, "feature.ts"), "export const feature = true;\n");
  g(dir, "add", "-A");
  g(dir, "commit", "-q", "-m", "pr changes");
  const headSha = publishPull(headRef, 101);
  // Back on base, head branch gone locally — opening the PR must fetch it fresh (the real path).
  g(dir, "checkout", "-q", "main");
  g(dir, "branch", "-q", "-D", headRef);

  // A SECOND PR (#102) on its own head branch, with DISTINCT changed files (widget.ts added, notes.txt
  // modified) — never overlapping #101's files — so two PR sessions can be checked for cross-contamination.
  const headRef2 = "pr-branch-2";
  g(dir, "checkout", "-q", "-b", headRef2);
  await writeFile(join(dir, "widget.ts"), "export const widget = 42;\n");
  await writeFile(join(dir, "notes.txt"), "just plain text\nplus a second-PR line\n");
  g(dir, "add", "-A");
  g(dir, "commit", "-q", "-m", "pr 102 changes");
  const headSha2 = publishPull(headRef2, 102);
  g(dir, "checkout", "-q", "main");
  g(dir, "branch", "-q", "-D", headRef2);

  return {
    dir,
    prs: [
      {
        number: 101,
        title: "Add a feature and tweak the greeting",
        author: "alice",
        headRef,
        baseRef: "main",
        baseSha,
        url: "https://github.com/acme/demo/pull/101",
        draft: false,
        fork: false,
        headSha,
        overview: {
          body:
            "Tweaks the greeting and adds a **feature flag**.\n\n" +
            "<!-- template-comment -->\n- [ ] Service A\n- [x] Service C\n\n" +
            '<div style="position:fixed" data-agent-kind="file">hostile</div><style>body{}</style>\n\n' +
            "<details>\n<summary><b>More options</b></summary>\n\n<i>Optional</i> settings<br>next\n\n</details>\n\n" +
            `Long unbroken path: \`src/web/e2e/.recordings/${"a-very-long-segment/".repeat(20)}clip.mp4\``,
          createdAt: "2026-01-01T00:00:00Z",
          reviewers: [
            { login: "bob", state: "changesRequested" },
            { login: "erin", state: "pending" },
          ],
          conversation: [
            {
              id: "ic1",
              author: "bob",
              body: "Can we keep the old greeting behind the flag?",
              review: "",
              createdAt: "2026-01-02T00:00:00Z",
            },
            {
              id: "r1",
              author: "bob",
              body: "",
              review: "changesRequested",
              createdAt: "2026-01-03T00:00:00Z",
            },
          ],
          checks: [
            { name: "build", state: "success", url: "" },
            { name: "e2e (linux)", state: "failure", url: "" },
          ],
        },
      },
      {
        number: 102,
        title: "Add a widget and note",
        author: "carol",
        headRef: headRef2,
        baseRef: "main",
        baseSha,
        url: "https://github.com/acme/demo/pull/102",
        draft: false,
        fork: false,
        headSha: headSha2,
        overview: { body: "", createdAt: "", reviewers: [], conversation: [], checks: [] },
      },
    ],
    // A review thread on the changed greeting line of hello.ts (right/head side).
    threads: [
      {
        id: "t1",
        number: 101,
        path: "hello.ts",
        line: 2,
        side: "right",
        outdated: false,
        resolved: false,
        comments: [
          {
            id: "c1",
            author: "bob",
            avatarUrl: avatar("#8e44ad"),
            url: "https://github.com/acme/demo/pull/101#discussion_r1",
            body: "Why change this greeting?",
            createdAt: "2026-01-01T00:00:00Z",
            updatedAt: "2026-01-01T00:00:00Z",
            pending: false,
          },
        ],
      },
      // Two threads on #101's new file, which the review lists first: one open, one resolved on the forge.
      {
        id: "t3",
        number: 101,
        path: "feature.ts",
        line: 1,
        side: "right",
        outdated: false,
        resolved: false,
        comments: [
          {
            id: "c3",
            author: "erin",
            avatarUrl: "",
            url: "https://github.com/acme/demo/pull/101#discussion_r3",
            body: "Should this flag default to off?",
            createdAt: "2026-01-01T00:00:00Z",
            updatedAt: "2026-01-01T00:00:00Z",
            pending: false,
          },
        ],
      },
      {
        id: "t4",
        number: 101,
        path: "feature.ts",
        line: 1,
        side: "right",
        outdated: false,
        resolved: true,
        comments: [
          {
            id: "c4",
            author: "bob",
            avatarUrl: "",
            url: "https://github.com/acme/demo/pull/101#discussion_r4",
            body: "Name it after the feature, not the flag.",
            createdAt: "2026-01-01T00:00:00Z",
            updatedAt: "2026-01-01T00:00:00Z",
            pending: false,
          },
        ],
      },
      // An outdated thread on #102's new file: the PR's code moved on since it was made.
      {
        id: "t2",
        number: 102,
        path: "widget.ts",
        line: 1,
        side: "right",
        outdated: true,
        resolved: false,
        comments: [
          {
            id: "c2",
            author: "dave",
            avatarUrl: "",
            url: "https://github.com/acme/demo/pull/102#discussion_r2",
            body: "Is 42 the agreed widget size?",
            createdAt: "2026-01-02T00:00:00Z",
            updatedAt: "2026-01-02T00:00:00Z",
            pending: false,
          },
        ],
      },
    ],
    viewer: "you",
    // Only bob has a photo, so both the image and the monogram paths render.
    viewerAvatarUrl: "",
    attachments: { [githubAsset(1)]: "image", [githubAsset(2)]: "video" },
  };
}

// The absolute paths of every git worktree of `repoRoot` except the primary checkout — i.e. the worktrees
// HostCore created for forked sessions. Lets a multi-session test assert each session's writes land in its
// own worktree, with no dependence on Weavie's internal worktree-naming.
export function sessionWorktrees(repoRoot: string): string[] {
  const out = execFileSync("git", ["worktree", "list", "--porcelain"], {
    cwd: repoRoot,
    encoding: "utf8",
  });
  const paths = [...out.matchAll(/^worktree (.+)$/gm)].map((m) => m[1].trim());
  const primary = paths[0]; // git lists the main working tree first
  return paths.filter((p) => p !== primary);
}

/** Creates a second repository, `infra`, beside the workspace, with one commit so a branch can fork from it. */
export function createInfraRepo(workspace: string): string {
  const dir = join(dirname(workspace), "infra");
  mkdirSync(dir);
  writeFileSync(join(dir, "deploy.yaml"), "region: us-east-1\n");
  const git = (...args: string[]) => execFileSync("git", args, { cwd: dir, stdio: "ignore" });
  git("init", "-q", "-b", "main");
  git("config", "user.email", "e2e@example.com");
  git("config", "user.name", "Weavie E2E");
  git("add", "-A");
  git("commit", "-q", "-m", "seed");
  return dir;
}
