import { ICodeEditorService } from "@codingame/monaco-vscode-api/vscode/vs/editor/browser/services/codeEditorService.service";
import {
  FileOperationError,
  FileOperationResult,
} from "@codingame/monaco-vscode-api/vscode/vs/platform/files/common/files";
import { carriedEdits, sessionNeedsReload, storeCarriedEdits } from "./carried-edits";
import type { TextEditorConnection } from "./editor-context";
// Monaco + the monaco-vscode-api service layer are the heaviest code in the app, so this module is dynamically
// imported (App.tsx onMount) into a chunk that loads after the shell paints. The shell reaches everything
// Monaco-touching through the EditorHost handle.
//
// File models are real VSCode working copies (one per URI, reused): opened via createModelReference through the
// host-backed file:// provider, saved through it on weavie's debounce, reloaded on fs-change. See
// host-file-provider.ts and docs/specs/file-management-and-sessions.md.

import {
  getService,
  ITextFileService,
  ITextModelService,
} from "@codingame/monaco-vscode-api/services";
import { type ClientSession, isSelected, log } from "../bridge";
import { startLanguageServices } from "../lsp/lsp-client";
import { installReferenceCommands } from "../lsp/reference-commands";
import { nextPaint } from "../next-paint";
import { installTestLenses } from "../tests/test-lens";
import { setDirtyPath } from "./dirty-store";
import { editorContexts } from "./editor-context";
import { connectTextEditor } from "./editor-contributions";
import { dismissInlineRepliesOn } from "./inline-replies/inline-replies-store";
import { createEditor, monaco } from "./monaco-setup";
import { previewKindOf } from "./preview/preview-registry";
import { REVEAL_SCROLL } from "./reveal-scroll";
import { activeTabFor, type Placement, promoteFor, tabOwnerFor } from "./session-store";
import {
  fileFailure,
  fileName,
  SESSION_FILE_SCHEME,
  sessionFileUri,
  sessionForUri,
  sessionOwnsUri,
  sessionUriHostPath,
} from "./session-uri";
import { initEditorServices } from "./vscode-services";

// A resolved, refcounted model reference held for an open file. Disposing it drops a refcount; the model is
// freed only when no reference remains, so a feature's transient createModelReference never frees ours.
type ModelRef = Awaited<ReturnType<ITextModelService["createModelReference"]>>;

/** One unified-review model: a live working copy when present, otherwise a read-only deleted snapshot. */
export interface ReviewCopy {
  model: monaco.editor.ITextModel;
  editable: boolean;
}

/** Owns every model reference acquired by one mounted review or walkthrough. */
export interface FileModelScope {
  /** The live file, or, for a file that is gone (`deleted` not null), a read-only copy holding `deleted`. */
  open(path: string, deleted: string | null): Promise<ReviewCopy>;
  dispose(): void;
}

// Scheme for the transient openDiff review model. Not `file://`, so it's never a working copy, never resolved
// by the host file provider, and never the active editor — a review can't dirty or collide with the real file.
const REVIEW_SCHEME = "weavie-review";

// Open working copies belong to their tabs across session switches. Keeping their references on `window` also
// lets a Vite hot reload rebuild the widget without dropping unsaved edits or rereading from disk.
declare global {
  interface Window {
    __WEAVIE_EDITOR_REFS__?: Map<string, ModelRef>;
  }
}

export type EditorShowResult =
  | { kind: "shown"; connection: TextEditorConnection; line: number | undefined }
  | { kind: "superseded" }
  | { kind: "failed" };

/** The live editor, plus the operations the shell drives it with (open a file, review a diff, tear down). */
export interface EditorHost {
  readonly editor: monaco.editor.IStandaloneCodeEditor;
  /**
   * Switches the editor to a file working copy; `placement` reveals a line/selection or restores the tab's saved
   * view state. Returns the exact mounted connection, or an explicit superseded/failed outcome.
   */
  show(
    session: ClientSession,
    path: string,
    placement: Placement,
    signal: AbortSignal,
  ): Promise<EditorShowResult>;
  /**
   * Closes a tab: flushes its pending save, then releases its refcounted working-copy reference (the only site
   * that disposes one, never dispose()). The caller must switch the editor off this model first. Pass `discard`
   * to skip the flush (a scratch buffer being discarded/converted, whose temp file is deleted host-side).
   */
  closeFile(session: ClientSession, path: string, discard?: boolean): void;
  /** The current text of an open file's working copy (for a scratch save / discard check), or undefined. */
  contentOf(session: ClientSession, path: string): string | undefined;
  /** Cancels a file's pending debounced save (so no autosave fires while a scratch save dialog is open). */
  cancelSave(session: ClientSession, path: string): void;
  /**
   * Flushes a file's pending debounced save and resolves once it lands, so a host action that reads the file
   * next (a per-hunk revert's guard) sees current content. No-op when not dirty.
   */
  flush(session: ClientSession, path: string): Promise<void>;
  /**
   * Flushes every dirty working copy to its editor-owning backend and resolves once all saves land. Called
   * before a cross-backend switch so unsaved edits persist on their own host.
   */
  flushDirty(): Promise<void>;
  /** Flushes dirty working copies belonging to one exact session before that backend is torn down. */
  flushSession(session: ClientSession): Promise<void>;
  /** Creates one model-reference scope owned by a mounted surface: a unified review or a walkthrough. */
  createFileModelScope(session: ClientSession): FileModelScope;
  /** Clears the editor to an empty pane (the last tab was closed). */
  clear(): void;
  /** Releases working copies no longer owned by one of the session's open file tabs. */
  reconcileSession(session: ClientSession, openPaths: readonly string[]): void;
  /** Stores `session`'s unsaved text in its slot draft, so a replacement incarnation can take it over. */
  carryEdits(session: ClientSession): void;
  /** Carries `session`'s unsaved text and leaves its closing working copies clean. */
  retireEdits(session: ClientSession): void;
  /** Writes text carried from `session`'s previous incarnation through its own working copies. */
  restoreEdits(session: ClientSession): Promise<void>;
  /**
   * Begins an inline review of an openDiff proposal in a transient model (the working copy is left untouched),
   * shows `proposed` revealed at 1-based `line`, and returns the model's URI so the caller renders the diff over it.
   */
  beginReview(session: ClientSession, path: string, proposed: string, line: number): string;
  /**
   * Ends an inline review and returns the proposal's final content. Restores the editor off the review model:
   * to the file's working copy when open, else a kept proposal keeps showing, a rejected one returns to the
   * prior view. Disposes the review model.
   */
  endReview(session: ClientSession, path: string, keep: boolean, original: string): string;
  /**
   * Tears the host down: flushes pending saves, drops all subscriptions (including on models that outlive the
   * widget), disposes the editor. Working copies and references persist on window so the next host reattaches.
   */
  dispose(): void;
}

/** A real user file worth saving / reporting as active: a `file://` model (the editor's working copies). */
function isUserFileModel(model: monaco.editor.ITextModel): boolean {
  return model.uri.scheme === SESSION_FILE_SCHEME && sessionForUri(model.uri) !== undefined;
}

/**
 * Brings up the editor: initializes the VSCode services (must precede editor creation), creates the editor in
 * `container`, wires lazy per-language LSP. `onSaveError` / `onOpenError` surface a failed save / open as a
 * toast so neither strands silently. The callbacks return viewport history and Monaco-initiated destinations to
 * the controller, which owns navigation and tab state.
 */
export async function createEditorHost(
  container: HTMLElement,
  hasDiffForUri: (uri: string) => boolean,
  onSaveError: (message: string) => void,
  onOpenError: (message: string) => void,
  onOpenEditor: (destination: {
    session: ClientSession;
    path: string;
    selection: monaco.IRange | undefined;
    source: TextEditorConnection;
  }) => Promise<TextEditorConnection | undefined>,
): Promise<EditorHost> {
  await initEditorServices();
  const textModelService = await getService(ITextModelService);
  const textFileService = await getService(ITextFileService);
  const editor = createEditor(container);

  // Open file working copies survive a hot reload on this window-scoped map; first host creates it.
  window.__WEAVIE_EDITOR_REFS__ ??= new Map<string, ModelRef>();
  const refs = window.__WEAVIE_EDITOR_REFS__;

  // Don't yank focus if the user has already clicked into a terminal while the editor was loading: only claim
  // focus when nothing else has it.
  if (document.activeElement === null || document.activeElement === document.body) {
    editor.focus();
  }

  // Lazy per-language LSP via the bridge (no-op without bridge config); a client connects the first time a
  // document of its language is open. Fire-and-forget: services are already up here (we just awaited them), so
  // its internal initEditorServices() await resolves at once.
  void startLanguageServices();

  // Run-test lenses on test files (fed by LSP document symbols + the workspace test profile). Idempotent —
  // guarded against a second install across a hot reload.
  installTestLenses();

  // Bridge the LSP "N Reference(s)" CodeLens commands to Monaco's references peek (idempotent). Otherwise the
  // click no-ops: csharp-ls sends an unregistered command id, and the TypeScript ecosystem sends args Monaco's
  // built-in handler can't consume.
  installReferenceCommands();

  let textBinding: ReturnType<typeof connectTextEditor> | undefined;
  const bindModel = (): void => {
    textBinding?.dispose();
    textBinding = undefined;
    const model = editor.getModel();
    if (model === null) return;
    const session = sessionForUri(model.uri);
    if (session === undefined) return;
    const tab = isUserFileModel(model)
      ? tabOwnerFor(session, sessionUriHostPath(model.uri))
      : activeTabFor(session);
    if (tab === undefined) return;
    textBinding = connectTextEditor({
      scrollOwner: "editor",
      inDiff: () => hasDiffForUri(model.uri.toString()),
      session,
      tab,
      editor,
      model,
      capture: () =>
        !isUserFileModel(model)
          ? undefined
          : {
              path: sessionUriHostPath(model.uri),
              line: editor.getPosition()?.lineNumber ?? 1,
              viewState: editor.saveViewState(),
            },
      restore: (location) => {
        if (location.viewState != null) editor.restoreViewState(location.viewState);
        else editor.setPosition({ lineNumber: location.line, column: 1 });
      },
    });
  };

  // Reflect the SETTLED active model onto the container as data-active-file — the only signal for WHICH file the
  // editor is actually showing now. The tab's active state and the optimistic currentFile both flip before the
  // async model swap (a host round-trip) lands, so neither can stand in for it. Drives e2e waits and doubles as
  // a debugging aid; cleared for the review model, overlay tabs, and the empty pane (no file model).
  const reflectActiveFile = (): void => {
    const model = editor.getModel();
    if (model !== null && isUserFileModel(model)) {
      container.dataset.activeFile = sessionUriHostPath(model.uri);
    } else {
      delete container.dataset.activeFile;
    }
  };

  const disposables: monaco.IDisposable[] = [
    editor.onDidChangeModel(bindModel),
    editor.onDidChangeModel(reflectActiveFile),
    { dispose: () => textBinding?.dispose() },
  ];

  // Mirror each working copy's dirty state into the dirty store so the tab strip shows an unsaved `*` (the error
  // gate below can hold a flush back). Seed from in-memory models (covers a hot reload), then track changes.
  for (const model of textFileService.files.models) {
    const session = sessionForUri(model.resource);
    if (session !== undefined) {
      setDirtyPath(session, sessionUriHostPath(model.resource), model.isDirty());
    }
  }
  disposables.push(
    textFileService.files.onDidChangeDirty((model) => {
      const session = sessionForUri(model.resource);
      if (session !== undefined) {
        setDirtyPath(session, sessionUriHostPath(model.resource), model.isDirty());
      }
    }),
  );

  // Save: debounce-flush the working copy to disk so embedded Claude (which reads disk) sees current state. A
  // blind overwrite (ignoreModifiedSince) — weavie's buffer is authoritative; the isDirty guard skips no-op saves.
  const saveAttached = new WeakSet<monaco.editor.ITextModel>();
  const saveTimers = new Map<string, ReturnType<typeof setTimeout>>();

  // Error gate (clean → erroring): hold a flush while the file shows error markers AND its last saved state was
  // clean, up to ERROR_HOLD_MS, so a just-broken edit doesn't hit disk where Claude reads it. Already-erroring
  // files save normally; a held edit releases the moment errors clear (onDidChangeMarkers below). Best-effort:
  // LSP diagnostics lag keystrokes, so a flush can still race ahead of a just-broken edit.
  const ERROR_HOLD_MS = 1500;
  // Whether the last flush persisted erroring content (drives the clean → erroring test); and, per held key,
  // when withholding began.
  const savedHadErrors = new Map<string, boolean>();
  const holdingSince = new Map<string, number>();

  const hasErrors = (uri: monaco.Uri): boolean =>
    monaco.editor
      .getModelMarkers({ resource: uri })
      .some((marker) => marker.severity === monaco.MarkerSeverity.Error);

  // Drop a key's pending debounced save and release any error-hold, leaving nothing to fire later.
  const cancelPendingSave = (key: string): void => {
    const timer = saveTimers.get(key);
    if (timer !== undefined) {
      clearTimeout(timer);
      saveTimers.delete(key);
    }
    holdingSince.delete(key);
  };

  // Surface a failed working-copy save to both the dev log and the user-facing toast (onSaveError).
  const reportSaveError = (key: string, error: unknown): void => {
    const uri = monaco.Uri.parse(key);
    reportSaveFailure(uri, `Couldn't save ${fileFailure(uri, error)}`);
  };

  const reportSaveFailure = (uri: monaco.Uri, message: string): void => {
    log("error", message);
    const owner = sessionForUri(uri);
    if (owner === undefined || !sessionNeedsReload(owner)) {
      onSaveError(message);
    }
  };

  const flushSave = (key: string): void => {
    const timer = saveTimers.get(key);
    if (timer !== undefined) {
      clearTimeout(timer);
      saveTimers.delete(key);
    }
    const uri = monaco.Uri.parse(key);
    if (!textFileService.isDirty(uri)) {
      holdingSince.delete(key);
      return;
    }
    const errored = hasErrors(uri);
    if (errored && !(savedHadErrors.get(key) ?? false)) {
      // Clean → erroring: hold the flush, bounded by ERROR_HOLD_MS. onDidChangeMarkers retries when errors
      // clear; this timer is the fallback that saves anyway if they don't.
      const since = holdingSince.get(key) ?? Date.now();
      holdingSince.set(key, since);
      const elapsed = Date.now() - since;
      if (elapsed < ERROR_HOLD_MS) {
        saveTimers.set(
          key,
          setTimeout(() => flushSave(key), ERROR_HOLD_MS - elapsed),
        );
        return;
      }
    }
    holdingSince.delete(key);
    savedHadErrors.set(key, errored);
    void textFileService
      .save(uri, { ignoreModifiedSince: true, ignoreErrorHandler: true })
      .catch((error: unknown) => reportSaveError(key, error));
  };

  // Release a held flush as soon as a file's errors clear, rather than waiting for the next keystroke or the
  // ERROR_HOLD_MS fallback. Only touches files being held, so it's cheap on every marker update.
  disposables.push(
    monaco.editor.onDidChangeMarkers((resources) => {
      for (const resource of resources) {
        const key = resource.toString();
        if (holdingSince.has(key) && !hasErrors(resource)) {
          flushSave(key);
        }
      }
    }),
  );

  const attachSave = (model: monaco.editor.ITextModel): void => {
    if (saveAttached.has(model) || !isUserFileModel(model)) {
      return;
    }
    saveAttached.add(model);
    const key = model.uri.toString();
    disposables.push(
      model.onDidChangeContent(() => {
        // Only a real user edit dirties the working copy; a host-driven reload/revert doesn't, so skip it.
        if (!textFileService.isDirty(model.uri)) {
          return;
        }
        // A real edit promotes a preview tab to persistent (no-op once persistent).
        const session = sessionForUri(model.uri);
        if (session !== undefined) {
          promoteFor(session, sessionUriHostPath(model.uri));
        }
        const delay = editor.getModel() === model ? 250 : 600;
        const pending = saveTimers.get(key);
        if (pending !== undefined) {
          clearTimeout(pending);
        }
        saveTimers.set(
          key,
          setTimeout(() => flushSave(key), delay),
        );
      }),
      model.onWillDispose(() => {
        const pending = saveTimers.get(key);
        if (pending !== undefined) {
          clearTimeout(pending);
          saveTimers.delete(key);
        }
        holdingSince.delete(key);
        savedHadErrors.delete(key);
      }),
    );
  };

  // Each scope holds an independent lease; concurrent opens adopt only one reference within that scope.
  const acquireRef = async (
    scope: Map<string, ModelRef>,
    uri: monaco.Uri,
    valid: () => boolean,
  ): Promise<ModelRef | undefined> => {
    if (!valid()) return undefined;
    const key = uri.toString();
    let ref = scope.get(key);
    if (ref === undefined) {
      const candidate = await textModelService.createModelReference(uri);
      if (!valid()) {
        candidate.dispose();
        return undefined;
      }
      ref = scope.get(key);
      if (ref === undefined) {
        scope.set(key, candidate);
        ref = candidate;
      } else {
        candidate.dispose();
      }
    }
    attachSave(ref.object.textEditorModel);
    return ref;
  };

  // The single path that swaps the editor to a file working copy (open + restore differ only in `placement`).
  // setModel fires onDidChangeModel, driving the active-editor notification and currentFile tracking by
  // construction. Async opens use openSeq so the latest wins and a slow resolve can't clobber a newer open.
  let openSeq = 0;
  const showFile = async (
    uri: monaco.Uri,
    placement: Placement,
    signal: AbortSignal,
  ): Promise<EditorShowResult> => {
    const owner = sessionForUri(uri);
    if (signal.aborted || owner === undefined || !isSelected(owner)) {
      return { kind: "superseded" };
    }
    const token = ++openSeq;
    try {
      const valid = (): boolean => !signal.aborted && token === openSeq && isSelected(owner);
      const ref = await acquireRef(refs, uri, valid);
      if (ref === undefined || !valid()) return { kind: "superseded" };
      const model = ref.object.textEditorModel;
      if ("fragment" in placement) {
        const fragment = placement.fragment;
        const path = sessionUriHostPath(uri);
        const target = await resolveFragment(model, path, fragment);
        if (!valid()) return { kind: "superseded" };
        if (target === undefined) {
          const tab = tabOwnerFor(owner, path);
          if (tab !== undefined) tab.pendingTarget = undefined;
          placement = { viewState: tab?.entry.viewState ?? null };
          onOpenError(`Couldn't find #${fragment} in ${fileName(uri)}.`);
        } else placement = target;
      }
      editor.setModel(model);
      let line: number | undefined;
      if ("line" in placement) {
        line = placement.line;
        const position = { lineNumber: placement.line, column: placement.column ?? 1 };
        editor.revealPositionInCenter(position, REVEAL_SCROLL);
        editor.setPosition(position);
      } else if ("selection" in placement) {
        line = placement.selection.startLineNumber;
        editor.setSelection(placement.selection);
        editor.revealRangeInCenterIfOutsideViewport(placement.selection, REVEAL_SCROLL);
      } else if (placement.viewState !== null) {
        editor.restoreViewState(placement.viewState as monaco.editor.ICodeEditorViewState);
      }
      if (textBinding === undefined) throw new Error("The opened file has no editor connection.");
      return { kind: "shown", connection: textBinding.connection, line };
    } catch (error) {
      // A genuine read failure. If a newer open superseded this one, stay quiet — it owns the editor. Otherwise
      // error loudly: the model never swapped, so without this the tab would sit blank with no signal.
      if (signal.aborted || token !== openSeq) {
        return { kind: "superseded" };
      }
      log("error", `open failed for ${uri.toString()}: ${String(error)}`);
      onOpenError(`Couldn't open ${fileFailure(uri, error)}`);
      return { kind: "failed" };
    }
  };

  const show = (
    session: ClientSession,
    path: string,
    placement: Placement,
    signal: AbortSignal,
  ): Promise<EditorShowResult> => {
    return showFile(sessionFileUri(session, path), placement, signal);
  };

  // Close a tab: flush any pending save, then release the refcounted reference (only site that disposes one;
  // never dispose(), since a hot reload keeps copies alive on window). Caller switches the editor off first.
  const closeFile = (session: ClientSession, path: string, discard = false): void => {
    const key = sessionFileUri(session, path).toString();
    if (discard) {
      // Discarded/converted scratch: drop the pending save instead of flushing — its temp file is being
      // deleted host-side, so a flush would be wasted or re-create the file.
      cancelPendingSave(key);
      dismissInlineRepliesOn(session, sessionFileUri(session, path));
    } else {
      flushSave(key);
    }
    const ref = refs.get(key);
    if (ref !== undefined) {
      // A dirty copy is never disposed, so a discarded one goes clean first or later saves would try it forever.
      if (discard)
        void textFileService.files.get(ref.object.textEditorModel.uri)?.revert({ soft: true });
      ref.dispose();
      refs.delete(key);
    }
    // Disposing a model doesn't reliably fire onDidChangeDirty(false), so a discarded (or error-held) dirty
    // file would leave a phantom `*` in the dirty store that resurrects on reopen. Clear it explicitly.
    setDirtyPath(session, path, false);
  };

  const carryEdits = (session: ClientSession): void => {
    const edits = carriedEdits(session);
    for (const model of textFileService.files.models) {
      const uri = model.resource;
      if (!sessionOwnsUri(session, uri)) continue;
      const path = sessionUriHostPath(uri);
      if (textFileService.isDirty(uri) && model.textEditorModel !== null) {
        cancelPendingSave(uri.toString());
        edits[path] = model.textEditorModel.getValue();
      } else {
        delete edits[path];
      }
    }
    storeCarriedEdits(session, edits);
  };

  // The text lives in the draft now, so the retiring working copy can go clean and be disposed.
  const retireEdits = (session: ClientSession): void => {
    carryEdits(session);
    for (const model of textFileService.files.models) {
      if (sessionOwnsUri(session, model.resource) && textFileService.isDirty(model.resource)) {
        void model.revert({ soft: true });
      }
    }
  };

  // Each entry leaves the draft once its own write lands or its file is gone, and only if nothing newer replaced it.
  const restoreEdits = async (session: ClientSession): Promise<void> => {
    for (const [path, text] of Object.entries(carriedEdits(session))) {
      if (session.signal.aborted) return;
      const uri = sessionFileUri(session, path);
      try {
        const model = (await acquireRef(refs, uri, () => !session.signal.aborted))?.object
          .textEditorModel;
        if (model !== undefined && model.getValue() !== text) {
          model.setValue(text);
        }
        cancelPendingSave(uri.toString());
        await textFileService.save(uri, { ignoreModifiedSince: true, ignoreErrorHandler: true });
      } catch (error) {
        // Text carried for a file that no longer exists can never be restored, so it leaves too.
        const gone =
          error instanceof FileOperationError &&
          error.fileOperationResult === FileOperationResult.FILE_NOT_FOUND;
        if (!gone) {
          reportSaveError(uri.toString(), error);
          continue;
        }
        reportSaveFailure(
          uri,
          `Dropped unsaved changes to ${fileName(uri)}: the file no longer exists`,
        );
      }
      const remaining = carriedEdits(session);
      if (remaining[path] === text) {
        delete remaining[path];
        storeCarriedEdits(session, remaining);
      }
    }
  };

  // The current text of an open working copy (seeds a scratch "save as" and decides whether a scratch close
  // needs a discard confirm). Undefined when the file isn't open as a working copy.
  const contentOf = (session: ClientSession, path: string): string | undefined => {
    const key = sessionFileUri(session, path).toString();
    return refs.get(key)?.object.textEditorModel.getValue();
  };

  // Flush a file's pending save and await it landing on disk. Used before a per-hunk revert so the host's
  // optimistic-concurrency guard reads current content, not a version the debounce hasn't written. No-op when clean.
  const flush = async (session: ClientSession, path: string): Promise<void> => {
    const key = sessionFileUri(session, path).toString();
    cancelPendingSave(key);
    const uri = monaco.Uri.parse(key);
    if (!textFileService.isDirty(uri)) {
      return;
    }
    await textFileService.save(uri, { ignoreModifiedSince: true, ignoreErrorHandler: true });
  };

  // Cancel a file's pending debounced save. Called before opening the native scratch save dialog so an
  // in-flight autosave can't re-create the temp file after the host has saved + deleted it.
  const cancelSave = (session: ClientSession, path: string): void => {
    cancelPendingSave(sessionFileUri(session, path).toString());
  };

  // Each mounted unified review owns an exact scope. An old surface's late cleanup can therefore release only
  // its own references, never the copies a rapidly-mounted successor just acquired.
  const reviewScopes = new Set<() => void>();
  let reviewScopeSequence = 0;
  const createFileModelScope = (session: ClientSession): FileModelScope => {
    const refsByUri = new Map<string, ModelRef>();
    // Each deleted file's read-only copies, by the text they hold.
    const snapshots = new Map<string, Map<string, monaco.editor.ITextModel>>();
    const scope = ++reviewScopeSequence;
    let disposed = false;
    const dispose = (): void => {
      if (disposed) {
        return;
      }
      disposed = true;
      reviewScopes.delete(dispose);
      for (const [key, ref] of refsByUri) {
        flushSave(key);
        ref.dispose();
      }
      refsByUri.clear();
      for (const copies of snapshots.values()) {
        for (const model of copies.values()) model.dispose();
      }
      snapshots.clear();
    };
    reviewScopes.add(dispose);

    return {
      open: async (path, deleted) => {
        if (disposed || session.signal.aborted) {
          throw new Error("the review closed while this file was loading");
        }
        const fileUri = sessionFileUri(session, path);
        const key = fileUri.toString();
        if (deleted !== null) {
          const copies = snapshots.get(key) ?? new Map<string, monaco.editor.ITextModel>();
          snapshots.set(key, copies);
          const held = copies.get(deleted);
          if (held !== undefined) {
            return { model: held, editable: false };
          }
          const uri = fileUri.with({
            scheme: REVIEW_SCHEME,
            query: `deleted=${scope}.${copies.size}`,
          });
          const model = monaco.editor.createModel(deleted, undefined, uri);
          copies.set(deleted, model);
          return { model, editable: false };
        }

        const ref = await acquireRef(
          refsByUri,
          fileUri,
          () => !disposed && !session.signal.aborted,
        );
        if (ref === undefined) throw new Error("the review closed while this file was loading");
        return { model: ref.object.textEditorModel, editable: true };
      },
      dispose,
    };
  };

  const disposeReviewScopes = (): void => {
    for (const dispose of [...reviewScopes]) {
      dispose();
    }
  };

  const clear = (): void => {
    openSeq += 1;
    editor.setModel(null);
  };

  const reconcileSession = (session: ClientSession, openPaths: readonly string[]): void => {
    const retained = new Set(openPaths.map((path) => sessionFileUri(session, path).toString()));
    const activeModel = editor.getModel();
    if (
      activeModel !== null &&
      activeModel.uri.scheme === SESSION_FILE_SCHEME &&
      sessionOwnsUri(session, activeModel.uri) &&
      !retained.has(activeModel.uri.toString())
    ) {
      clear();
    }
    for (const key of [...refs.keys()]) {
      const uri = monaco.Uri.parse(key);
      if (sessionOwnsUri(session, uri) && !retained.has(key)) {
        closeFile(session, sessionUriHostPath(uri));
      }
    }
  };

  // Flush matching dirty working copies and resolve only when every write lands. A failure is surfaced and
  // propagated so callers cannot release a model or tear down its backend after losing an edit.
  const flushDirtyFor = async (owner: ClientSession | null): Promise<void> => {
    const saves: Promise<void>[] = [];
    // Review scopes hold independent references, so enumerate the authoritative working-copy service rather
    // than just the tab reference map.
    for (const model of textFileService.files.models) {
      const uri = model.resource;
      const key = uri.toString();
      const session = sessionForUri(uri);
      // A session awaiting reload can't save; its text waits for the reload and must not hold others hostage.
      if (
        owner === null ? session !== undefined && sessionNeedsReload(session) : session !== owner
      ) {
        continue;
      }
      cancelPendingSave(key);
      if (!textFileService.isDirty(uri)) {
        continue;
      }
      saves.push(
        textFileService.save(uri, { ignoreModifiedSince: true, ignoreErrorHandler: true }).then(
          () => undefined,
          (error: unknown) => {
            reportSaveError(key, error);
            throw new Error(fileFailure(uri, error));
          },
        ),
      );
    }
    await Promise.all(saves);
  };

  const flushDirty = (): Promise<void> => flushDirtyFor(null);

  const codeEditors = await getService(ICodeEditorService);
  disposables.push(
    codeEditors.registerCodeEditorOpenHandler(async (input, source) => {
      if (source === null || input.resource.scheme !== SESSION_FILE_SCHEME) return null;
      const connection = editorContexts.fromEditor(source);
      if (connection === undefined) return null;
      if (!sessionOwnsUri(connection.session, input.resource)) return null;
      const session = connection.session;
      if (!isSelected(session)) return null;
      const destination = await onOpenEditor({
        session,
        source: connection,
        path: sessionUriHostPath(input.resource),
        selection:
          input.options?.selection === undefined
            ? undefined
            : {
                startLineNumber: input.options.selection.startLineNumber,
                startColumn: input.options.selection.startColumn,
                endLineNumber:
                  input.options.selection.endLineNumber ?? input.options.selection.startLineNumber,
                endColumn: input.options.selection.endColumn ?? input.options.selection.startColumn,
              },
      });
      if (!isSelected(session)) return null;
      return destination !== undefined && editorContexts.live(destination)
        ? destination.editor
        : null;
    }),
  );

  // Review uses a transient model per file path (one openDiff is live at a time). Tracked so endReview can
  // read its final content and dispose it.
  const reviewModels = new Map<string, monaco.editor.ITextModel>();
  // What was showing before the review began, to restore on resolve when we can't show the real file.
  let preReview:
    | {
        model: monaco.editor.ITextModel | null;
        viewState: monaco.editor.ICodeEditorViewState | null;
      }
    | undefined;

  const beginReview = (
    session: ClientSession,
    path: string,
    proposed: string,
    line: number,
  ): string => {
    const fileUri = sessionFileUri(session, path);
    // A non-file URI whose path keeps the real filename, so Monaco infers the language from the extension
    // while the scheme keeps it out of the file-service / working-copy world.
    const reviewUri = monaco.Uri.from({
      scheme: REVIEW_SCHEME,
      path: fileUri.path,
      fragment: fileUri.fragment,
    });
    let model = monaco.editor.getModel(reviewUri);
    if (model === null) {
      model = monaco.editor.createModel(proposed, undefined, reviewUri);
    } else {
      model.setValue(proposed);
    }
    reviewModels.set(fileUri.toString(), model);
    // Invalidate any in-flight async open so its late setModel can't clobber this review model — matters when
    // the host re-renders a held diff right after a session switch while restoreSession is still resolving.
    openSeq += 1;
    preReview = { model: editor.getModel(), viewState: editor.saveViewState() };
    editor.setModel(model);
    editor.revealLineInCenter(Math.max(1, line), REVEAL_SCROLL);
    editor.focus();
    return reviewUri.toString();
  };

  const endReview = (
    session: ClientSession,
    path: string,
    keep: boolean,
    original: string,
  ): string => {
    const fileUri = sessionFileUri(session, path);
    const key = fileUri.toString();
    const reviewModel = reviewModels.get(key);
    reviewModels.delete(key);
    const finalContents = reviewModel?.getValue() ?? (keep ? "" : original);
    const restore = preReview;
    preReview = undefined;

    // If the user navigated away during the review, leave their view alone and just drop the proposal.
    if (reviewModel === undefined || editor.getModel() !== reviewModel) {
      reviewModel?.dispose();
      return finalContents;
    }

    const fileModel = monaco.editor.getModel(fileUri);
    if (fileModel !== null) {
      // The real file is open as a working copy: show it. On keep, Claude's write → fs-change reloads it to
      // the kept content; on reject it stays at disk content. The working copy was never dirtied by the review.
      editor.setModel(fileModel);
      if (restore?.model === fileModel && restore.viewState !== null) {
        editor.restoreViewState(restore.viewState);
      }
      reviewModel.dispose();
    } else if (keep) {
      // Kept but not open as a working copy: keep showing the proposed content rather than yanking the view
      // elsewhere. Becomes a real working copy when next opened. Don't dispose — it's what's visible.
    } else if (restore !== undefined && restore.model !== null && !restore.model.isDisposed()) {
      // Rejected, no working copy for the file: restore whatever was showing before the review began.
      editor.setModel(restore.model);
      if (restore.viewState !== null) {
        editor.restoreViewState(restore.viewState);
      }
      reviewModel.dispose();
    } else {
      // Rejected and nothing else was open: clear the editor and drop the proposal.
      editor.setModel(null);
      reviewModel.dispose();
    }
    return finalContents;
  };

  const dispose = (): void => {
    // Best-effort flush of any pending edit before teardown (fire-and-forget).
    for (const key of [...saveTimers.keys()]) {
      flushSave(key);
    }
    for (const subscription of disposables) {
      subscription.dispose();
    }
    disposeReviewScopes();
    editor.dispose();
    // The tab model references are not disposed — they persist on window so the next host reattaches to the same
    // working copies and the refcount never hits 0.
  };

  // Wait for Monaco's first paint before resolving, so the caller (which fades the splash on resolution)
  // keeps the initial layout hidden under the splash rather than flashing into view.
  await nextPaint();

  log("info", "editor host ready");
  return {
    editor,
    show,
    closeFile,
    reconcileSession,
    carryEdits,
    retireEdits,
    restoreEdits,
    contentOf,
    cancelSave,
    flush,
    flushDirty,
    flushSession: (session) => flushDirtyFor(session),
    createFileModelScope,
    clear,
    beginReview,
    endReview,
    dispose,
  };
}

/** Resolves an authored URL fragment against the working copy that will be shown. */
async function resolveFragment(model: monaco.editor.ITextModel, path: string, fragment: string) {
  const match = /^L([1-9]\d*)(?:-L([1-9]\d*))?$/.exec(fragment);
  if (match !== null) {
    const start = Number(match[1]);
    const end = Number(match[2] ?? match[1]);
    if (end < start || end > model.getLineCount()) return undefined;
    if (match[2] === undefined) return { line: start };
    return {
      selection: {
        startLineNumber: start,
        startColumn: 1,
        endLineNumber: end,
        endColumn: model.getLineMaxColumn(end),
      },
    };
  }
  if (previewKindOf(path) !== "markdown") return undefined;
  const { headingLine } = await import("./preview/preview-markdown");
  const line = headingLine(model.getValue(), fragment);
  return line === undefined ? undefined : { line };
}
