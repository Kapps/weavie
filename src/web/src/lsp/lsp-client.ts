import * as monaco from "monaco-editor";
import { type ClientSession, onBackendPhase, registerSessionFeature } from "../bridge";
import { isUnderRoot } from "../editor/fs-path";
import { SESSION_FILE_SCHEME, sessionForUri, sessionUriHostPath } from "../editor/session-uri";
import { initEditorServices } from "../editor/vscode-services";
import { ensureClient, pruneClients } from "./language-client-pool";
import type { WeavieLspConfig, WeavieLspServer } from "./types";

export type { WeavieLspConfig, WeavieLspServer } from "./types";

let servicesStarted = false;
let hooksInstalled = false;
// Sessions whose config arrived over their current link. The host replays it on every connect and stops a page's
// language servers when its link drops, so only these sessions hold clients.
const configured = new Set<ClientSession>();
const languageClientStartedListeners = new Set<() => void>();

export function onLanguageClientStarted(listener: () => void): () => void {
  languageClientStartedListeners.add(listener);
  return () => languageClientStartedListeners.delete(listener);
}

function notifyLanguageClientStarted(): void {
  for (const listener of languageClientStartedListeners) {
    listener();
  }
}

function serverForLanguage(
  config: WeavieLspConfig,
  languageId: string,
): WeavieLspServer | undefined {
  return config.servers.find((server) => server.languageIds.includes(languageId));
}

function hasOpenModel(owner: ClientSession, workspace: string, server: WeavieLspServer): boolean {
  return monaco.editor
    .getModels()
    .some(
      (model) =>
        model.uri.scheme === SESSION_FILE_SCHEME &&
        sessionForUri(model.uri) === owner &&
        server.languageIds.includes(model.getLanguageId()) &&
        isUnderRoot(sessionUriHostPath(model.uri), workspace),
    );
}

function ownerOf(model: monaco.editor.ITextModel): ClientSession | undefined {
  return model.uri.scheme === SESSION_FILE_SCHEME ? sessionForUri(model.uri) : undefined;
}

function ensureForModel(model: monaco.editor.ITextModel): void {
  const owner = ownerOf(model);
  if (owner === undefined || !configured.has(owner)) {
    return;
  }
  const config = owner.state.lsp.current;
  if (config === null || !isUnderRoot(sessionUriHostPath(model.uri), config.workspace)) {
    return;
  }
  const server = serverForLanguage(config, model.getLanguageId());
  if (server === undefined) {
    return;
  }
  ensureClient({
    owner,
    config,
    server,
    onStarted: notifyLanguageClientStarted,
    hasOpenDoc: () => hasOpenModel(owner, config.workspace, server),
  });
}

function startForOpenModels(owner: ClientSession): void {
  for (const model of monaco.editor.getModels()) {
    if (ownerOf(model) === owner) {
      ensureForModel(model);
    }
  }
}

function installHooks(): void {
  if (hooksInstalled) {
    return;
  }
  hooksInstalled = true;
  monaco.editor.onDidCreateModel((model) => {
    ensureForModel(model);
    model.onDidChangeLanguage(() => ensureForModel(model));
  });
}

registerSessionFeature((session) => {
  let appliedConfig: string | undefined;
  const unsubscribe = session.state.lsp.subscribe((config) => {
    if (config === null || !session.connection.connected) {
      return;
    }
    const fingerprint = JSON.stringify(config);
    if (appliedConfig !== undefined && appliedConfig !== fingerprint) {
      pruneClients((owner) => owner === session);
    }
    appliedConfig = fingerprint;
    configured.add(session);
    if (servicesStarted) {
      startForOpenModels(session);
      notifyLanguageClientStarted();
    }
  });
  return () => {
    unsubscribe();
    configured.delete(session);
    pruneClients((owner) => owner === session);
  };
});

onBackendPhase((backendId, phase) => {
  if (phase === "online") {
    return;
  }
  for (const session of configured) {
    if (session.connection.id === backendId) {
      configured.delete(session);
    }
  }
  pruneClients((owner) => owner.connection.id === backendId);
});

export async function startLanguageServices(): Promise<void> {
  await initEditorServices();
  servicesStarted = true;
  installHooks();
  for (const session of configured) {
    startForOpenModels(session);
  }
}
