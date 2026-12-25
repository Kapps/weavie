import { FolderClosed, FolderGit2 } from "lucide-solid";
import { createMemo, createSignal, For, type JSX, onCleanup, onMount, Show } from "solid-js";
import { errorMessage } from "../error-message";
import { nextIndex } from "../list-navigation";
import { ModalShell, modalSubmitKeys, PromptButton } from "./ModalShell";
import { type FolderListing, listFolders, type MachineFolder, remoteMachines } from "./machines";
import "./folder-dialog.css";

type FolderAction = (machine: string, folder: string, signal: AbortSignal) => Promise<unknown>;

export interface FolderRequest {
  title: string;
  /** The machine whose folders are listed, or null to pick one of the added machines. */
  machine: string | null;
  open: FolderAction;
  /** Set when only this window's own repo will do: puts a clone of it in a folder when the machine has none. */
  clone: FolderAction | null;
}

// Never a machine's name: those are not blank.
const ADD_MACHINE = " ";
const OTHER_REPO = "Another repository";
const TYPING_PAUSE_MS = 400;

/**
 * A folder list on a machine. The path field says what the button acts on: picking a repo fills it in, picking any
 * other folder goes inside, and a typed path is listed once typing pauses.
 */
export function FolderDialog(props: {
  request: FolderRequest;
  onAddMachine: () => Promise<string | null>;
  onClose: (opened: boolean) => void;
}): JSX.Element {
  const matching = props.request.clone !== null;
  const [machine, setMachine] = createSignal(
    props.request.machine ?? remoteMachines()[0]?.name ?? "",
  );
  const [listing, setListing] = createSignal<FolderListing | null>(null);
  const [path, setPath] = createSignal("");
  const [error, setError] = createSignal<string | null>(null);
  const [busy, setBusy] = createSignal(false);
  let list!: HTMLDivElement;
  let typing: ReturnType<typeof setTimeout> | undefined;
  let lookup = new AbortController();
  const action = new AbortController();

  const folders = (): MachineFolder[] => listing()?.folders ?? [];
  const selectable = (folder: MachineFolder): boolean => !matching || !folder.repo || folder.match;
  // The listed folder the path names, which is unknown while a typed path waits to be listed.
  const named = (): MachineFolder | undefined => {
    const shown = listing();
    return shown === null
      ? undefined
      : [shown.folder, ...shown.folders].find((folder) => folder.path === path().trim());
  };
  const refused = (): boolean => {
    const at = named();
    return at !== undefined && !selectable(at);
  };
  // Keeps its answer while the path waits to be listed, so the button's label holds still.
  const cloning = createMemo<boolean>((before) => {
    const at = named();
    return at === undefined ? before : matching && !at.match;
  }, false);
  const ready = (): boolean =>
    !busy() && !refused() && (matching ? named() !== undefined : path().trim().length > 0);
  const label = (): string => {
    if (cloning()) return busy() ? "Cloning…" : "Clone Here";
    return busy() ? "Opening…" : "Open";
  };

  // Tab reaches the list at one row: the selected one, or the first.
  const tabStop = (row: MachineFolder | null, index: number): 0 | -1 => {
    const at = folders().find((folder) => folder.path === path().trim());
    const first = listing()?.parent === null ? 0 : -1;
    return (at === undefined ? index === first : at === row) ? 0 : -1;
  };

  // Brings the selected row into view with the keyboard on the list, unless the fields above it are in use.
  const settleOnList = (): void =>
    queueMicrotask(() => {
      const row =
        list.querySelector<HTMLElement>('[aria-selected="true"]') ?? list.querySelector("button");
      row?.scrollIntoView({ block: "nearest" });
      if (document.activeElement?.closest(".folder-dialog .ui-field") == null) {
        row?.focus({ preventScroll: true });
      }
    });

  const select = (folder: MachineFolder): void => {
    clearTimeout(typing);
    setPath(folder.path);
    settleOnList();
  };

  // `at` is null for where the machine starts. A typed path is left as typed unless the repo looked for is in it.
  const goTo = async (at: string | null, typed: boolean): Promise<void> => {
    clearTimeout(typing);
    lookup.abort();
    lookup = new AbortController();
    const { signal } = lookup;
    setError(null);
    try {
      const found = await listFolders(machine(), at, matching, signal);
      setListing(found);
      const match = found.folder.match
        ? found.folder
        : found.folders.find((folder) => folder.match);
      if (match !== undefined) select(match);
      else {
        if (!typed) setPath(found.folder.path);
        settleOnList();
      }
    } catch (failure) {
      if (!signal.aborted) setError(errorMessage(failure));
    }
  };

  const pickMachine = async (picker: HTMLSelectElement): Promise<void> => {
    let name: string | null = picker.value;
    if (name === ADD_MACHINE) {
      picker.value = machine();
      name = await props.onAddMachine();
      if (name === null) return;
    }
    setMachine(name);
    setListing(null);
    setPath("");
    await goTo(null, false);
  };

  const type = (text: string): void => {
    setPath(text);
    clearTimeout(typing);
    if (text.trim().length > 0) {
      typing = setTimeout(() => void goTo(text.trim(), true), TYPING_PAUSE_MS);
    }
  };

  const tap = (folder: MachineFolder): void => {
    if (!selectable(folder)) return;
    if (folder.repo && named() !== folder) select(folder);
    else void goTo(folder.path, false);
  };

  const submit = async (): Promise<void> => {
    if (!ready()) return;
    const run =
      cloning() && props.request.clone !== null ? props.request.clone : props.request.open;
    setBusy(true);
    setError(null);
    try {
      await run(machine(), path().trim(), action.signal);
      props.onClose(true);
    } catch (failure) {
      setError(errorMessage(failure));
    } finally {
      setBusy(false);
    }
  };

  const submitKeys = modalSubmitKeys(
    () => void submit(),
    () => props.onClose(false),
  );
  const onKeyDown = (event: KeyboardEvent): void => {
    const parent = listing()?.parent ?? null;
    const at = named();
    const onList = !(
      event.target instanceof HTMLInputElement || event.target instanceof HTMLSelectElement
    );
    if (
      (event.key === "ArrowDown" || event.key === "ArrowUp") &&
      !(event.target instanceof HTMLSelectElement)
    ) {
      const choices = folders().filter(selectable);
      const from = at === undefined ? -1 : choices.indexOf(at);
      const next =
        choices[nextIndex(from, event.key === "ArrowDown" ? 1 : -1, choices.length, "clamp")];
      if (next !== undefined) select(next);
    } else if (onList && event.key === "ArrowRight" && at !== undefined) {
      void goTo(at.path, false);
    } else if (onList && event.key === "ArrowLeft" && parent !== null) {
      void goTo(parent, false);
    } else {
      submitKeys(event);
      return;
    }
    event.preventDefault();
    event.stopPropagation();
  };

  onMount(() => void goTo(null, false));
  onCleanup(() => {
    clearTimeout(typing);
    lookup.abort();
    action.abort();
  });

  return (
    <ModalShell
      title={props.request.title}
      actions={
        <>
          <PromptButton
            label="Cancel"
            shortcut="Esc"
            title="Cancel (Esc)"
            onClick={() => props.onClose(false)}
          />
          <PromptButton
            label={label()}
            shortcut="Enter"
            title={refused() ? OTHER_REPO : `${label()} (Enter)`}
            onClick={() => void submit()}
            disabled={!ready()}
            primary
          />
        </>
      }
      onDismiss={() => props.onClose(false)}
      onKeyDown={onKeyDown}
      stacked
      class="session-prompt folder-dialog"
    >
      <Show when={props.request.machine === null}>
        <select
          class="ui-field"
          aria-label="Remote machine"
          disabled={busy()}
          onChange={(event) => void pickMachine(event.currentTarget)}
        >
          <For each={remoteMachines()}>
            {(remote) => (
              <option value={remote.name} selected={remote.name === machine()}>
                {remote.name}
              </option>
            )}
          </For>
          <option value={ADD_MACHINE}>Add remote agent…</option>
        </select>
      </Show>
      <input
        class="ui-field ui-field-mono"
        type="text"
        aria-label="Folder"
        autocapitalize="none"
        autocomplete="off"
        spellcheck={false}
        disabled={busy()}
        value={path()}
        onInput={(event) => type(event.currentTarget.value)}
      />
      <div
        class="folder-list"
        inert={busy()}
        ref={(element) => {
          list = element;
        }}
      >
        <Show when={listing()?.parent}>
          {(parent) => (
            <button
              type="button"
              class="ui-row"
              tabindex={tabStop(null, -1)}
              title="Parent folder (←)"
              onClick={() => void goTo(parent(), false)}
            >
              <span class="ui-icon" aria-hidden="true">
                <FolderClosed />
              </span>
              <span class="ui-row-name">..</span>
            </button>
          )}
        </Show>
        <div role="listbox" aria-label="Folders">
          <For each={folders()}>
            {(folder, index) => (
              <button
                type="button"
                class="ui-row"
                role="option"
                tabindex={tabStop(folder, index())}
                aria-selected={folder === named()}
                aria-disabled={!selectable(folder)}
                title={selectable(folder) ? "Look inside (→)" : OTHER_REPO}
                onClick={() => tap(folder)}
              >
                <span class="ui-icon" aria-hidden="true">
                  {folder.repo ? <FolderGit2 /> : <FolderClosed />}
                </span>
                <span class="folder-list-name ui-row-name">{folder.name}</span>
              </button>
            )}
          </For>
        </div>
      </div>
      <Show when={error()}>
        {(message) => (
          <div class="session-prompt-error" role="alert">
            {message()}
          </div>
        )}
      </Show>
    </ModalShell>
  );
}
