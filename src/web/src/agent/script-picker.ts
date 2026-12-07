import type { ClientSession } from "../bridge";
import { createConfirmRequest } from "../chrome/confirm-request";
import type { ChoicePickerRequest } from "../chrome/host-asks";
import type { CommandResult } from "../commands/types";
import type { ScriptLibraryEntry, ScriptListItem } from "../messaging/protocol-types";
import { agentScripts, scriptLive } from "./agent-scripts-store";
import { scheduleText } from "./script-format";

const [request, ask] = createConfirmRequest<ChoicePickerRequest, string | null>(null);

/** The open script picker, if any; settle it with the picked id or null. */
export const scriptPicker = request;

/** Asks which of `scripts` to act on; null when the picker is dismissed. */
export const pickScript = (
  session: ClientSession,
  title: string,
  scripts: ScriptListItem[],
): Promise<string | null> =>
  ask({
    session,
    title,
    value: "",
    options: scripts.map((script) => ({
      id: script.id,
      label: script.name,
      description: `${scheduleText(script.everySeconds)} · ${script.state}`,
      group: null,
    })),
  });

/** What a library entry's picker row says: its scope, then its error, or Shadowed and its description. */
export const libraryEntryNote = (entry: ScriptLibraryEntry): string =>
  [entry.scope, entry.shadowedBy === null ? null : "Shadowed", entry.error ?? entry.description]
    .filter((part) => part !== null)
    .join(" · ");

/** Asks which of `entries` to open; the picked entry's header path, or null when dismissed. */
export const pickLibraryEntry = (
  session: ClientSession,
  entries: ScriptLibraryEntry[],
): Promise<string | null> =>
  ask({
    session,
    title: "Show Script Library",
    value: "",
    options: entries.map((entry) => ({
      id: entry.headerPath,
      label: entry.name,
      description: libraryEntryNote(entry),
      group: null,
    })),
  });

/** Stop Script with no `id`, as the palette runs it, first asks which live script of `session` to stop. */
export async function pickScriptToStop(
  session: ClientSession | null,
  args: unknown,
  route: (args: unknown) => Promise<CommandResult>,
): Promise<CommandResult> {
  if (session === null || typeof (args as { id?: unknown } | undefined)?.id === "string")
    return route(args);
  const live = agentScripts(session).filter((script) => scriptLive(script.state));
  if (live.length === 0) return { ok: false, error: "This session has no live scripts." };
  const id = await pickScript(session, "Stop Script", live);
  return id === null ? { ok: false, cancelled: true } : route({ id });
}
