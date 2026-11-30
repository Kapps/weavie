import { BookOpen, PanelLeft, Sheet } from "lucide-solid";
import type { AgentDisplay, ClientSession } from "../bridge";
import { registerCapturedCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { ownedTarget } from "./agent-command-owner";

export const tableFocusContext = "agentTableFocused";
export const tableModes = [
  { mode: "reading", label: "Reading", icon: BookOpen, command: CommandIds.readAgentTable },
  { mode: "sheet", label: "Sheet", icon: Sheet, command: CommandIds.showAgentTableSheet },
  { mode: "inspector", label: "Inspector", icon: PanelLeft, command: CommandIds.inspectAgentTable },
] as const;

export interface FocusedTable {
  session: ClientSession;
  setMode(mode: AgentDisplay["tableView"]): void;
  showRow(): boolean;
  clearFilters(): boolean;
}

export function registerTableCommands(): (() => void)[] {
  const bind = (id: string, run: (table: FocusedTable) => boolean) =>
    registerCapturedCommand(id, ({ session }) => {
      const target = ownedTarget<FocusedTable>(tableFocusContext);
      return () => target !== undefined && target.session === session && run(target);
    });
  return [
    ...tableModes.map(({ command, mode }) =>
      bind(command, (table) => {
        table.setMode(mode);
        return true;
      }),
    ),
    bind(CommandIds.clearAgentTableFilters, (table) => table.clearFilters()),
    bind(CommandIds.showAgentTableRow, (table) => table.showRow()),
  ];
}
