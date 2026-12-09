import type { ClientSession } from "../bridge";
import { registerCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { notify } from "../notify/notify";
import {
  agentScript,
  agentScripts,
  scriptLibrary,
  scriptSelection,
  scriptTabPath,
} from "./agent-scripts-store";
import { pickLibraryEntry, pickScript } from "./script-picker";

/**
 * Show Scripts, a picker over the command's session's scripts; Open Script, which the roster rows run; and Show Script
 * Library, a picker over that session's library that opens an entry's SCRIPT.md.
 */
export function registerScriptCommands(
  open: (session: ClientSession, path: string) => void,
  openFile: (session: ClientSession, path: string) => void,
): () => void {
  const openScript = (session: ClientSession | null, id: unknown, capture?: string): void => {
    if (session === null) throw new Error("Select a session to open its scripts.");
    if (typeof id !== "string" || agentScript(session, id) === undefined)
      throw new Error("That script is no longer listed.");
    if (capture !== undefined && capture !== "armed" && !Number.isFinite(Date.parse(capture)))
      throw new Error("Use 'armed' or the ISO start time of a run for capture.");
    scriptSelection.update(session, () => (capture === undefined ? null : { id, capture }));
    open(session, scriptTabPath(id));
  };
  const offs = [
    registerCommand(CommandIds.openScript, (args, { session }) => {
      const target = args as { id?: unknown; capture?: string } | undefined;
      openScript(session, target?.id, target?.capture);
    }),
    registerCommand(CommandIds.showScripts, (_args, { session }) => {
      if (session === null || agentScripts(session).length === 0)
        throw new Error("This session has no scripts.");
      void pickScript(session, "Show Scripts", agentScripts(session)).then((id) => {
        try {
          if (id !== null) openScript(session, id);
        } catch (error) {
          notify("warn", error instanceof Error ? error.message : String(error));
        }
      });
    }),
    registerCommand(CommandIds.showScriptLibrary, async (_args, { session }) => {
      if (session === null) throw new Error("Select a session to show its script library.");
      const entries = await scriptLibrary(session);
      if (entries.length === 0) throw new Error("The script library is empty.");
      void pickLibraryEntry(session, entries).then((path) => {
        if (path !== null) openFile(session, path);
      });
    }),
  ];
  return () => {
    for (const off of offs) off();
  };
}
