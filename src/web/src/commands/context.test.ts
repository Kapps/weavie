import { beforeEach, describe, expect, it } from "vitest";
import { evaluateWhen, paneFocusContext, setContext } from "./context";

// The context is module-global; each test sets the keys it needs. Keys default to undefined (falsey).
describe("evaluateWhen", () => {
  beforeEach(() => {
    setContext("a", null);
    setContext("b", null);
    setContext("mode", null);
  });

  it("treats an empty or absent expression as always true", () => {
    expect(evaluateWhen(undefined)).toBe(true);
    expect(evaluateWhen("")).toBe(true);
    expect(evaluateWhen("   ")).toBe(true);
  });

  it("reads a bare key as a truthiness test", () => {
    setContext("a", true);
    expect(evaluateWhen("a")).toBe(true);
    setContext("a", false);
    expect(evaluateWhen("a")).toBe(false);
  });

  it("treats empty string, null, and unset as falsey", () => {
    setContext("a", "");
    expect(evaluateWhen("a")).toBe(false);
    setContext("a", null);
    expect(evaluateWhen("a")).toBe(false);
    expect(evaluateWhen("neverSet")).toBe(false);
  });

  it("negates with a leading !", () => {
    setContext("a", true);
    expect(evaluateWhen("!a")).toBe(false);
    setContext("a", false);
    expect(evaluateWhen("!a")).toBe(true);
  });

  it("compares with == and != against a quoted literal", () => {
    setContext("mode", "edit");
    expect(evaluateWhen("mode == 'edit'")).toBe(true);
    expect(evaluateWhen("mode != 'edit'")).toBe(false);
    expect(evaluateWhen('mode == "view"')).toBe(false);
    expect(evaluateWhen("mode != 'view'")).toBe(true);
  });

  it("an == against an unset key compares to the empty string", () => {
    expect(evaluateWhen("mode == ''")).toBe(true);
    expect(evaluateWhen("mode == 'edit'")).toBe(false);
  });

  it("ANDs clauses, failing if any clause fails", () => {
    setContext("a", true);
    setContext("b", true);
    expect(evaluateWhen("a && b")).toBe(true);
    setContext("b", false);
    expect(evaluateWhen("a && b")).toBe(false);
    expect(evaluateWhen("a && !b")).toBe(true);
  });

  it("combines a comparison with a truthiness clause", () => {
    setContext("mode", "edit");
    setContext("a", true);
    expect(evaluateWhen("a && mode == 'edit'")).toBe(true);
    setContext("a", false);
    expect(evaluateWhen("a && mode == 'edit'")).toBe(false);
  });
});

describe("paneFocusContext", () => {
  it("keeps Close Tool Panel enabled in the palette's prior-focus snapshot", () => {
    const tool = { getAttribute: () => "files" };
    const input = {
      closest: (selector: string) => (selector === "[data-tool]" ? tool : null),
    } as unknown as Element;
    setContext("focusedTool", null);
    expect(evaluateWhen("focusedTool", paneFocusContext(input))).toBe(true);
  });
  it("keeps the legacy agent pane kind while classifying a structured surface", () => {
    const input = elementInPane("terminal:claude", "structured-agent", false);

    expect(paneFocusContext(input)).toEqual({
      focusedTool: null,
      focusedPane: "terminal:claude",
      editorFocused: false,
      terminalFocused: false,
      agentAsideFocused: false,
      agentFindingCardFocused: false,
      agentFindingControlFocused: false,
      agentFocused: true,
      agentComposerFocused: false,
      agentPasteTargetFocused: false,
      commentFocused: false,
      prCommentFocused: false,
      agentSelectionCommentFocused: false,
    });
  });

  it("counts a comment box inside the editor as a comment, not as the editor", () => {
    const pane = elementInPane("editor", "editor", false);
    const input = {
      closest: (selector: string) =>
        selector === "[data-comment-box]" ? pane : pane.closest(selector),
    } as unknown as Element;

    expect(paneFocusContext(pane)).toMatchObject({ editorFocused: true, commentFocused: false });
    expect(paneFocusContext(input)).toMatchObject({ editorFocused: false, commentFocused: true });
  });

  it("only enables composer commands from inside the structured composer", () => {
    const input = elementInPane("terminal:claude", "structured-agent", true);

    expect(paneFocusContext(input).agentComposerFocused).toBe(true);
  });

  it("enables reply paste without enabling main-composer submission", () => {
    const pane = elementInPane("terminal:claude", "structured-agent", false);
    const reply = {
      closest: (selector: string) =>
        selector === "[data-agent-paste-target]" || selector === "[data-agent-aside]"
          ? pane
          : pane.closest(selector),
    } as unknown as Element;
    const context = paneFocusContext(reply);
    expect(context.agentAsideFocused).toBe(true);
    expect(context.agentPasteTargetFocused).toBe(true);
    expect(context.agentComposerFocused).toBe(false);
  });

  it("takes a PR comment box out of editor focus so editor chords don't fire while typing", () => {
    const context = paneFocusContext(elementInPane("editor", "editor", true));
    expect(context.prCommentFocused).toBe(true);
    expect(context.commentFocused).toBe(true);
    expect(context.editorFocused).toBe(false);
  });

  it("keeps review chords out of a comment box even with focus on one of its buttons", () => {
    const button = {
      closest: (selector: string) => (selector === "[data-comment-box]" ? button : null),
    } as unknown as Element;
    expect(paneFocusContext(button)).toMatchObject({
      commentFocused: true,
      agentSelectionCommentFocused: false,
    });
  });

  it("marks a selection comment box as a comment outside every pane", () => {
    const box = {
      closest: (selector: string) =>
        selector === "[data-agent-selection-comment]" || selector === "[data-comment-box]"
          ? box
          : null,
    } as unknown as Element;
    expect(paneFocusContext(box)).toMatchObject({
      focusedPane: null,
      editorFocused: false,
      agentComposerFocused: false,
      commentFocused: true,
      prCommentFocused: false,
      agentSelectionCommentFocused: true,
    });
  });

  it("classifies Claude in the same persisted pane as a terminal surface", () => {
    const pane = elementInPane("terminal:claude", "terminal", false);

    expect(paneFocusContext(pane)).toEqual({
      focusedTool: null,
      focusedPane: "terminal:claude",
      editorFocused: false,
      terminalFocused: true,
      agentAsideFocused: false,
      agentFindingCardFocused: false,
      agentFindingControlFocused: false,
      agentFocused: false,
      agentComposerFocused: false,
      agentPasteTargetFocused: false,
      commentFocused: false,
      prCommentFocused: false,
      agentSelectionCommentFocused: false,
    });
  });
});

function elementInPane(kind: string, surface: string, inComposer: boolean): Element {
  const pane = {
    getAttribute: (name: string) => (name === "data-kind" ? kind : surface),
  } as Element;
  return {
    closest: (selector: string) => {
      if (selector === "[data-kind]") return pane;
      const composer = [
        "[data-agent-composer]",
        "[data-agent-paste-target]",
        "[data-pr-comment-input]",
      ];
      return inComposer && composer.includes(selector) ? pane : null;
    },
  } as unknown as Element;
}
