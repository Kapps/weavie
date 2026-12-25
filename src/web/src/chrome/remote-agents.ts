import { createSignal } from "solid-js";
import {
  backendPhase,
  backendSettled,
  connectBackend,
  connectedBackends,
  disconnectBackend,
  recheckBackend,
  remoteBackendId,
} from "../bridge";
import { notify } from "../notify/notify";
import { askFolder } from "./machine-dialogs";
import {
  addMachine,
  cloneOn,
  findWorkspaceOn,
  onRemoteMachines,
  openFolderOn,
  type RemoteMachine,
  type RunnerAddress,
  removeMachine,
} from "./machines";

// Each added machine is a backend of this window, holding the sessions its workspace has there. A machine that has no
// folder for the workspace yet stays unopened until one is picked. See docs/specs/workspaces.md.

const [recognisable, setRecognisable] = createSignal(true);

/** Whether this window's workspace can be found on another machine, which takes a repo with an `origin`. */
export const workspaceRecognisable = recognisable;

/** The agent a command's arguments name, or null when they name none; a partial agent throws. */
export function agentFromArgs(args: unknown): RunnerAddress | null {
  const given = (args ?? {}) as Record<string, unknown>;
  const text = (key: string): string => (typeof given[key] === "string" ? given[key].trim() : "");
  const [name, url, token] = [text("name"), text("url"), text("token")];
  if (name === "" && url === "" && token === "") {
    return null;
  }
  if (name === "" || url === "" || token === "") {
    throw new Error("Adding a remote agent needs its name, url and token together.");
  }
  return { name, url, token };
}

/** Adds an agent and connects to it, replacing a same-named one, connection included. A runner that doesn't answer throws. */
export async function addAgent(agent: RunnerAddress): Promise<void> {
  const id = remoteBackendId(agent.name);
  const replaced = connectedBackends().some((backend) => backend.id === id);
  await addMachine(agent);
  if (replaced) {
    disconnectBackend(id);
  }
  connectAgent(agent.name);
  await backendSettled(id);
  notify("info", `Connected remote agent "${agent.name}" at ${agent.url}.`);
}

/** Disconnects and forgets a registered agent. */
export function removeAgent(name: string): void {
  disconnectBackend(remoteBackendId(name));
  removeMachine(name);
}

/**
 * Lets this window's sessions run on `name`. The first time, that asks for the workspace's folder there; false when
 * none was picked.
 */
export async function openWorkspaceOn(name: string): Promise<boolean> {
  const id = remoteBackendId(name);
  if (backendPhase(id) === "unopened") {
    // It may have been opened there from another window or the phone since.
    recheckBackend(id);
    await backendSettled(id);
  }
  if (backendPhase(id) !== "unopened") {
    return true;
  }
  const workspace = window.__WEAVIE_SHELL__?.workspaceLabel ?? "This folder";
  if (!recognisable()) {
    notify("warn", `${workspace} has no git origin, so ${name} can't have sessions for it.`);
    return false;
  }
  const opened = await askFolder({
    title: `${workspace} on ${name}`,
    machine: name,
    open: openFolderOn,
    clone: cloneOn,
  });
  if (opened) {
    recheckBackend(id);
  }
  return opened;
}

// Brings the connections in line with the added machines. A machine that is down needs nothing here: its connection
// keeps retrying until it answers.
function reconcile(list: readonly RemoteMachine[]): void {
  for (const { name } of list) {
    connectAgent(name);
  }
  const wanted = new Set(list.map(({ name }) => remoteBackendId(name)));
  for (const backend of connectedBackends()) {
    if (!backend.isLocal && !wanted.has(backend.id)) {
      disconnectBackend(backend.id);
    }
  }
}

onRemoteMachines(reconcile);

// Asked again on every attempt, so a restarted runner or a folder picked meanwhile is followed. The connection stays on
// its checkout even when another one was opened there since.
function connectAgent(name: string): void {
  let connected: string | null = null;
  connectBackend(remoteBackendId(name), name, async (signal) => {
    const found = await findWorkspaceOn(name, connected, signal);
    if (!signal.aborted) {
      connected = found.folder;
    }
    setRecognisable(found.recognisable);
    return found.address;
  });
}
