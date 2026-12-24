import {
  Check,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  ChevronUp,
  type LucideIcon,
  Redo2,
  RotateCcw,
  Undo2,
  X,
} from "lucide-solid";
import { keyHint } from "../../commands/key-hint";
import { CommandIds } from "../../commands/types";
import { iconElement } from "../icon-element";
import type { ParkedReview, ReviewHistoryState } from "../inline-diff";

/** A shared host has one toolbar even while its owning editor changes. */
export function mountReviewToolbar(host: HTMLElement, toolbar: HTMLElement): void {
  const previous = host.querySelector<HTMLElement>(":scope > .weavie-inline-toolbar");
  if (previous === toolbar) return;
  if (previous === null) host.appendChild(toolbar);
  else previous.replaceWith(toolbar);
}

/** What a toolbar button does and says; without a `run` it shows greyed. */
export interface ToolbarAction {
  title: string;
  run: (() => void) | null;
}

/** The file steps, absent when the review has one file. */
export interface FileSteps {
  prev: () => void;
  next: () => void;
}

const DISABLED_HINT = "Step into a change first";

export const makeButton = (
  className: string,
  label: string,
  title: string,
  onClick: () => void,
): HTMLButtonElement => {
  const button = document.createElement("button");
  button.type = "button";
  button.className = className;
  button.textContent = label;
  button.title = title;
  button.addEventListener("click", () => onClick());
  return button;
};

export const iconButton = (
  className: string,
  icon: LucideIcon,
  { title, run }: ToolbarAction,
): HTMLButtonElement => {
  const button = makeButton(className, "", title, () => run?.());
  button.append(iconElement(icon));
  button.disabled = run === null;
  return button;
};

const buttonGroup = (...buttons: HTMLElement[]): HTMLElement => {
  const group = document.createElement("span");
  group.className = "ui-button-group";
  group.append(...buttons);
  return group;
};

const divider = (): HTMLElement => {
  const rule = document.createElement("span");
  rule.className = "weavie-inline-divider";
  return rule;
};

// Every toolbar button advertises its shortcut on hover ("<label> (<shortcut>)") using the command's
// effective keys; unbound commands show just the label.
export const withShortcut = (label: string, commandId: string): string => {
  return label + keyHint(commandId);
};

export const createToolbar = (): HTMLElement => {
  const bar = document.createElement("div");
  bar.className = "weavie-inline-toolbar";
  return bar;
};

/** The file steps around what the bar is about. */
export const aroundFileSteps = (files: FileSteps | null, label: HTMLElement): HTMLElement[] =>
  files === null
    ? [label]
    : [
        iconButton("weavie-inline-file ui-button", ChevronLeft, {
          title: withShortcut("Previous file", CommandIds.reviewPrevFile),
          run: files.prev,
        }),
        label,
        iconButton("weavie-inline-file ui-button", ChevronRight, {
          title: withShortcut("Next file", CommandIds.reviewNextFile),
          run: files.next,
        }),
      ];

export const changeSteps = (prev: ToolbarAction, next: ToolbarAction): HTMLElement =>
  buttonGroup(
    iconButton("weavie-inline-nav ui-button", ChevronUp, prev),
    iconButton("weavie-inline-nav ui-button", ChevronDown, next),
  );

/** Keep beside Revert, or beside Reject for a proposal, which isn't on disk to revert. */
export const decisionButtons = (
  keep: ToolbarAction | null,
  undo: { kind: "revert" | "reject"; action: ToolbarAction } | null,
): HTMLElement => {
  const buttons: HTMLElement[] = [];
  if (keep !== null)
    buttons.push(iconButton("weavie-inline-accept ui-button ui-button-primary", Check, keep));
  if (undo !== null)
    buttons.push(
      iconButton(
        "weavie-inline-reject ui-button ui-button-danger",
        undo.kind === "revert" ? RotateCcw : X,
        undo.action,
      ),
    );
  return buttonGroup(...buttons);
};

/** The button naming what Keep and Revert act on. */
export const scopeButton = (scope: string, { title, run }: ToolbarAction): HTMLButtonElement => {
  const button = makeButton("weavie-inline-scope-btn ui-button", scope, title, () => run?.());
  button.append(iconElement(ChevronDown));
  button.disabled = run === null;
  return button;
};

export interface ReviewToolbar {
  bar: HTMLElement;
  note: HTMLElement;
  dots: HTMLElement;
  undo: HTMLButtonElement;
  redo: HTMLButtonElement;
}

/** The review's one toolbar shape, before and after stepping into a change. */
export function createReviewToolbar(spec: {
  name: string;
  files: FileSteps | null;
  steps: HTMLElement;
  /** What the surface adds beside the change steps. */
  items: HTMLElement[];
  scope: HTMLElement;
  decisions: HTMLElement;
  undo: () => void;
  redo: () => void;
}): ReviewToolbar {
  const bar = createToolbar();
  const stack = document.createElement("div");
  stack.className = "weavie-inline-stack";
  const name = document.createElement("span");
  name.className = "weavie-inline-stack-name";
  name.textContent = spec.name;
  const note = document.createElement("span");
  note.className = "weavie-inline-stack-sub";
  stack.append(name, note);
  const dots = document.createElement("span");
  dots.className = "weavie-inline-dots";
  // The generic Undo reverses the most recent of either kind; its tooltip names the two type-split chords.
  const undo = iconButton("weavie-inline-hist ui-button", Undo2, {
    title: `Undo last review action — ${withShortcut("keep", CommandIds.undoKeep)}, ${withShortcut("revert", CommandIds.undoRevert)}`,
    run: spec.undo,
  });
  const redo = iconButton("weavie-inline-hist ui-button", Redo2, {
    title: withShortcut("Redo review action", CommandIds.redoReview),
    run: spec.redo,
  });
  bar.append(
    ...aroundFileSteps(spec.files, stack),
    dots,
    spec.steps,
    ...spec.items,
    divider(),
    spec.scope,
    spec.decisions,
    divider(),
    buttonGroup(undo, redo),
  );
  return { bar, note, dots, undo, redo };
}

/** The toolbar at change zero: stepping in brings the scope, Keep and Revert to life. */
export function createParkedToolbar(
  summary: Pick<ParkedReview, "fileCount">,
  actions: { stepIn(): void; nextFile(): void; prevFile(): void; undo(): void; redo(): void },
  history: ReviewHistoryState,
): ReviewToolbar {
  const stepIn = (command: string): ToolbarAction => ({
    title: withShortcut("Review changes", command),
    run: actions.stepIn,
  });
  const inert = { title: withShortcut(DISABLED_HINT, CommandIds.nextChange), run: null };
  const toolbar = createReviewToolbar({
    name: "Review changes",
    files: summary.fileCount > 1 ? { prev: actions.prevFile, next: actions.nextFile } : null,
    steps: changeSteps(stepIn(CommandIds.prevChange), stepIn(CommandIds.nextChange)),
    items: [],
    scope: scopeButton("Change", inert),
    decisions: decisionButtons(inert, { kind: "revert", action: inert }),
    undo: actions.undo,
    redo: actions.redo,
  });
  toolbar.note.textContent = `${summary.fileCount} file${summary.fileCount === 1 ? "" : "s"} · press ↓ to start`;
  toolbar.undo.disabled = !history.canUndo;
  toolbar.redo.disabled = !history.canRedo;
  return toolbar;
}

/** Navigation at change zero is shared by file and multi-file review presentations. */
export function createParkedNavigation(summary: ParkedReview) {
  const run = (action: () => void): boolean => {
    action();
    return true;
  };
  return {
    nextChange: () => run(summary.stepIn),
    prevChange: () => run(summary.stepIn),
    accept: () => run(summary.stepIn),
    nextFile: () => run(summary.nextFile),
    prevFile: () => run(summary.prevFile),
  };
}
