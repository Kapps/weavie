import type { ClientSession } from "../bridge";
import { createConfirmRequest } from "../chrome/confirm-request";
import type { ChoicePickerRequest } from "../chrome/host-asks";
import { registerCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { notify } from "../notify/notify";
import { agentScript, agentScripts, scriptTabPath } from "./agent-scripts-store";
import { scheduleText } from "./script-format";

const [request, ask] = createConfirmRequest<ChoicePickerRequest, string | null>(null);

/** The open Show Scripts picker, if any; settle it with the picked id or null. */
export const scriptPicker = request;

/** Show Scripts, a picker over the command's session's scripts, and Open Script, which the roster rows run. */
export function registerScriptCommands(
  open: (session: ClientSession, path: string) => void,
): () => void {
  const openScript = (session: ClientSession | null, id: unknown): void => {
    if (session === null) throw new Error("Select a session to open its scripts.");
    if (typeof id !== "string" || agentScript(session, id) === undefined)
      throw new Error("That script is no longer listed.");
    open(session, scriptTabPath(id));
  };
  const offs = [
    registerCommand(CommandIds.openScript, (args, { session }) =>
      openScript(session, (args as { id?: unknown } | undefined)?.id),
    ),
    registerCommand(CommandIds.showScripts, (_args, { session }) => {
      if (session === null || agentScripts(session).length === 0)
        throw new Error("This session has no scripts.");
      void ask({
        session,
        title: "Show Scripts",
        value: "",
        options: agentScripts(session).map((script) => ({
          id: script.id,
          label: script.name,
          description: `${scheduleText(script.everySeconds)} · ${script.state}`,
          group: null,
        })),
      }).then((id) => {
        try {
          if (id !== null) openScript(session, id);
        } catch (error) {
          notify("warn", error instanceof Error ? error.message : String(error));
        }
      });
    }),
  ];
  return () => {
    for (const off of offs) off();
  };
}
