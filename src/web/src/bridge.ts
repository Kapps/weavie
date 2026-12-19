import { createSignal } from "solid-js";
import type { CommandResult } from "./commands/types";
import { basename } from "./editor/fs-path";
import { ChunkedMessageReceiver } from "./messaging/chunked-message";
import {
  type ClientSession,
  type HomeHello,
  HostConnection,
  type HostHello,
  homeHello,
} from "./messaging/host-connection";
import { parseEnvelope } from "./messaging/message-envelope";
import { PAGE_EPOCH } from "./messaging/page-epoch";
import type {
  AgentControlAxis,
  AgentControlOption,
  AgentRoleEntry,
  BackendEndpoint,
  BackendInfo,
  PullRequestInfo,
} from "./messaging/protocol-types";
import { SelectionSequencer } from "./messaging/selection-sequencer";
import {
  decodeWebSocketMessage,
  encodeWebSocketMessage,
  initWebSocketCodec,
  WEBSOCKET_PING,
} from "./messaging/websocket-codec";
import { clearNotification, notify } from "./notify/notify";

export { ClientSession, HostConnection } from "./messaging/host-connection";
export type * from "./messaging/protocol-types";

export const LOCAL_BACKEND_ID = "local";
const VIEW_ATTACHMENT = { pageEpoch: PAGE_EPOCH };

type SessionFeatureInstaller = (session: ClientSession) => undefined | (() => void);
type ViewFeatureInstaller = (session: ClientSession) => undefined | (() => void);
type HostFeatureInstaller = (connection: HostConnection) => undefined | (() => void);
type SelectionListener = (session: ClientSession | null) => void;
type BackendDisconnectedHandler = (backendId: string) => void;

interface BridgeTransport {
  send(json: string): void;
  dispose(): void;
}

interface Backend {
  info: BackendInfo;
  connection: HostConnection;
  transport: BridgeTransport;
}

const backends = new Map<string, Backend>();
const liveSessions = new Set<ClientSession>();
const sessionInstallers = new Set<SessionFeatureInstaller>();
const hostInstallers = new Set<HostFeatureInstaller>();
const selectionListeners = new Set<SelectionListener>();
const disconnectedListeners = new Set<BackendDisconnectedHandler>();
const installedSessionFeatures = new Map<
  ClientSession,
  Map<SessionFeatureInstaller, (() => void) | undefined>
>();
const installedHostFeatures = new Map<
  HostConnection,
  Map<HostFeatureInstaller, (() => void) | undefined>
>();
const [backendList, setBackendList] = createSignal<BackendInfo[]>([]);
const [selected, setSelected] = createSignal<ClientSession | null>(null);
const [resourceBases, setResourceBases] = createSignal<Record<string, string>>({});
type SelectionLocation = NonNullable<HomeHello["rail"]["selected"]>;
const [preferredSelection, setPreferredSelection] = createSignal<SelectionLocation | null>(null);
const [localSelectionReady, setLocalSelectionReady] = createSignal(false);
let selectionChosenBeforeRestore = false;

export const connectedBackends = backendList;
/** The session on screen: where a render or a command starts. `lint/selected-session.grit` limits who reads it. */
export const selectedSession = selected;
/** Whether `session` is the one on screen. Selection gates rendering; it never names an action's target. */
export const isSelected = (session: ClientSession): boolean => selected() === session;
/** Refuses, visibly, an action that needs `session` on screen once it no longer is. */
export function requireOnScreen(session: ClientSession): void {
  if (!isSelected(session)) throw new Error("That session is no longer on screen.");
}

/** Whether the selected owner matches the restored selection, including a remote still connecting. */
export function selectionRestored(): boolean {
  const owner = selected();
  const preferred = preferredSelection();
  return (
    localSelectionReady() &&
    owner !== null &&
    (preferred === null || sameSelection(preferred, selectionLocation(owner)))
  );
}
/** The backend a session belongs to; the page's own host with no session. */
export const backendIdOf = (session: ClientSession | null): string =>
  session?.connection.id ?? LOCAL_BACKEND_ID;
export const activeBackendId = (): string => backendIdOf(selected());

export function clientSession(backendId: string, slot: string): ClientSession | undefined {
  return hostConnection(backendId)?.sessionForSlot(slot);
}

export function clientSessionAt(
  backendId: string,
  address: { slot: string; incarnation: string },
): ClientSession | undefined {
  return hostConnection(backendId)?.session(address);
}

export function sessionForSlot(backendId: string, slot: string): ClientSession | undefined {
  return clientSession(backendId, slot);
}

export function hostConnection(backendId: string): HostConnection | undefined {
  return backends.get(backendId)?.connection;
}

const clientSelections = new SelectionSequencer<ClientSession>((session) => {
  if (!liveSessions.has(session)) {
    return false;
  }
  rememberSelection(session);
  commitSelection(session);
  return true;
});

export function selectClientSession(session: ClientSession): void {
  if (!liveSessions.has(session)) {
    return;
  }
  beginClientSelection()(session);
}

/** Returns a commit that succeeds only while this remains the page's newest selection intent. */
export function beginClientSelection(): (session: ClientSession) => boolean {
  return clientSelections.beginIntent();
}

/** Reserves invocation order without superseding a selection unless its result requests activation. */
export function beginClientSelectionCandidate(): (session: ClientSession) => boolean {
  return clientSelections.beginCandidate();
}

export function waitForClientSession(
  backendId: string,
  address: { slot: string; incarnation: string },
): Promise<ClientSession> {
  const connection = hostConnection(backendId);
  if (connection === undefined) {
    return Promise.reject(new Error(`${backendId} is not connected.`));
  }
  const current = connection.session(address);
  if (current !== undefined) {
    return Promise.resolve(current);
  }
  return new Promise((resolve) => {
    let cleanup: (() => void) | undefined;
    let settled = false;
    const listener = (): void => {
      const session = connection.session(address);
      if (session === undefined) {
        return;
      }
      settled = true;
      cleanup?.();
      resolve(session);
    };
    cleanup = connection.onCatalog(listener);
    if (settled) {
      cleanup();
    }
  });
}

export function onSelectedSession(listener: SelectionListener): () => void {
  selectionListeners.add(listener);
  const session = selected();
  runSafely(session?.connection.id ?? LOCAL_BACKEND_ID, () => listener(session));
  return () => selectionListeners.delete(listener);
}

export function registerSessionFeature(installer: SessionFeatureInstaller): () => void {
  sessionInstallers.add(installer);
  for (const session of liveSessions) {
    installSessionFeature(session, installer);
  }
  return () => {
    sessionInstallers.delete(installer);
    for (const [session, installed] of installedSessionFeatures) {
      runSafely(session.connection.id, () => installed.get(installer)?.());
      installed.delete(installer);
    }
  };
}

export function registerViewFeature(installer: ViewFeatureInstaller): () => void {
  let cleanup = (): void => {};
  const stop = onSelectedSession((session) => {
    const previousCleanup = cleanup;
    cleanup = (): void => {};
    runSafely(session?.connection.id ?? LOCAL_BACKEND_ID, previousCleanup);
    if (session !== null) {
      runSafely(session.connection.id, () => {
        cleanup = installer(session) ?? (() => {});
      });
    }
  });
  return () => {
    stop();
    const finalCleanup = cleanup;
    cleanup = (): void => {};
    runSafely(selected()?.connection.id ?? LOCAL_BACKEND_ID, finalCleanup);
  };
}

export function registerHostFeature(installer: HostFeatureInstaller): () => void {
  hostInstallers.add(installer);
  for (const backend of backends.values()) {
    installHostFeature(backend.connection, installer);
  }
  return () => {
    hostInstallers.delete(installer);
    for (const [connection, installed] of installedHostFeatures) {
      runSafely(connection.id, () => installed.get(installer)?.());
      installed.delete(installer);
    }
  };
}

/** Installs a feature on the home connection only: the host that serves this page. */
export function registerHomeFeature(installer: HostFeatureInstaller): () => void {
  return registerHostFeature((connection) =>
    connection.isLocal ? installer(connection) : undefined,
  );
}

/** One of the home host's features, for request/response calls. */
export function homeFeature(name: string) {
  return homeConnection().host.feature(name);
}

function installSessionFeature(session: ClientSession, installer: SessionFeatureInstaller): void {
  let installed = installedSessionFeatures.get(session);
  if (installed === undefined) {
    installed = new Map();
    installedSessionFeatures.set(session, installed);
  }
  if (!installed.has(installer)) {
    try {
      installed.set(installer, installer(session) ?? undefined);
    } catch (error) {
      installed.set(installer, undefined);
      session.connection.reportError(error);
    }
  }
}

function installHostFeature(connection: HostConnection, installer: HostFeatureInstaller): void {
  let installed = installedHostFeatures.get(connection);
  if (installed === undefined) {
    installed = new Map();
    installedHostFeatures.set(connection, installed);
  }
  if (!installed.has(installer)) {
    try {
      installed.set(installer, installer(connection) ?? undefined);
    } catch (error) {
      installed.set(installer, undefined);
      connection.reportError(error);
    }
  }
}

function removeHostFeatures(connection: HostConnection): void {
  for (const cleanup of installedHostFeatures.get(connection)?.values() ?? []) {
    runSafely(connection.id, () => cleanup?.());
  }
  installedHostFeatures.delete(connection);
}

function defaultSession(): ClientSession | null {
  return hostConnection(LOCAL_BACKEND_ID)?.sessions[0] ?? null;
}

function selectionLocation(session: ClientSession): SelectionLocation {
  return { backendId: session.connection.id, slot: session.address.slot };
}

function sameSelection(left: SelectionLocation | null, right: SelectionLocation | null): boolean {
  return (
    left === right ||
    (left !== null &&
      right !== null &&
      left.backendId === right.backendId &&
      left.slot === right.slot)
  );
}

function publishSelection(location: SelectionLocation): void {
  runSafely(LOCAL_BACKEND_ID, () =>
    hostConnection(LOCAL_BACKEND_ID)?.host.feature("rail").publish("setSelected", location),
  );
}

function rememberSelection(session: ClientSession): void {
  const location = selectionLocation(session);
  if (sameSelection(preferredSelection(), location)) {
    return;
  }
  setPreferredSelection(location);
  if (localSelectionReady()) {
    publishSelection(location);
  } else {
    selectionChosenBeforeRestore = true;
  }
}

function restoreSelection(hello: HostHello): void {
  if (!selectionChosenBeforeRestore) {
    setPreferredSelection(homeHello(hello).rail.selected);
  }
  setLocalSelectionReady(true);
  reconcileSessions();
  const preferred = preferredSelection();
  if (selectionChosenBeforeRestore && preferred !== null) {
    publishSelection(preferred);
  }
  selectionChosenBeforeRestore = false;
}

function preferredSession(): ClientSession | undefined {
  const preferred = preferredSelection();
  if (preferred === null) {
    return undefined;
  }
  return hostConnection(preferred.backendId)?.sessionForSlot(preferred.slot);
}

function preferredSelectionIsMissing(): boolean {
  const preferred = preferredSelection();
  if (preferred === null) {
    return false;
  }
  const connection = hostConnection(preferred.backendId);
  return (
    connection?.currentHello !== null &&
    connection?.currentHello !== undefined &&
    !connection.currentCatalog.some((entry) => entry.id === preferred.slot)
  );
}

function reconcileSessions(): void {
  const current = new Set([...backends.values()].flatMap((backend) => backend.connection.sessions));
  for (const session of liveSessions) {
    if (current.has(session)) {
      continue;
    }
    for (const cleanup of installedSessionFeatures.get(session)?.values() ?? []) {
      runSafely(session.connection.id, () => cleanup?.());
    }
    installedSessionFeatures.delete(session);
    liveSessions.delete(session);
  }
  for (const session of current) {
    if (liveSessions.has(session)) {
      continue;
    }
    liveSessions.add(session);
    for (const installer of sessionInstallers) {
      installSessionFeature(session, installer);
    }
  }

  const active = selected();
  const preferred = preferredSession();
  if (preferred !== undefined && current.has(preferred)) {
    commitSelection(preferred);
    return;
  }
  if (preferredSelectionIsMissing()) {
    const fallback = active !== null && current.has(active) ? active : defaultSession();
    if (fallback !== null) {
      rememberSelection(fallback);
    }
    commitSelection(fallback);
    return;
  }
  // Before the local connection's hello lands, we don't yet know the persisted preferred selection — picking a
  // default here would just be overwritten a moment later, and a client-side action (e.g. a reveal-at-line
  // click) landing in that window can bind to a session this default selection is about to supersede, losing
  // its intent. Wait for hello; restoreSelection reconciles again immediately once it knows the real preference.
  if (localSelectionReady() && (active === null || !current.has(active))) {
    commitSelection(defaultSession());
  }
}

function commitSelection(session: ClientSession | null): void {
  const previous = selected();
  if (previous === session) {
    return;
  }
  setSelected(session);
  for (const listener of selectionListeners) {
    runSafely(session?.connection.id ?? previous?.connection.id ?? LOCAL_BACKEND_ID, () =>
      listener(session),
    );
  }
  if (
    previous !== null &&
    previous.connection !== session?.connection &&
    liveSessions.has(previous)
  ) {
    runSafely(previous.connection.id, () =>
      previous.feature("view").publish("detach", VIEW_ATTACHMENT),
    );
  }
  if (session !== null) {
    runSafely(session.connection.id, () =>
      session.feature("view").publish("attach", VIEW_ATTACHMENT),
    );
  }
}

export type BackendPhase = "connecting" | "online" | "reconnecting";

const [phases, setPhases] = createSignal<Map<string, BackendPhase>>(new Map());
const phaseListeners = new Set<(backendId: string, phase: BackendPhase) => void>();

export const backendPhase = (backendId: string): BackendPhase =>
  phases().get(backendId) ?? "online";
export const activeBackendPhase = (): BackendPhase => backendPhase(activeBackendId());
export const activeBackendOffline = (): boolean => activeBackendPhase() !== "online";

export function onBackendPhase(
  listener: (backendId: string, phase: BackendPhase) => void,
): () => void {
  phaseListeners.add(listener);
  return () => phaseListeners.delete(listener);
}

export function onBackendDisconnected(listener: BackendDisconnectedHandler): () => void {
  disconnectedListeners.add(listener);
  return () => disconnectedListeners.delete(listener);
}

function setBackendPhase(backendId: string, phase: BackendPhase): void {
  if (backendPhase(backendId) === phase) {
    return;
  }
  setPhases((previous) => new Map(previous).set(backendId, phase));
  for (const listener of phaseListeners) {
    runSafely(backendId, () => listener(backendId, phase));
  }
}

function clearBackendPhase(backendId: string): void {
  setPhases((previous) => {
    const next = new Map(previous);
    next.delete(backendId);
    return next;
  });
}

function fail(message: string): never {
  throw new Error(message);
}

function homeConnection(): HostConnection {
  return hostConnection(LOCAL_BACKEND_ID) ?? fail("The Weavie host is not connected.");
}

function createConnection(
  id: string,
  name: string,
  isLocal: boolean,
  send: (json: string) => void,
): HostConnection {
  const connection = new HostConnection(
    id,
    name,
    isLocal,
    send,
    (error) => reportError(id, error),
    () =>
      homeConnection().currentHello?.device ??
      fail("The host serving this page hasn't answered yet."),
  );
  if (!isLocal) {
    // The host's only route to this page's device: device tool requests go to the home and nowhere else.
    for (const name of ["settings", "themes", "commandState"]) {
      connection.host
        .feature("device")
        .handle(name, (request, signal) => homeFeature("device").request(name, request, signal));
    }
  }
  connection.onCatalog(reconcileSessions);
  connection.onHello((hello) => {
    if (connection.isLocal) {
      restoreSelection(hello);
      flushLogs();
    }
    const active = selected();
    if (active?.connection === connection) {
      active.feature("view").publish("attach", VIEW_ATTACHMENT);
    }
  });
  return connection;
}

function addBackend(info: BackendInfo, transport: BridgeTransport): Backend {
  const connection = createConnection(info.id, info.name, info.isLocal, (json) =>
    transport.send(json),
  );
  const backend = { info, transport, connection };
  backends.set(info.id, backend);
  for (const installer of hostInstallers) {
    installHostFeature(connection, installer);
  }
  setBackendList([...backends.values()].map((candidate) => candidate.info));
  return backend;
}

function receiveRaw(backendId: string, raw: string): void {
  const envelope = parseEnvelope(raw);
  if (envelope === null) {
    reportError(backendId, new Error(`Malformed host message: ${raw.slice(0, 200)}`));
    return;
  }
  hostConnection(backendId)?.receive(envelope);
}

export async function invokeCommandInSession(
  source: ClientSession,
  id: string,
  args: unknown,
): Promise<CommandResult> {
  try {
    return await source.feature("commands").request<
      CommandResult,
      {
        id: string;
        args: unknown;
      }
    >("invoke", { id, args });
  } catch (error) {
    return {
      ok: false,
      error: error instanceof Error ? error.message : String(error),
    };
  }
}

export async function invokeSessionCommandOnBackend(
  backendId: string,
  id: string,
  args: unknown,
): Promise<CommandResult> {
  const connection = hostConnection(backendId);
  if (connection === undefined) {
    return { ok: false, error: "The host is not connected." };
  }
  try {
    return await connection.host
      .feature("sessions")
      .request<CommandResult, { id: string; args: unknown }>("invoke", { id, args });
  } catch (error) {
    return { ok: false, error: error instanceof Error ? error.message : String(error) };
  }
}

export async function invokeClientCommandOnHost(id: string, args: unknown): Promise<CommandResult> {
  const connection = hostConnection(LOCAL_BACKEND_ID);
  if (connection === undefined) {
    return { ok: false, error: "The local host is not connected." };
  }
  try {
    return await connection.host
      .feature("commands")
      .request<CommandResult, { id: string; args: unknown }>("invoke", { id, args });
  } catch (error) {
    return { ok: false, error: error instanceof Error ? error.message : String(error) };
  }
}

/** What a session can open in a repo: its own folder, with the branch checked out there, and its branches. */
export interface BranchChoices {
  branches: string[];
  folder: { path: string; branch: string | null };
}

/** What a session can open in `repo` (null for the workspace's home folder). */
export function requestBranches(backendId: string, repo: string | null): Promise<BranchChoices> {
  const connection = hostConnection(backendId);
  return connection === undefined
    ? Promise.reject(new Error("The host is not connected."))
    : connection.host.feature("git").request("branches", { sourceId: null, repo });
}

export interface BranchPreviewResult {
  branch: string;
  error: string | null;
  /** The prompt named no specific task yet, so the composer keeps listening instead of settling on a name. */
  needsMoreDetail: boolean;
}

export interface EncodedImageAttachment {
  id: string;
  mime: string;
  dataB64: string;
}

/** What a new session starts from: its source session (null for none) and its repo (null for the host's choice). */
export interface LaunchOrigin {
  sourceId: string | null;
  repo: string | null;
}

export function requestBranchPreview(
  backendId: string,
  origin: LaunchOrigin,
  prompt: string,
  attachments: readonly EncodedImageAttachment[],
  userInitiated: boolean,
  signal: AbortSignal,
): Promise<BranchPreviewResult> {
  return requestSessionCreation(
    backendId,
    "previewBranch",
    { ...origin, prompt, attachments, userInitiated },
    signal,
  );
}

/** What fills a role: the agent's ids and the one line that names it. */
export interface RoleAgent {
  provider: string;
  model: string;
  options: Record<string, string>;
  summary: string;
}

/** A role the workflow asks for, as it stands in the chosen provider's sessions. */
export interface WorkflowRole {
  role: string;
  /** Its saved agent; null when nothing is saved. */
  agent: RoleAgent | null;
  /** Why its saved agent can't be used; null when it can, or nothing is saved. */
  problem: string | null;
  /** Why no other provider's agent can fill it; null when one can. */
  immovable: string | null;
}

export interface RoleProvider {
  id: string;
  name: string;
}

export interface WorkflowStartOption {
  id: string;
  description: string;
  /** Why the workflow can't run with the chosen provider; null when it can. */
  error: string | null;
  roles: WorkflowRole[];
}

export interface WorkflowStartCatalog {
  workflows: WorkflowStartOption[];
  /** The providers a role's agent can be on: the session's first. */
  providers: RoleProvider[];
  automaticSuggestions: boolean;
  default: string | null;
  /** Why the configured default workflow isn't preselected; null when it is, or none is configured. */
  defaultProblem: string | null;
}

export interface WorkflowSuggestion {
  /** Whether `workflow` (null for no workflow) should replace the composer's value. */
  applies: boolean;
  workflow: string | null;
  error: string | null;
}

/** A role's pickers: its model, then the effort and Fast Mode that model offers. */
export interface RoleControls {
  axes: AgentControlAxis[];
  /** Why the agent couldn't be asked for them; null when it was. */
  error: string | null;
}

/** What a start saves for one role: the provider, its model, and the option values chosen with it, by the provider's ids. */
export interface RolePick {
  provider: string;
  model: string;
  options: Record<string, string>;
}

export interface RoleSuggestion {
  /** Whether `model` should fill the role's picker. */
  applies: boolean;
  model: string | null;
  error: string | null;
}

function requestSessionCreation<T>(
  backendId: string,
  name: string,
  payload: object,
  signal: AbortSignal,
): Promise<T> {
  const connection = hostConnection(backendId);
  return connection === undefined
    ? Promise.reject(new Error("The host is not connected."))
    : connection.host.feature("sessionCreation").request(name, payload, signal);
}

/**
 * The workflows a `providerId` session started from `origin` can run from a prompt alone, with the roles each
 * still needs a model for.
 */
export const requestWorkflowCatalog = (
  backendId: string,
  origin: LaunchOrigin,
  providerId: string,
  signal: AbortSignal,
): Promise<WorkflowStartCatalog> =>
  requestSessionCreation(backendId, "workflows", { ...origin, providerId }, signal);

export const requestWorkflowSuggestion = (
  backendId: string,
  origin: LaunchOrigin,
  providerId: string,
  prompt: string,
  userInitiated: boolean,
  signal: AbortSignal,
): Promise<WorkflowSuggestion> =>
  requestSessionCreation(
    backendId,
    "suggestWorkflow",
    { ...origin, providerId, prompt, userInitiated },
    signal,
  );

/** A role's pickers in `providerId` sessions with `model` chosen ("" for none); answers once its models are known. */
export const requestRoleControls = (
  backendId: string,
  providerId: string,
  model: string,
  signal: AbortSignal,
): Promise<RoleControls> =>
  requestSessionCreation(backendId, "roleControls", { providerId, model }, signal);

/** A provider's saved roles and the one new sessions start on, its models, and the model a start on no role runs. */
export interface SessionRoles {
  roles: AgentRoleEntry[];
  default: string | null;
  models: AgentControlOption[];
  /** The id of the model a start on no role opens on; null when the agent never said. */
  opening: string | null;
  /** Why the provider's models couldn't be listed. */
  error: string | null;
}

/** What a new session's agent starts on: a saved role or a bare model; null for the default role. */
export type AgentStart = { role: string } | { model: string } | null;

/** What a new `providerId` session can start on; answers once the provider's models are known. */
export const requestSessionRoles = (
  backendId: string,
  providerId: string,
  signal: AbortSignal,
): Promise<SessionRoles> => requestSessionCreation(backendId, "roles", { providerId }, signal);

export const requestRoleSuggestion = (
  backendId: string,
  origin: LaunchOrigin,
  providerId: string,
  workflow: string,
  role: string,
  signal: AbortSignal,
): Promise<RoleSuggestion> =>
  requestSessionCreation(
    backendId,
    "suggestRole",
    { ...origin, providerId, workflow, role },
    signal,
  );

export function requestDiffRefs(
  session: ClientSession,
): Promise<{ refs: string[]; defaultRef: string | null }> {
  return session.feature("files").request("refs", {});
}

/** The open pull requests of `session`'s repo matching `query`. */
export function requestPullRequests(
  session: ClientSession,
  query: string,
  signal: AbortSignal,
): Promise<PullRequestInfo[]> {
  return session.feature("pullRequests").request("list", { query }, signal);
}

/** The pull request `target` names in `session`'s repo, or null. */
export function resolvePullRequest(
  session: ClientSession,
  target: { number: number; owner: string; repo: string },
  signal: AbortSignal,
): Promise<PullRequestInfo | null> {
  return session.feature("pullRequests").request("resolve", target, signal);
}

export function sessionResourceUrl(session: ClientSession, resource: string): URL {
  const base = resourceBases()[session.connection.id];
  if (base === undefined) {
    throw new Error("The session resource origin is unavailable.");
  }
  const url = new URL(base, window.location.href);
  url.pathname = resource;
  url.searchParams.set("slot", session.address.slot);
  url.searchParams.set("incarnation", session.address.incarnation);
  return url;
}

export function mediaResourceUrl(
  session: ClientSession,
  path: string,
  revision: number,
): string | null {
  const base = resourceBases()[session.connection.id];
  if (base === undefined) {
    return null;
  }
  const url = new URL(base, window.location.href);
  url.pathname = `${url.pathname.replace(/\/$/, "")}/${encodeURIComponent(basename(path))}`;
  url.searchParams.set("session", session.address.incarnation);
  url.searchParams.set("path", path);
  url.searchParams.set("rev", revision.toString());
  return url.toString();
}

export interface PreviewGrant {
  grant: string;
  /// Absolute URL of the previewed file's folder, served without the workspace token.
  base: string;
}

export async function grantHtmlPreview(
  session: ClientSession,
  path: string,
): Promise<PreviewGrant> {
  const resourceBase = resourceBases()[session.connection.id];
  if (resourceBase === undefined) {
    throw new Error("The session resource origin is unavailable.");
  }
  const granted: PreviewGrant = await session.feature("files").request("previewGrant", { path });
  return {
    ...granted,
    base: new URL(granted.base, new URL(resourceBase, window.location.href)).href,
  };
}

export function releaseHtmlPreview(session: ClientSession, grant: string): void {
  session.feature("files").publish("previewRelease", { grant });
}

export function backendName(backendId: string): string {
  return backends.get(backendId)?.info.name ?? backendId;
}

type LogLevel = "info" | "warn" | "error";

interface LogEntry {
  level: LogLevel;
  message: string;
}

// Lines logged while the local host is unreachable, delivered in order once it answers hello.
const pendingLogs: LogEntry[] = [];

function publishLog(entry: LogEntry): boolean {
  try {
    const connection = hostConnection(LOCAL_BACKEND_ID);
    connection?.host.feature("diagnostics").publish("log", entry);
    return connection !== undefined;
  } catch {
    return false;
  }
}

function flushLogs(): void {
  while (pendingLogs.length > 0 && publishLog(pendingLogs[0]!)) {
    pendingLogs.shift();
  }
}

export function log(level: LogLevel, message: string): void {
  if (pendingLogs.length > 0 || !publishLog({ level, message })) {
    pendingLogs.push({ level, message });
  }
}

let browserHostedShell = false;

export function isBrowserHostedShell(): boolean {
  return browserHostedShell;
}

class NativeTransport implements BridgeTransport {
  send(json: string): void {
    const send = window.__weaviePostMessage;
    if (send !== undefined) {
      send(json);
      return;
    }
    throw new Error("The native host bridge is unavailable.");
  }

  dispose(): void {}
}

const connectionNotificationKey = (backendId: string): string => `connection:${backendId}`;

type DesktopWorkerObservation =
  | { state: "opening" | "dropped" | "removed" }
  | {
      state: "catalog";
      catalog: { incarnation: string; buildNumber: string; hasLoadedSessions: boolean };
    };

function reportDesktopWorker(backendId: string, observation: DesktopWorkerObservation): void {
  const home = hostConnection(LOCAL_BACKEND_ID);
  if (backendId !== LOCAL_BACKEND_ID && home?.currentHello?.home?.desktopUpdates === true) {
    runSafely(backendId, () =>
      home.host.feature("desktopUpdates").publish("observeWorker", { backendId, ...observation }),
    );
  }
}

const ESTABLISH_MS = 30_000;
const HEARTBEAT_MS = 10_000;
const HEARTBEAT_GRACE_MS = 1_000;

// One try at a connection, from resolving its endpoint until it is lost.
interface Attempt {
  readonly abort: AbortController;
  socket: WebSocket | null;
  established: boolean;
  reportedLoadedSessions: boolean | null;
  /** Heartbeat checks the outstanding ping has failed: 0 when none is outstanding. */
  missed: number;
  buffered: number;
}

class WebSocketTransport implements BridgeTransport {
  private current: Attempt | null = null;
  private reconnectTimer: ReturnType<typeof setTimeout> | undefined;
  private reconnectDelayMs = 500;
  // The current attempt's deadline: to answer hello, then to answer each ping.
  private watchdog: ReturnType<typeof setTimeout> | undefined;
  private opened = false;
  private attempt = 0;
  private attemptStartedMs = 0;
  private readonly messages = new ChunkedMessageReceiver();

  constructor(
    private readonly backendId: string,
    private readonly label: string,
    private readonly resolveEndpoint: (signal: AbortSignal) => Promise<BackendEndpoint>,
  ) {
    setBackendPhase(backendId, "connecting");
  }

  start(): void {
    // A page that slept or sat hidden has throttled timers, so it asks again the moment it is back.
    document.addEventListener("visibilitychange", this.recheck);
    window.addEventListener("online", this.recheck);
    this.connect();
  }

  reportWorkerCatalog(connection: HostConnection): void {
    const attempt = this.current;
    const hello = connection.currentHello;
    if (attempt?.established !== true || hello === null || connection.isLocal) return;
    const hasLoadedSessions = connection.currentCatalog.some(
      (entry) => entry.loaded && entry.address !== null,
    );
    if (attempt.reportedLoadedSessions === hasLoadedSessions) return;
    attempt.reportedLoadedSessions = hasLoadedSessions;
    reportDesktopWorker(connection.id, {
      state: "catalog",
      catalog: {
        incarnation: hello.hostIncarnation,
        buildNumber: hello.buildNumber,
        hasLoadedSessions,
      },
    });
  }

  send(json: string): void {
    const attempt = this.current;
    const socket = attempt?.socket ?? null;
    if (socket?.readyState !== WebSocket.OPEN) {
      if (attempt !== null && socket !== null && socket.readyState !== WebSocket.CONNECTING) {
        // Deferred so the caller's own failure lands before its other requests are rejected.
        queueMicrotask(() => this.lose(attempt, "found closed"));
      }
      throw new Error(`${this.label} is not connected.`);
    }
    socket.send(encodeWebSocketMessage(json));
  }

  dispose(): void {
    document.removeEventListener("visibilitychange", this.recheck);
    window.removeEventListener("online", this.recheck);
    clearTimeout(this.reconnectTimer);
    if (this.current !== null) {
      this.end(this.current);
    }
    reportDesktopWorker(this.backendId, { state: "removed" });
    clearNotification(connectionNotificationKey(this.backendId));
    clearBackendPhase(this.backendId);
  }

  // One line per connection event, so a slow or failing connect can be diagnosed from the host log.
  private trace(event: string): void {
    const elapsed = Math.round(performance.now() - this.attemptStartedMs);
    log(
      "info",
      `[bridge/web] connection to ${this.label}, attempt ${this.attempt}: ${event} after ${elapsed}ms (+${Math.round(performance.now())}ms since navigation)`,
    );
  }

  private connect(): void {
    this.attempt += 1;
    this.attemptStartedMs = performance.now();
    const attempt: Attempt = {
      abort: new AbortController(),
      socket: null,
      established: false,
      reportedLoadedSessions: null,
      missed: 0,
      buffered: 0,
    };
    this.current = attempt;
    this.watch(ESTABLISH_MS, () => this.lose(attempt, "didn't connect in time"));
    void Promise.all([this.resolveEndpoint(attempt.abort.signal), initWebSocketCodec()])
      .then(([endpoint]) => {
        if (this.current === attempt) {
          setResourceBase(this.backendId, endpoint.resourceBase);
          this.open(attempt, endpoint.bridgeUrl);
        }
      })
      .catch((error: unknown) => {
        if (this.current === attempt) {
          reportError(this.backendId, error);
          this.lose(attempt, `couldn't start: ${errorText(error)}`);
        }
      });
  }

  private open(attempt: Attempt, url: string): void {
    const socket = new WebSocket(url);
    socket.binaryType = "arraybuffer";
    attempt.socket = socket;
    socket.onopen = (): void => {
      if (this.current !== attempt) {
        return;
      }
      this.trace("opened");
      this.reconnectDelayMs = 500;
      this.opened = true;
      const connection = hostConnection(this.backendId);
      reportDesktopWorker(this.backendId, { state: "opening" });
      void connection
        ?.connect()
        .then(() => {
          if (this.current === attempt) {
            this.trace("hello answered");
            setBackendPhase(this.backendId, "online");
            clearNotification(connectionNotificationKey(this.backendId));
            attempt.established = true;
            this.reportWorkerCatalog(connection);
            this.beat(attempt);
          }
        })
        .catch((error: unknown) => this.lose(attempt, `hello failed: ${errorText(error)}`));
    };
    socket.onmessage = (event: MessageEvent): void => {
      if (this.current === attempt) {
        try {
          if (!(event.data instanceof ArrayBuffer)) {
            throw new Error("The WebSocket transport requires zstd binary messages.");
          }
          const raw = decodeWebSocketMessage(new Uint8Array(event.data));
          if (raw === WEBSOCKET_PING) {
            attempt.missed = 0;
            return;
          }
          const complete = this.messages.ingest(raw);
          if (complete !== null) {
            receiveRaw(this.backendId, complete);
          }
        } catch (error) {
          reportError(this.backendId, error);
          this.lose(attempt, "sent an unreadable message");
        }
      }
    };
    socket.onclose = (event: CloseEvent): void =>
      this.lose(
        attempt,
        `closed (code ${event.code}${event.reason === "" ? "" : ` ${event.reason}`})`,
      );
    socket.onerror = (): void => socket.close();
  }

  // Pings the host, then checks the ping was answered. A socket that is no longer open, or left a ping
  // unanswered through two checks without uploading anything, is dead whatever events it did or didn't fire.
  private beat(attempt: Attempt): void {
    const socket = attempt.socket;
    if (this.current !== attempt || socket === null) {
      return;
    }
    // A ping queued behind a large upload can't have been answered yet.
    const uploading = socket.bufferedAmount > 0 && socket.bufferedAmount < attempt.buffered;
    attempt.buffered = socket.bufferedAmount;
    if (socket.readyState !== WebSocket.OPEN) {
      this.lose(attempt, "found closed");
    } else if (attempt.missed === 0) {
      attempt.missed = 1;
      socket.send(encodeWebSocketMessage(WEBSOCKET_PING));
      attempt.buffered = socket.bufferedAmount;
      this.watch(HEARTBEAT_MS, () => this.beat(attempt));
    } else if (uploading) {
      this.watch(HEARTBEAT_MS, () => this.beat(attempt));
    } else if (attempt.missed === 1) {
      // A check that ran late, after a sleep or a stalled page, can beat an answer that is already queued.
      attempt.missed = 2;
      this.watch(HEARTBEAT_GRACE_MS, () => this.beat(attempt));
    } else {
      this.lose(attempt, "stopped answering");
    }
  }

  private readonly recheck = (): void => {
    const attempt = this.current;
    if (attempt === null) {
      clearTimeout(this.reconnectTimer);
      this.connect();
    } else if (attempt.established && attempt.missed === 0) {
      this.beat(attempt);
    }
  };

  private watch(delayMs: number, expired: () => void): void {
    clearTimeout(this.watchdog);
    this.watchdog = setTimeout(expired, delayMs);
  }

  private end(attempt: Attempt): void {
    this.current = null;
    clearTimeout(this.watchdog);
    attempt.abort.abort();
    attempt.socket?.close();
  }

  // The one way a connection ends: it never waits for the browser's close event, which may not come.
  private lose(attempt: Attempt, event: string): void {
    if (this.current !== attempt) {
      return;
    }
    this.trace(event);
    this.end(attempt);
    this.messages.reset();
    reportDesktopWorker(this.backendId, { state: "dropped" });
    hostConnection(this.backendId)?.transportDropped();
    setBackendPhase(this.backendId, "reconnecting");
    notify(
      this.opened ? "error" : "warn",
      this.opened
        ? `Lost connection to ${this.label}. Reconnecting…`
        : `Can't reach ${this.label}. Retrying…`,
      connectionNotificationKey(this.backendId),
    );
    const delay = this.reconnectDelayMs;
    this.reconnectDelayMs = Math.min(this.reconnectDelayMs * 2, 10_000);
    this.reconnectTimer = setTimeout(() => this.connect(), delay);
  }
}

function setResourceBase(backendId: string, resourceBase: string): void {
  setResourceBases((current) => ({ ...current, [backendId]: resourceBase }));
}

function resolveBridgeEndpoint(): BackendEndpoint | null {
  const override = new URLSearchParams(window.location.search).get("weavie-bridge");
  const configured = override ?? window.__WEAVIE_BRIDGE_WS__ ?? "";
  if (configured === "") {
    return null;
  }
  if (configured === "auto") {
    const scheme = window.location.protocol === "https:" ? "wss:" : "ws:";
    return {
      bridgeUrl: `${scheme}//${window.location.host}/weavie-bridge`,
      resourceBase:
        window.__WEAVIE_RESOURCE_BASE__ ??
        `${window.location.protocol}//${window.location.host}/weavie-media`,
    };
  }
  const bridge = new URL(configured);
  const resource = new URL(configured);
  resource.protocol = bridge.protocol === "wss:" ? "https:" : "http:";
  resource.pathname = "/weavie-media";
  return { bridgeUrl: configured, resourceBase: resource.toString() };
}

export function connectBackend(
  id: string,
  name: string,
  resolveEndpoint: (signal: AbortSignal) => Promise<BackendEndpoint>,
): void {
  if (backends.has(id)) {
    return;
  }
  const transport = new WebSocketTransport(id, name, resolveEndpoint);
  const { connection } = addBackend({ id, name, isLocal: false }, transport);
  connection.onCatalog(() => transport.reportWorkerCatalog(connection));
  transport.start();
}

export function disconnectBackend(id: string): void {
  if (id === LOCAL_BACKEND_ID) {
    return;
  }
  const backend = backends.get(id);
  if (backend === undefined) {
    return;
  }
  backend.transport.dispose();
  backend.connection.disconnect();
  removeHostFeatures(backend.connection);
  backends.delete(id);
  if (preferredSelection()?.backendId === id) {
    const fallback = defaultSession();
    if (fallback !== null) {
      rememberSelection(fallback);
    }
  }
  setResourceBases((current) => {
    const { [id]: _removed, ...rest } = current;
    return rest;
  });
  reconcileSessions();
  setBackendList([...backends.values()].map((candidate) => candidate.info));
  for (const listener of disconnectedListeners) {
    runSafely(id, () => listener(id));
  }
}

function runSafely(backendId: string, action: () => void): void {
  try {
    action();
  } catch (error) {
    reportError(backendId, error);
  }
}

const errorText = (error: unknown): string =>
  error instanceof Error ? error.message : String(error);

function reportError(backendId: string, error: unknown): void {
  console.error(`[bridge:${backendId}] ${errorText(error)}`);
}

(() => {
  window.__weavieReceive = (raw: string): void => receiveRaw(LOCAL_BACKEND_ID, raw);
  let transport: BridgeTransport | null = null;
  if (window.__weaviePostMessage !== undefined) {
    transport = new NativeTransport();
    if (window.__WEAVIE_RESOURCE_BASE__ !== undefined) {
      setResourceBase(LOCAL_BACKEND_ID, window.__WEAVIE_RESOURCE_BASE__);
    }
  } else {
    const endpoint = resolveBridgeEndpoint();
    if (endpoint !== null) {
      transport = new WebSocketTransport(LOCAL_BACKEND_ID, "the Weavie host", () =>
        Promise.resolve(endpoint),
      );
      browserHostedShell = true;
    }
  }
  if (transport !== null) {
    addBackend({ id: LOCAL_BACKEND_ID, name: "default", isLocal: true }, transport);
    if (transport instanceof WebSocketTransport) {
      transport.start();
    }
  }
})();

export function hostInjected<T>(name: string, value: T | undefined, devFallback: T): T {
  if (value !== undefined) {
    return value;
  }
  if (import.meta.env.DEV) {
    return devFallback;
  }
  throw new Error(
    `${name} was not injected by the host before navigation; the host must set it before the web app loads.`,
  );
}
