import { type ClientSession, registerSessionFeature } from "../bridge";
import type {
  ScriptDetail,
  ScriptLibraryEntry,
  ScriptLibraryListMessage,
  ScriptListItem,
  ScriptListMessage,
  ScriptState,
} from "../messaging/protocol-types";
import { createSessionOwnedState } from "../messaging/session-owned-state";

/** Which capture the open-script command selected in this session's script tab. */
export const scriptSelection = createSessionOwnedState<{ id: string; capture: string } | null>(
  () => null,
);

const lists = createSessionOwnedState<ScriptListItem[]>(() => []);

registerSessionFeature((session) =>
  session
    .feature("scripts")
    .on<ScriptListMessage>("list", ({ items }) => lists.update(session, () => items)),
);

/** One exact session's scripts, live or ended, in arming order. */
export function agentScripts(session: ClientSession | null): ScriptListItem[] {
  return lists.get(session) ?? [];
}

/** The script `id` of one exact session, while it is listed. */
export function agentScript(session: ClientSession | null, id: string): ScriptListItem | undefined {
  return agentScripts(session).find((script) => script.id === id);
}

/** One script's full record, with its kept runs. */
export function scriptDetail(session: ClientSession, id: string): Promise<ScriptDetail> {
  return session.feature("scripts").request("detail", { id });
}

/** Every entry of one exact session's script library, read when asked. */
export async function scriptLibrary(session: ClientSession): Promise<ScriptLibraryEntry[]> {
  const { items } = await session
    .feature("scripts")
    .request<ScriptLibraryListMessage>("library", {});
  return items;
}

/** Whether a script in `state` still has runs ahead, so Stop applies to it. */
export const scriptLive = (state: ScriptState): boolean => state === "armed" || state === "running";

/** Whether `session` has a script with runs ahead, which gates Stop Script and Show Scripts. */
export const scriptsArmed = (session: ClientSession | null): boolean =>
  agentScripts(session).some((script) => scriptLive(script.state));

/** The editor tab path of script `id`. */
export const scriptTabPath = (id: string): string => `script:${id}`;

/** The script id a `script:` tab path names. */
export const scriptIdOf = (path: string): string => path.slice("script:".length);
