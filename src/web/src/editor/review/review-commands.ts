import { type ClientSession, isSelected } from "../../bridge";
import type { CommandCapture, CommandHandler } from "../../commands/registry";
import { CommandIds } from "../../commands/types";
import type { EditorController } from "../editor-controller";
import type { InlineDiffActions } from "../inline-diff";
import { activeTabFor } from "../session-store";
import { commandPath } from "../tab-command-bindings";
import { pullPullRequest } from "./review-updates";

export type ReviewCommandBinding = readonly [id: string, capture: CommandCapture];

/** The chapter a chapter command names, or undefined for the one on screen. */
const chapterArg = (args: unknown): number | undefined => {
  const id = (args as { chapter?: unknown } | undefined)?.chapter;
  return typeof id === "number" ? id : undefined;
};

export function reviewCommandBindings(editor: EditorController): ReviewCommandBinding[] {
  const atView =
    (action: keyof InlineDiffActions): CommandCapture =>
    ({ session }) => {
      const tab = session === null ? undefined : activeTabFor(session);
      const presentation = tab?.presentation;
      const run = presentation?.actions()?.[action];
      if (run === undefined && session !== null) {
        if (action === "undoKeep") return () => editor.review.undoKeep(session);
        if (action === "undoRevert") return () => editor.review.undoRevert(session);
        if (action === "redoReview") return () => editor.review.redo(session);
      }
      return () => {
        if (run === undefined || presentation === undefined) return false;
        if (
          session === null ||
          presentation.signal.aborted ||
          !isSelected(session) ||
          activeTabFor(session) !== tab
        )
          throw new Error("The review connection for this command is no longer displayed.");
        return run();
      };
    };
  const forSession =
    (
      action: (
        session: ClientSession,
        path: string | undefined,
        args: unknown,
      ) => ReturnType<CommandHandler>,
    ): CommandCapture =>
    ({ session }, args) => {
      const path =
        commandPath(args) ??
        (session === null ? undefined : activeTabFor(session)?.presentation?.capture().text?.path);
      return () => session !== null && action(session, path, args);
    };
  // Acts only while the presentation it was captured on is still the one displayed.
  const whileDisplayed =
    (inner: CommandCapture): CommandCapture =>
    (context, args) => {
      const { session } = context;
      const tab = session === null ? undefined : activeTabFor(session);
      const presentation = tab?.presentation;
      const run = inner(context, args);
      return () =>
        session !== null &&
        presentation !== undefined &&
        !presentation.signal.aborted &&
        isSelected(session) &&
        activeTabFor(session) === tab &&
        run(args, context);
    };
  const atUnifiedFile = (
    action: (session: ClientSession, path: string | undefined) => boolean,
  ): CommandCapture => whileDisplayed(forSession(action));
  return [
    ...(
      [
        [CommandIds.nextChange, "nextChange"],
        [CommandIds.prevChange, "prevChange"],
        [CommandIds.acceptChange, "accept"],
        [CommandIds.rejectChange, "reject"],
        [CommandIds.reviewNextFile, "nextFile"],
        [CommandIds.reviewPrevFile, "prevFile"],
        [CommandIds.undoKeep, "undoKeep"],
        [CommandIds.undoRevert, "undoRevert"],
        [CommandIds.redoReview, "redoReview"],
      ] satisfies [string, keyof InlineDiffActions][]
    ).map(([id, action]): ReviewCommandBinding => [id, atView(action)]),
    [CommandIds.undoChange, forSession((session) => editor.review.revert(session))],
    [CommandIds.keepFile, forSession((session, path) => editor.review.keepFile(session, path))],
    [CommandIds.revertFile, forSession((session, path) => editor.review.revertFile(session, path))],
    [CommandIds.reviewClose, forSession((session) => editor.review.close(session))],
    [CommandIds.keepAll, forSession((session) => editor.review.keepAll(session))],
    [
      CommandIds.pullPullRequest,
      forSession((session) => pullPullRequest(session, editor.flushSession)),
    ],
    [
      CommandIds.reviewToggleFile,
      atUnifiedFile((session, path) => editor.review.toggleFileCollapsed(session, path)),
    ],
    [
      CommandIds.reviewToggleContext,
      atUnifiedFile((session, path) => editor.review.toggleFileContext(session, path)),
    ],
    [
      CommandIds.reviewToggleTests,
      atUnifiedFile((session, path) => editor.review.toggleFileTests(session, path)),
    ],
    [
      CommandIds.reviewGoToFile,
      whileDisplayed(({ session }, args) => {
        const goToFile =
          session === null ? undefined : activeTabFor(session)?.presentation?.actions()?.goToFile;
        return () => goToFile?.(commandPath(args)) ?? false;
      }),
    ],
    ...(
      [
        [CommandIds.reviewShowFiles, "files"],
        [CommandIds.reviewShowChapters, "chapters"],
        [CommandIds.reviewShowChapter, "chapter"],
      ] as const
    ).map(
      ([id, order]): ReviewCommandBinding => [
        id,
        forSession((session) => editor.review.setOrder(session, order)),
      ],
    ),
    [
      CommandIds.reviewKeepChapter,
      whileDisplayed(({ session }, args) => {
        const keepChapter =
          session === null
            ? undefined
            : activeTabFor(session)?.presentation?.actions()?.keepChapter;
        return () => keepChapter?.(chapterArg(args)) ?? false;
      }),
    ],
    ...(
      [
        [CommandIds.reviewNextChapter, 1],
        [CommandIds.reviewPrevChapter, -1],
      ] as const
    ).map(
      ([id, delta]): ReviewCommandBinding => [
        id,
        whileDisplayed(({ session }, args) => {
          const stepChapter =
            session === null
              ? undefined
              : activeTabFor(session)?.presentation?.actions()?.stepChapter;
          return () => stepChapter?.(delta, chapterArg(args)) ?? false;
        }),
      ],
    ),
    [CommandIds.reviewOverview, forSession((session) => editor.showReviewOverview(session))],
    [
      CommandIds.reviewOpen,
      forSession((session, _path, args) => {
        const path = commandPath(args);
        if (path === undefined) return editor.review.switchView(session);
        const line = (args as { line?: unknown } | undefined)?.line;
        return editor.openReview(session, path, typeof line === "number" ? line : undefined);
      }),
    ],
  ];
}
