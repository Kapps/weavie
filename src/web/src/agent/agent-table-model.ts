import type { AgentBlockValue, AgentTable } from "../bridge";

/** The column a table is ordered by; null keeps the agent's order. */
export type TableSort = { column: number; descending: boolean } | null;

const numberFormat = new Intl.NumberFormat(undefined, {
  maximumFractionDigits: 20,
  useGrouping: "min2",
  signDisplay: "negative",
});

/**
 * A cell as the table shows it: a time in the user's locale, a number grouped in it unless JavaScript writes the
 * number with an exponent, anything else as written.
 */
export function cellText(table: AgentTable, column: number, value: AgentBlockValue): string {
  if (value === null || typeof value === "string") return value ?? "";
  const type = table.columns[column]?.type;
  if (type === "time") return new Date(value).toLocaleString();
  const written = String(value);
  return type === "number" && !written.includes("e") ? numberFormat.format(value) : written;
}

/** A cell as filters match and the agent reads it: a number as the agent wrote it, anything else as shown. */
export function filterText(table: AgentTable, column: number, value: AgentBlockValue): string {
  return table.columns[column]?.type === "number" && typeof value === "number"
    ? String(value)
    : cellText(table, column, value);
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
      passesFilter(filter, filterText(table, index, row[index] ?? null)),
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
