import { afterEach, describe, expect, it, vi } from "vitest";
import type { ReviewEditor } from "./review-editor";
import type { ReviewFileView } from "./review-store";
import { createReviewSurface } from "./review-surface";

vi.mock("../../notify/notify", () => ({ notify: vi.fn() }));

function fixture() {
  const state = {
    index: 0,
    active: true,
    pending: [true, true, true],
    collapsed: false,
    overview: false,
    finishesChapter: false,
  };
  const files: ReviewFileView[] = state.pending.map((_, index) => ({
    summary: () => ({
      path: `/work/${index}.ts`,
      name: `${index}.ts`,
      line: 10,
      added: 1,
      removed: 0,
      pendingLines: 1,
      currentExists: true,
    }),
    pending: () => state.pending[index]!,
    loaded: () => true,
    collapsed: () => state.collapsed,
    context: () => [],
    tests: () => [],
    diff: () => ({
      rejected: [],
      path: `/work/${index}.ts`,
      name: `${index}.ts`,
      acceptedBaselineRevision: "",
      baselineRevision: "",
      revision: "changed",
    }),
    comments: () => null,
  }));
  const select = vi.fn((index: number) => {
    state.index = index;
  });
  const expand = vi.fn();
  const show = vi.fn();
  const surface = createReviewSurface({
    signal: new AbortController().signal,
    active: () => state.active,
    changed: vi.fn(),
    clear: vi.fn(),
    getScrollTop: () => 50,
    setScrollTop: vi.fn(),
    files: () => files,
    show,
    finishChapter: () => state.finishesChapter,
    currentIndex: () => state.index,
    selectedIndex: () => (state.overview ? undefined : state.index),
    select,
    expand,
    scrollToIndex: vi.fn(),
    focus: vi.fn(),
    captureFocus: () => (focus) => focus(),
  });
  return { surface, state, files, select, expand, show };
}

describe("unified review completion navigation", () => {
  it("wraps past reviewed files and advances only once for a completion", () => {
    const { surface, state, select } = fixture();
    state.index = 2;
    state.pending[0] = false;
    surface.refresh();
    state.pending[2] = false;
    surface.refresh();
    surface.refresh();
    expect(select).toHaveBeenCalledExactlyOnceWith(1, "/work/1.ts", 10);
    surface.dispose();
  });

  it("leaves the move to the chapters when a completion finishes one", () => {
    const { surface, state, select } = fixture();
    surface.refresh();
    state.finishesChapter = true;
    state.pending[0] = false;
    surface.refresh();
    expect(select).not.toHaveBeenCalled();
    surface.dispose();
  });

  it("shows a chapter's first file folded as it was", () => {
    const { surface, files, select, expand, show } = fixture();
    surface.revealChapter(files[2]!);
    expect(show).toHaveBeenCalledExactlyOnceWith("/work/2.ts");
    expect(select).toHaveBeenCalledExactlyOnceWith(2, "/work/2.ts", 10);
    expect(expand).not.toHaveBeenCalled();
    surface.dispose();
  });

  it("moves on once when a keep is announced before the host confirms it", () => {
    const { surface, state, select } = fixture();
    surface.refresh();
    surface.moveOn("/work/0.ts");
    state.pending[0] = false;
    surface.refresh();
    expect(select).toHaveBeenCalledExactlyOnceWith(1, "/work/1.ts", 10);
    surface.dispose();
  });

  it("does not navigate for a manual collapse or when no pending file remains", () => {
    const { surface, state, select } = fixture();
    surface.refresh();
    state.collapsed = true;
    surface.refresh();
    expect(select).not.toHaveBeenCalled();
    state.pending.fill(false);
    surface.refresh();
    expect(select).not.toHaveBeenCalled();
    surface.dispose();
  });

  it("does not replay a completion that arrived while another session or tab was active", () => {
    const { surface, state, select } = fixture();
    surface.refresh();
    state.active = false;
    state.pending[0] = false;
    surface.refresh();
    state.active = true;
    surface.refresh();
    expect(select).not.toHaveBeenCalled();
    surface.dispose();
  });

  it("does not double-advance when hunk navigation already moved to another file", () => {
    const { surface, state, select } = fixture();
    surface.refresh();
    state.index = 1;
    state.pending[0] = false;
    surface.refresh();
    expect(select).not.toHaveBeenCalled();
    surface.dispose();
  });
});

describe("pending review navigation ownership", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("keeps the overview scroll offset when the first diff is visible below it", () => {
    const { surface, state } = fixture();
    state.overview = true;
    const view = surface.capture();
    expect(view.text?.path).toBe("/work/0.ts");
    expect(view.state).toEqual({ location: null, scrollTop: 50 });
    surface.dispose();
  });

  function painting() {
    const frames: FrameRequestCallback[] = [];
    vi.stubGlobal("requestAnimationFrame", (callback: FrameRequestCallback) =>
      frames.push(callback),
    );
    const current = fixture();
    const section = {
      restore: vi.fn(),
      reveal: vi.fn(),
      revealFileStart: vi.fn(),
      focus: vi.fn(),
    } as unknown as ReviewEditor;
    const paint = async () => {
      await Promise.resolve();
      for (const callback of frames.splice(0)) callback(0);
    };
    return { ...current, section, paint };
  }

  it("leaves newer user movement alone when the first diff paint arrives", async () => {
    const { surface, section, paint } = painting();
    surface.reveal("/work/0.ts", 1);
    await paint();
    surface.takeControl();
    surface.sections.set("/work/0.ts", section);
    await Promise.resolve();
    expect(section.reveal).not.toHaveBeenCalled();
    expect(section.revealFileStart).not.toHaveBeenCalled();
    expect(section.focus).not.toHaveBeenCalled();
    surface.dispose();
  });

  it("completes a delayed destination exactly once without user takeover", async () => {
    const { surface, section, paint } = painting();
    surface.reveal("/work/0.ts", 80);
    await paint();
    surface.sections.set("/work/0.ts", section);
    surface.sections.set("/work/0.ts", section);
    await Promise.resolve();
    expect(section.reveal).toHaveBeenCalledExactlyOnceWith({ path: "/work/0.ts", line: 80 });
    expect(section.restore).not.toHaveBeenCalled();
    expect(section.focus).toHaveBeenCalledOnce();
    surface.dispose();
  });

  it("allows a new navigation from the input that cancels an older queued frame", async () => {
    const { surface, section, paint } = painting();
    surface.reveal("/work/0.ts", 1);
    await Promise.resolve();
    surface.takeControl();
    surface.reveal("/work/0.ts", 80);
    surface.sections.set("/work/0.ts", section);
    await paint();
    await Promise.resolve();
    expect(section.reveal).toHaveBeenCalledExactlyOnceWith({ path: "/work/0.ts", line: 80 });
    expect(section.restore).not.toHaveBeenCalled();
    expect(section.focus).toHaveBeenCalledOnce();
    surface.dispose();
  });

  // Going back to a tab puts its saved place back as it was; only a navigation to a line opens a fold.
  it("restores a saved place without revealing its line", async () => {
    const { surface, section, paint } = painting();
    const location = { path: "/work/0.ts", line: 40 };
    const result = surface.restore(
      { viewState: { location, scrollTop: 0 } },
      new AbortController().signal,
    );
    await paint();
    surface.sections.set("/work/0.ts", section);
    await result;
    expect(section.restore).toHaveBeenCalledExactlyOnceWith(location);
    expect(section.reveal).not.toHaveBeenCalled();
    surface.dispose();
  });

  it("rejects a presenter restoration when the user takes control", async () => {
    const { surface, section, paint } = painting();
    const result = surface.restore(
      {
        viewState: {
          location: { path: "/work/0.ts", line: 1 },
          scrollTop: 0,
        },
      },
      new AbortController().signal,
    );
    const rejected = expect(result).rejects.toMatchObject({ name: "AbortError" });
    await paint();
    surface.takeControl();
    surface.sections.set("/work/0.ts", section);
    await rejected;
    expect(section.restore).not.toHaveBeenCalled();
    surface.dispose();
  });
});
