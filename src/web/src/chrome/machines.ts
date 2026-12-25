import { createSignal } from "solid-js";
import { homeFeature, registerHomeFeature } from "../bridge";
import { homeHello } from "../messaging/host-connection";
import { notify } from "../notify/notify";

/** A remote machine the user added. Its address and token stay in the host. */
export interface RemoteMachine {
  name: string;
}

/** How to reach a machine's runner, as typed when adding it. */
export interface RunnerAddress {
  name: string;
  url: string;
  token: string;
}

/** A folder on a machine: whether it is a git checkout, and whether it is one of this window's own repo. */
export interface MachineFolder {
  name: string;
  path: string;
  repo: boolean;
  match: boolean;
}

/** A folder with the folders inside it, and where ".." leads (null at the top). */
export interface FolderListing {
  folder: MachineFolder;
  parent: string | null;
  folders: MachineFolder[];
}

/** A workspace a machine knows, and the path its runner serves it under. */
export interface MachineWorkspace {
  path: string;
  folder: string;
  origin: string | null;
}

/** The machine whose runner serves this page, for the requests that name one. */
export const OWN_MACHINE = "";

/** A deterministic hue (0-359) for a machine's identity colour, mirroring how a session's hue is derived. */
export function machineHue(name: string): number {
  let hash = 0;
  for (let i = 0; i < name.length; i++) {
    hash = (hash * 31 + name.charCodeAt(i)) >>> 0;
  }
  return hash % 360;
}

const [machines, setMachines] = createSignal<readonly RemoteMachine[]>(
  window.__WEAVIE_WELCOME__?.remoteAgents ?? [],
);

/** The remote machines that were added (reactive). */
export const remoteMachines = machines;

/** Runs `listener` with the added machines, now and after each change. */
export function onRemoteMachines(listener: (list: readonly RemoteMachine[]) => void): () => void {
  return registerHomeFeature((connection) => {
    const offHello = connection.onHello((hello) => listener(homeHello(hello).remoteAgents));
    const offChanged = connection.host
      .feature("remoteAgents")
      .on<{ agents: RemoteMachine[] }>("changed", ({ agents }) => listener(agents));
    return () => {
      offHello();
      offChanged();
    };
  });
}

onRemoteMachines(setMachines);

/** Adds a machine, replacing one of the same name, once its runner answers. */
export const addMachine = (runner: RunnerAddress): Promise<void> =>
  homeFeature("remoteAgents").request("add", runner);

/** Forgets the machine added as `name`. */
export function removeMachine(name: string): void {
  homeFeature("remoteAgents").publish("remove", { name });
  notify("info", `Disconnected remote agent "${name}".`);
}

const ask = <T>(name: string, payload: object, signal: AbortSignal): Promise<T> =>
  homeFeature("machines").request(name, payload, signal);

/**
 * Where this window's workspace is on `machine`, first in the folder it is `connected` to. Null until a folder is
 * picked, which needs a repo to know it by.
 */
export const findWorkspaceOn = (
  machine: string,
  connected: string | null,
  signal: AbortSignal,
): Promise<{ address: string | null; folder: string | null; recognisable: boolean }> =>
  ask("connect", { machine, connected }, signal);

/** The folders in `path` on `machine` (null for where it starts), marking this window's own repo when `match`. */
export const listFolders = (
  machine: string,
  path: string | null,
  match: boolean,
  signal: AbortSignal,
): Promise<FolderListing> => ask("folders", { machine, path, match }, signal);

/** Opens `folder` as a workspace on `machine`. */
export const openFolderOn = (
  machine: string,
  folder: string,
  signal: AbortSignal,
): Promise<MachineWorkspace> => ask("open", { machine, folder }, signal);

/** Shows `folder` on `machine` in a window of its own. */
export const openWindowOn = (machine: string, folder: string, signal: AbortSignal): Promise<void> =>
  ask("openWindow", { machine, folder }, signal);

/** Clones this window's repo into `parent` on `machine`, and opens it there. */
export const cloneOn = (
  machine: string,
  parent: string,
  signal: AbortSignal,
): Promise<MachineWorkspace> => ask("clone", { machine, parent }, signal);

/** The workspaces of the machine whose runner serves this page, most recent first. */
export const ownWorkspaces = (signal: AbortSignal): Promise<MachineWorkspace[]> =>
  ask("workspaces", { machine: OWN_MACHINE }, signal);
