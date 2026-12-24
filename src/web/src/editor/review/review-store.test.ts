import { createRoot } from "solid-js";
import { describe, expect, it } from "vitest";
import type { ClientSession } from "../../bridge";
import type { ReviewResume } from "../session-types";
import {
  canCloseReview,
  createReviewStore,
  type ReviewFile,
  type ReviewFileDiff,
  type ReviewStore,
} from "./review-store";

const firstFile: ReviewFile = {
  path: "/work/src/first.ts",
  name: "first.ts",
  added: 3,
  removed: 1,
  pendingLines: 4,
  line: 4,
  currentExists: true,
};

const secondFile: ReviewFile = {
  path: "/work/src/second.ts",
  name: "second.ts",
  added: 1,
  removed: 0,
  pendingLines: 1,
  line: 8,
  currentExists: true,
};

function diff(file: ReviewFile, baseline = "before", current = "after"): ReviewFileDiff {
  return {
    rejected: [],
    path: file.path,
    name: file.name,
    acceptedBaselineRevision: baseline,
    baselineRevision: baseline,
    revision: file.currentExists ? current : null,
  };
}

const setFiles = (store: ReviewStore, client: ClientSession, files: ReviewFile[], label: string) =>
  store.apply(client, { label, base: null, files, diffs: [] });

/** One file's diff changing under the list as it stands, as a save or a keep pushes it. */
const setDiff = (store: ReviewStore, client: ClientSession, pushed: ReviewFileDiff) => {
  const board = store.board(client);
  return store.apply(client, {
    label: board.label,
    base: null,
    files: board.files.map((file) => file.summary()),
    diffs: [pushed],
  });
};

function session(): ClientSession {
  return {} as ClientSession;
}

describe("review store", () => {
  it("starts deletions collapsed while preserving expansion across pushes and resume", () => {
    createRoot((dispose) => {
      const saved: ReviewResume[] = [];
      const store = createReviewStore((_session, resume) => saved.push(resume));
      const client = session();
      const deleted = { ...firstFile, currentExists: false };
      const deletion = diff(deleted, "removed content", "");
      setFiles(store, client, [deleted], "vs HEAD");
      setDiff(store, client, deletion);
      expect(store.board(client).files[0]!.collapsed()).toBe(true);
      expect(store.board(client).files[0]!.pending()).toBe(true);
      store.setFileCollapsed(client, deleted.path, false);
      setFiles(store, client, [deleted], "vs HEAD");
      setDiff(store, client, deletion);
      expect(store.board(client).files[0]!.collapsed()).toBe(false);
      const restored = createReviewStore(() => {});
      const freshClient = session();
      restored.restore(freshClient, saved.at(-1)!);
      setFiles(restored, freshClient, [deleted], "vs HEAD");
      setDiff(restored, freshClient, deletion);
      expect(restored.board(freshClient).files[0]!.collapsed()).toBe(false);
      dispose();
    });
  });

  it("persists an empty authoritative board while another session is selected", () => {
    createRoot((dispose) => {
      const saved: ReviewResume[] = [];
      const store = createReviewStore((_session, resume) => saved.push(resume));
      const client = session();
      setFiles(store, client, [firstFile], "PR #1");
      store.setFileCollapsed(client, firstFile.path, true);
      store.select(session());
      setFiles(store, client, [], "PR #1");
      expect(canCloseReview(store.board(client))).toBe(true);
      setFiles(store, client, [], "");
      expect(canCloseReview(store.board(client))).toBe(false);
      expect(saved.at(-1)).toEqual({ files: {}, collapsedSections: [] });
      store.select(client);
      expect(store.count()).toBe(0);
      dispose();
    });
  });

  it("keeps a session's collapsed overview sections across reviews and restarts", () => {
    createRoot((dispose) => {
      const saved: ReviewResume[] = [];
      const store = createReviewStore((_session, resume) => saved.push(resume));
      const client = session();
      store.setSectionCollapsed(client, "commits", true);
      setFiles(store, client, [firstFile], "PR #1");
      store.reset(client);
      expect(store.board(client).collapsedSections).toEqual(["commits"]);
      const restored = createReviewStore(() => {});
      const freshClient = session();
      restored.restore(freshClient, saved.at(-1)!);
      expect(restored.overviewFor(freshClient).collapsedSections).toEqual(["commits"]);
      restored.setSectionCollapsed(freshClient, "commits", false);
      expect(restored.board(freshClient).collapsedSections).toEqual([]);
      dispose();
    });
  });

  it("resumes presentation from compact metadata, unfolding only when the file changes", () => {
    createRoot((dispose) => {
      const saved: ReviewResume[] = [];
      const store = createReviewStore((_session, resume) => saved.push(resume));
      const client = session();
      const content = {
        ...diff(firstFile, "old", "private source"),
        revision: "content-fingerprint",
      };
      setFiles(store, client, [firstFile], "PR #1");
      setDiff(store, client, content);
      store.setFileCollapsed(client, firstFile.path, true);
      const resume = saved.at(-1)!;
      expect(JSON.stringify(resume)).not.toContain("private source");

      const restored = createReviewStore(() => {});
      const freshClient = session();
      restored.restore(freshClient, resume);
      setFiles(restored, freshClient, [firstFile], "PR #1");
      setDiff(restored, freshClient, content);
      expect(restored.board(freshClient).files[0]!.collapsed()).toBe(true);
      setDiff(restored, freshClient, {
        ...content,
        revision: "new-fingerprint",
      });
      expect(restored.board(freshClient).files[0]!.collapsed()).toBe(false);
      dispose();
    });
  });

  it("keeps one stable per-file projection while diff pushes update incrementally", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      store.select(client);
      setFiles(store, client, [firstFile, secondFile], "vs main");
      const firstView = store.overview().files[0]!;
      const secondView = store.overview().files[1]!;

      setDiff(store, client, diff(firstFile));

      expect(store.overview().files[0]).toBe(firstView);
      expect(store.overview().files[1]).toBe(secondView);
      expect(firstView.diff()?.revision).toBe("after");
      expect(firstView.collapsed()).toBe(false);
      expect(secondView.diff()).toBeNull();
      expect(store.overview().fullyLoaded()).toBe(false);
      expect(store.overview().hasPending()).toBe(true);

      setDiff(store, client, diff(secondFile));

      expect(store.overview().fullyLoaded()).toBe(true);
      expect(store.overview().hasPending()).toBe(true);
      dispose();
    });
  });

  it("un-reviews a folded file when new changes land, and follows authoritative keep transitions", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      setFiles(store, client, [firstFile], "turn");
      setDiff(store, client, diff(firstFile));
      const view = store.board(client).files[0]!;

      // A re-push of the same state leaves the fold the user made alone.
      store.setFileCollapsed(client, firstFile.path, true);
      setDiff(store, client, diff(firstFile));
      expect(view.collapsed()).toBe(true);

      // Reviewed is a claim about one exact state: new content in the file reopens it for review.
      setDiff(store, client, diff(firstFile, "before", "another pending version"));
      expect(view.collapsed()).toBe(false);

      setDiff(store, client, {
        ...diff(firstFile),
        acceptedBaselineRevision: "before",
        baselineRevision: "kept",
        revision: "kept",
      });
      expect(view.collapsed()).toBe(true);

      setDiff(store, client, {
        ...diff(firstFile),
        acceptedBaselineRevision: "before",
        baselineRevision: "kept",
        revision: "pending again",
      });
      expect(view.collapsed()).toBe(false);
      dispose();
    });
  });

  it("starts a file whose only diff is kept in its collapsed state", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      const kept = {
        ...diff(firstFile),
        acceptedBaselineRevision: "before",
        baselineRevision: "kept",
        revision: "kept",
      };
      store.apply(client, { label: "turn", base: null, files: [firstFile], diffs: [kept] });

      expect(store.board(client).files[0]?.collapsed()).toBe(true);

      store.setFileCollapsed(client, firstFile.path, false);
      setDiff(store, client, kept);
      expect(store.board(client).files[0]?.collapsed()).toBe(false);
      dispose();
    });
  });

  it("reports a fully kept file as loaded, not as still loading", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      store.select(client);
      setFiles(store, client, [firstFile], "turn");
      const view = store.board(client).files[0]!;

      expect(view.loaded()).toBe(false);
      expect(store.overview().fullyLoaded()).toBe(false);

      setDiff(store, client, {
        ...diff(firstFile),
        acceptedBaselineRevision: "kept",
        baselineRevision: "kept",
        revision: "kept",
      });

      expect(view.diff()).toBeNull();
      expect(view.loaded()).toBe(true);
      expect(store.overview().fullyLoaded()).toBe(true);
      dispose();
    });
  });

  it("applies a change's files and diffs with one save", () => {
    createRoot((dispose) => {
      const saved: ReviewResume[] = [];
      const store = createReviewStore((_, resume) => saved.push(resume));
      const client = session();
      store.select(client);
      const pushed = diff(firstFile);
      store.apply(client, {
        label: "PR #42",
        base: null,
        files: [firstFile, secondFile],
        diffs: [pushed, diff(secondFile)],
      });

      expect(saved).toHaveLength(1);
      expect(store.overview().files[0]!.diff()).toBe(pushed);
      expect(store.overview().fullyLoaded()).toBe(true);
      expect(store.overview().added).toBe(4);
      expect(store.overview().removed).toBe(1);
      expect(store.position(client, secondFile.path)).toBe(1);
      expect(store.position(client, "/work/src/unlisted.ts")).toBe(-1);
      dispose();
    });
  });

  it("forgets the diff of a file the change does not list", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      store.apply(client, {
        label: "turn",
        base: null,
        files: [firstFile],
        diffs: [diff(secondFile)],
      });

      expect(store.diffFor(client, secondFile.path)).toBeNull();
      dispose();
    });
  });

  it("derives pending, markers, and reviewed signatures from revisions alone", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      setFiles(store, client, [firstFile], "turn");
      const kept = { ...diff(firstFile, "anchor", "same"), baselineRevision: "same" };
      setDiff(store, client, kept);
      const view = store.board(client).files[0]!;

      expect(view.pending()).toBe(false);
      expect(store.diffFor(client, firstFile.path)).toBe(kept);
      expect(view.collapsed()).toBe(true);

      setDiff(store, client, { ...kept, revision: "edited" });
      expect(view.pending()).toBe(true);
      expect(view.collapsed()).toBe(false);

      setDiff(store, client, diff(firstFile, "same", "same"));
      expect(store.diffFor(client, firstFile.path)).toBeNull();
      dispose();
    });
  });

  it("retains an empty-file diff whose existence changed", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      const deleted = { ...firstFile, added: 0, removed: 0, currentExists: false };
      store.select(client);
      setFiles(store, client, [deleted], "vs HEAD");
      // An empty baseline still exists, so a deleted empty file stays pending.
      setDiff(store, client, diff(deleted, "", ""));

      expect(store.overview().files[0]?.diff()).not.toBeNull();
      expect(store.overview().hasPending()).toBe(true);
      dispose();
    });
  });

  it("isolates files, claims, and counts by session", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const left = session();
      const right = session();
      setFiles(store, left, [firstFile], "left");
      setFiles(store, right, [secondFile], "right");
      setDiff(store, left, diff(firstFile));
      setDiff(store, right, diff(secondFile));
      store.setFileCollapsed(left, firstFile.path, true);

      store.select(left);
      expect(store.count()).toBe(1);
      expect(store.overview().label).toBe("left");
      expect(store.overview().files[0]?.collapsed()).toBe(true);

      store.select(right);
      expect(store.overview().files.map((file) => file.summary().path)).toEqual([secondFile.path]);
      expect(store.overview().files[0]?.collapsed()).toBe(false);

      store.select(left);
      expect(store.overview().files[0]?.summary().path).toBe(firstFile.path);
      expect(store.overview().files[0]?.collapsed()).toBe(true);
      dispose();
    });
  });

  it("removes a disappeared file and resets the selected projection", () => {
    createRoot((dispose) => {
      const store = createReviewStore(() => {});
      const client = session();
      setFiles(store, client, [firstFile, secondFile], "turn");
      setFiles(store, client, [secondFile], "turn");

      store.select(client);
      store.reset(client);
      expect(store.count()).toBe(0);
      expect(store.overview().files).toEqual([]);
      dispose();
    });
  });
});
