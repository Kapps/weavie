import { registerSessionFeature } from "../bridge";
import { formatKey } from "../commands/keybindings";
import { findCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { currentEditorOptions, onEditorOptionsChanged } from "../editor-options";
import { isCancellation } from "../lsp/lsp-errors";
import { LinkDroppedError } from "../messaging/message-bus";
import { notify } from "../notify/notify";
import { monaco } from "./monaco-setup";
import { SESSION_FILE_SCHEME, sessionForUri } from "./session-uri-owner";
import { createSpellingActions, type SpellingActions } from "./spell-actions";
import {
  type Misspelling,
  type SpellSpan,
  spellingSpans,
  type TokenizedModel,
  visibleSpellRanges,
} from "./spell-prose";
import { createSpellingTokens } from "./spell-tokens";
import "./spell-check.css";

export interface SpellCheck extends SpellingActions {
  dispose(): void;
}

export function createSpellCheck(editor: monaco.editor.IStandaloneCodeEditor): SpellCheck {
  const decorations = editor.createDecorationsCollection();
  let words: Misspelling[] = [];
  let timer: ReturnType<typeof setTimeout> | undefined;
  let request: AbortController | undefined;
  let disposed = false;
  let validity = new AbortController();

  const setWords = (result: Misspelling[]): void => {
    words = result;
    const keys = findCommand(CommandIds.spellCorrect)?.keys.map(formatKey).join(" / ");
    const hint = `Unrecognized word. Right-click for corrections or to add to a dictionary.${keys ? ` Correct Spelling (${keys}).` : ""}`;
    decorations.set(
      result.map(({ line, offset, word }) => ({
        range: new monaco.Range(line, offset + 1, line, offset + word.length + 1),
        options: {
          description: "spelling",
          inlineClassName: "weavie-misspelling",
          stickiness: monaco.editor.TrackedRangeStickiness.NeverGrowsWhenTypingAtEdges,
          hoverMessage: { value: hint },
        },
      })),
    );
  };

  const check = async (): Promise<void> => {
    const model = editor.getModel() as TokenizedModel | null;
    if (
      model === null ||
      model.uri.scheme !== SESSION_FILE_SCHEME ||
      !currentEditorOptions().spellCheck
    ) {
      return;
    }
    const session = sessionForUri(model.uri);
    if (session === undefined) {
      return;
    }
    const pending = new AbortController();
    request = pending;
    const version = model.getVersionId();
    try {
      const ranges = visibleSpellRanges(editor, model);
      const tokens = await tokensSource.read(model, ranges, pending.signal);
      if (
        pending.signal.aborted ||
        model.isDisposed() ||
        editor.getModel() !== model ||
        model.getVersionId() !== version
      )
        return;
      const spans = spellingSpans(model, ranges, tokens);
      if (spans.length === 0) {
        setWords([]);
        return;
      }
      const result = await session
        .feature("spelling")
        .request<Misspelling[], { spans: SpellSpan[]; locale: string }>(
          "check",
          { spans, locale: currentEditorOptions().spellCheckLocale },
          pending.signal,
        );
      if (
        pending.signal.aborted ||
        model.isDisposed() ||
        editor.getModel() !== model ||
        model.getVersionId() !== version
      ) {
        return;
      }
      setWords(result);
    } catch (error) {
      // A dropped link is the connection notice's to report; the reconnect checks again.
      if (
        !pending.signal.aborted &&
        !isCancellation(error) &&
        !(error instanceof LinkDroppedError)
      ) {
        notify("error", `Spell check failed: ${String(error)}`, "spell-check");
      }
    }
  };

  const schedule = (): void => {
    if (disposed) {
      return;
    }
    clearTimeout(timer);
    request?.abort();
    timer = setTimeout(() => void check(), 100);
  };
  const tokensSource = createSpellingTokens(schedule);
  const invalidateActions = (): void => {
    validity.abort();
    validity = new AbortController();
  };
  const invalidate = (): void => {
    invalidateActions();
    setWords([]);
    schedule();
  };
  const edited = (event: monaco.editor.IModelContentChangedEvent): void => {
    invalidateActions();
    const model = editor.getModel();
    const retained = event.isFlush
      ? []
      : words.flatMap((hit, index) => {
          const previous = new monaco.Range(
            hit.line,
            hit.offset + 1,
            hit.line,
            hit.offset + hit.word.length + 1,
          );
          if (
            event.changes.some(({ range }) =>
              monaco.Range.areIntersectingOrTouching(previous, range),
            )
          )
            return [];
          const range = decorations.getRange(index);
          if (range === null || model?.getValueInRange(range) !== hit.word) return [];
          return [{ line: range.startLineNumber, offset: range.startColumn - 1, word: hit.word }];
        });
    setWords(retained);
    schedule();
  };
  const at = (position: monaco.IPosition | null): Misspelling | undefined =>
    position === null
      ? undefined
      : words.find(
          ({ line, offset, word }) =>
            position.lineNumber === line &&
            position.column > offset &&
            position.column <= offset + word.length + 1,
        );
  const subscriptions = [
    editor.onDidChangeModel(invalidate),
    editor.onDidChangeModelContent(edited),
    editor.onDidChangeModelLanguage(invalidate),
    (
      editor as monaco.editor.IStandaloneCodeEditor & {
        onDidChangeModelTokens(listener: () => void): monaco.IDisposable;
      }
    ).onDidChangeModelTokens(schedule),
    editor.onDidScrollChange(schedule),
    editor.onDidLayoutChange(schedule),
  ];
  const offOptions = onEditorOptionsChanged(invalidate);
  const offSessions = registerSessionFeature((session) => {
    const whenShown = (action: () => void) => (): void => {
      const model = editor.getModel();
      if (model !== null && sessionForUri(model.uri) === session) {
        action();
      }
    };
    const offChanged = session.feature("spelling").on("changed", whenShown(invalidate));
    const offHello = session.connection.onHello(whenShown(schedule));
    return () => {
      offChanged();
      offHello();
    };
  });
  schedule();

  return {
    ...createSpellingActions(editor, at, () => validity.signal),
    dispose: () => {
      disposed = true;
      validity.abort();
      clearTimeout(timer);
      request?.abort();
      for (const subscription of subscriptions) {
        subscription.dispose();
      }
      tokensSource.dispose();
      offOptions();
      offSessions();
      decorations.clear();
    },
  };
}
