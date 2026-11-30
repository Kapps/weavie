import type { AgentTable } from "../bridge";
import { cellText } from "./agent-table-model";

class ColumnMaximum {
  private endRowId = 0;
  // Later records outlive earlier ones, so a new value supersedes any shorter or equal trailing candidates.
  private readonly candidates: { id: number; length: number }[] = [];

  measure(table: AgentTable, index: number): number {
    const { firstRowId, rows } = table;
    const end = firstRowId + rows.length;
    while (this.candidates[0] && this.candidates[0].id < firstRowId) this.candidates.shift();
    for (let id = Math.max(firstRowId, this.endRowId); id < end; id++) {
      const length = cellText(table, index, rows[id - firstRowId]![index] ?? null).length;
      while (this.candidates.length && this.candidates.at(-1)!.length <= length)
        this.candidates.pop();
      this.candidates.push({ id, length });
    }
    this.endRowId = end;
    return this.candidates[0]?.length ?? 0;
  }
}

/** Column measurements shared by the views of a live table. */
export class TableColumnWidths {
  private readonly columns: ColumnMaximum[] = [];

  tracks(table: AgentTable, sheet: boolean) {
    const gutter = `calc(var(--icon-button-size) + ${String(table.rows.length).length + 1}ch)`;
    this.columns.length = table.columns.length;
    const tracks = table.columns.map((column, index) => {
      this.columns[index] ??= new ColumnMaximum();
      const scalar = column.type === "time" || column.type === "number";
      const length =
        column.type === "time" && !sheet
          ? cellText(table, index, table.rows[0]?.[index] ?? null).length
          : this.columns[index].measure(table, index);
      const weight = Math.max(8, Math.min(Math.max(length, column.name.length), 48));
      const minimum = sheet && scalar ? Math.max(8, length + 2) : Math.min(weight, 11);
      return { minimum: `calc(${minimum}ch + 12px)`, weight };
    });
    return {
      template: [
        gutter,
        ...tracks.map(({ minimum, weight }) => `minmax(${minimum}, ${weight}fr)`),
      ].join(" "),
      minimum: `calc(${[gutter, ...tracks.map((track) => track.minimum)].join(" + ")})`,
    };
  }
}
