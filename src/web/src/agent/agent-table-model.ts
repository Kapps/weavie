import type { AgentBlockValue, AgentTable } from "../bridge";

/** The column a table is ordered by; null keeps the agent's order. */
export type TableSort = { column: number; descending: boolean } | null;

/** A cell as the table shows it: a time in the user's locale, anything else as written. */
export function cellText(table: AgentTable, column: number, value: AgentBlockValue): string {
  if (value === null) return "";
  return table.columns[column]?.type === "time" && typeof value === "number"
    ? new Date(value).toLocaleString()
    : String(value);
}

/** One column's filter: a cell must contain `phrase` and, when any `values` are picked, equal one of them. */
export interface ColumnFilter {
  phrase: string;
  values: readonly string[];
}

export const noFilter: ColumnFilter = { phrase: "", values: [] };

export function filterActive(filter: ColumnFilter | undefined): boolean {
  return filter !== undefined && (filter.phrase.trim().length > 0 || filter.values.length > 0);
}

export function passesFilter(filter: ColumnFilter, text: string): boolean {
  return (
    (filter.values.length === 0 || filter.values.includes(text)) &&
    text.toLowerCase().includes(filter.phrase.trim().toLowerCase())
  );
}

/** The `limit` most frequent of `texts`, most frequent first, then any of `picked` not among them. */
export function commonValues(
  texts: readonly string[],
  picked: readonly string[],
  limit: number,
): { value: string; count: number }[] {
  const counts = new Map<string, number>();
  for (const text of texts) counts.set(text, (counts.get(text) ?? 0) + 1);
  const common = [...counts]
    .map(([value, count]) => ({ value, count }))
    .sort((left, right) => right.count - left.count)
    .slice(0, limit);
  return [
    ...common,
    ...picked
      .filter((value) => common.every((entry) => entry.value !== value))
      .map((value) => ({ value, count: counts.get(value) ?? 0 })),
  ];
}

/** The filters on `columns` as the agent reads them, e.g. `level is error or warn, message contains "retry"`. */
export function describeFilters(
  columns: readonly string[],
  filters: ReadonlyMap<string, ColumnFilter>,
): string {
  return columns
    .flatMap((column) => {
      const filter = filters.get(column) ?? noFilter;
      return [
        ...(filter.values.length > 0 ? [`${column} is ${filter.values.join(" or ")}`] : []),
        ...(filter.phrase.trim() ? [`${column} contains "${filter.phrase.trim()}"`] : []),
      ];
    })
    .join(", ");
}

/** Stable record ids in display order after applying the table's filters and sort. */
export function visibleRowIds(
  table: AgentTable,
  filters: ReadonlyMap<string, ColumnFilter>,
  sort: TableSort,
): number[] {
  const active = table.columns.flatMap((column, index) => {
    const filter = filters.get(column.name);
    return filterActive(filter) ? [{ index, filter: filter! }] : [];
  });
  const ids = table.rows.flatMap((row, offset) =>
    active.every(({ index, filter }) =>
      passesFilter(filter, cellText(table, index, row[index] ?? null)),
    )
      ? [table.firstRowId + offset]
      : [],
  );
  if (sort)
    ids.sort(
      (a, b) =>
        compareCells(
          table.rows[a - table.firstRowId]![sort.column],
          table.rows[b - table.firstRowId]![sort.column],
        ) * (sort.descending ? -1 : 1),
    );
  return ids;
}

/** Prose gets a larger share of available width, with a readable minimum for sideways scrolling in wide tables. */
export function tableColumns(table: AgentTable, sheet: boolean) {
  const gutter = `calc(var(--icon-button-size) + ${String(table.rows.length).length + 1}ch)`;
  const tracks = table.columns.map((column, index) => {
    const scalar = column.type === "time" || column.type === "number";
    const values = column.type === "time" && !sheet ? table.rows.slice(0, 1) : table.rows;
    const length = values.reduce(
      (longest, row) => Math.max(longest, cellText(table, index, row[index] ?? null).length),
      0,
    );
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
export function compareCells(
  left: AgentBlockValue | undefined,
  right: AgentBlockValue | undefined,
): number {
  if (left === right) return 0;
  if (left === null || left === undefined) return 1;
  if (right === null || right === undefined) return -1;
  return typeof left === "number" && typeof right === "number"
    ? left - right
    : String(left).localeCompare(String(right));
}

export function tableLevel(value: AgentBlockValue): string {
  const name = String(value ?? "").toLowerCase();
  if (/^(error|err|fatal|critical|crit|alert|emerg)/.test(name)) return "bad";
  if (/^warn/.test(name)) return "warn";
  if (/^(debug|trace|verbose)/.test(name)) return "dim";
  return "fg";
}
