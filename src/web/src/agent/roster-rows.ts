/** One roster row, by key: whether its work runs now. */
export interface RosterRow {
  key: string;
  running: boolean;
}

/** One list, running rows first; a stable sort keeps the groups' order (tasks, scripts) within each half. */
export const rosterRows = (...groups: RosterRow[][]): RosterRow[] =>
  groups.flat().sort((a, b) => Number(b.running) - Number(a.running));
