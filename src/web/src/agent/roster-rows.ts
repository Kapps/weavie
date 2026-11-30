/** One roster row, by key: whether its work runs now, and whether it waits on the user. */
export interface RosterRow {
  key: string;
  running: boolean;
  pending: boolean;
}

/** One list, running rows first; a stable sort keeps the groups' order (subagents, tasks, scripts) within each half. */
export const rosterRows = (...groups: RosterRow[][]): RosterRow[] =>
  groups.flat().sort((a, b) => Number(b.running) - Number(a.running));
