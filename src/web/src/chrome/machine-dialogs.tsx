import { createSignal, type JSX, Show } from "solid-js";
import { FolderDialog, type FolderRequest } from "./FolderDialog";
import {
  OWN_MACHINE,
  openFolderOn,
  openWindowOn,
  type RunnerAddress,
  remoteMachines,
} from "./machines";
import { RegisterAgentModal } from "./RegisterAgentModal";

interface Asked<T> {
  settle: (answer: T) => void;
}

const [adding, setAdding] = createSignal<Asked<string | null> | null>(null);
const [folder, setFolder] = createSignal<(Asked<boolean> & { request: FolderRequest }) | null>(
  null,
);

/** Asks for a remote machine to add; its name, or null when none was. Asking again cancels the first. */
export const askMachine = (): Promise<string | null> =>
  new Promise((settle) => {
    adding()?.settle(null);
    setAdding({ settle });
  });

/** Asks for a folder and does what `request` does with it; false when none was picked. Asking again cancels the first. */
export const askFolder = (request: FolderRequest): Promise<boolean> =>
  new Promise((settle) => {
    folder()?.settle(false);
    setFolder({ request, settle });
  });

/** Picks a folder on a remote machine and shows it in a window of its own. */
export async function openRemoteFolder(): Promise<void> {
  if (remoteMachines().length === 0 && (await askMachine()) === null) {
    return;
  }
  await askFolder({
    title: "Open Remote Folder",
    machine: null,
    open: openWindowOn,
    clone: null,
  });
}

/** Opens a folder of the machine that serves this page, in this page. */
export async function openFolderHere(folder: string): Promise<void> {
  const { path } = await openFolderOn(OWN_MACHINE, folder, new AbortController().signal);
  if (!window.location.pathname.startsWith(path)) {
    window.location.assign(path);
  }
}

/** Picks a folder of the machine that serves this page and opens it here. */
export async function pickFolderHere(): Promise<void> {
  await askFolder({
    title: "Open Folder",
    machine: OWN_MACHINE,
    open: (_machine, folder) => openFolderHere(folder),
    clone: null,
  });
}

/** The dialogs the functions above open. `add` is how this page adds a machine. */
export function MachineDialogs(props: {
  add: (runner: RunnerAddress) => Promise<void>;
}): JSX.Element {
  return (
    <>
      <Show when={folder()} keyed>
        {({ request, settle }) => (
          <FolderDialog
            request={request}
            onAddMachine={askMachine}
            onClose={(opened) => {
              setFolder(null);
              settle(opened);
            }}
          />
        )}
      </Show>
      <Show when={adding()} keyed>
        {({ settle }) => (
          <RegisterAgentModal
            add={props.add}
            onClose={(name) => {
              setAdding(null);
              settle(name);
            }}
          />
        )}
      </Show>
    </>
  );
}
