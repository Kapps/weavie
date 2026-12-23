import type { CommandRunner } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { ContextMenuEntry, ContextMenuState } from "./ContextMenu";
import type { RailSession } from "./session-store";
import { sessionName } from "./session-summary";

/** The whole open menu for a session, headed by its name. */
export function sessionMenuAt(
  session: RailSession,
  x: number,
  y: number,
  runCommand: CommandRunner,
): ContextMenuState {
  return {
    runCommand,
    x,
    y,
    header: sessionName(session),
    entries: sessionMenuEntries(session),
  };
}

// The right-click entries for a session, command-driven. Every command carries the session's owning `backendId`,
// so a remote session's load / unload / delete runs on its own host.
export function sessionMenuEntries(session: RailSession): ContextMenuEntry[] {
  const args = { id: session.id, backendId: session.backendId };
  return [
    ...(session.reloadRequired === null
      ? []
      : [{ commandId: CommandIds.reloadSessionPrompt, args, label: "Reload session" }]),
    { commandId: CommandIds.renameSessionPrompt, args, label: "Rename…" },
    session.loaded
      ? { commandId: CommandIds.unloadSession, args, label: "Unload session" }
      : { commandId: CommandIds.loadSession, args, label: "Load session" },
    { commandId: CommandIds.recreateSessionPrompt, args, label: "Recreate with…" },
    { kind: "separator" },
    { commandId: CommandIds.deleteSessionPrompt, args, label: "Delete…", danger: true },
  ];
}
