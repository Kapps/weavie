import { type Accessor, createEffect, createMemo, createSignal, on, onCleanup } from "solid-js";
import type { AgentTable } from "../bridge";
import { type BlockSelect, blockSelection, rawValue } from "./agent-block-selection";
import { type ColumnFilter, describeFilters } from "./agent-table-model";
import type { AgentSelection } from "./composer-state";

interface Cell {
  row: number;
  column: number;
}
interface Area {
  top: number;
  bottom: number;
  left: number;
  right: number;
}

export function tableSelection(
  props: {
    id: string;
    title: string;
    table: AgentTable;
    onSelect: BlockSelect;
    onSelecting: (active: boolean) => void;
    selectionOpen: boolean;
  },
  rows: Accessor<AgentTable["rows"]>,
  filters: Accessor<ReadonlyMap<string, ColumnFilter>>,
  source: () => HTMLElement,
) {
  let root!: HTMLDivElement;
  const [anchor, setAnchor] = createSignal<Cell | null>(null);
  const [focus, setFocus] = createSignal<Cell | null>(null);
  const [dragging, setDragging] = createSignal(false);

  const area = createMemo((): Area | null => {
    const from = anchor();
    const to = focus();
    return from === null || to === null
      ? null
      : {
          top: Math.min(from.row, to.row),
          bottom: Math.max(from.row, to.row),
          left: Math.min(from.column, to.column),
          right: Math.max(from.column, to.column),
        };
  });
  const selected = (row: number, column: number): boolean => {
    const box = area();
    return (
      box !== null &&
      (dragging() || props.selectionOpen) &&
      row >= box.top &&
      row <= box.bottom &&
      column >= box.left &&
      column <= box.right
    );
  };

  const cellAt = (element: Element | null): { from: Cell; to: Cell } | null => {
    const cell = element?.closest<HTMLElement>("[data-cell]");
    if (!cell || !root.contains(cell)) return null;
    const [row, column] = cell.dataset.cell!.split(":").map(Number);
    return {
      from: { row: row!, column: column ?? 0 },
      to: { row: row!, column: column ?? props.table.columns.length - 1 },
    };
  };
  const begin = (event: PointerEvent): void => {
    const cell = cellAt(event.target as Element);
    if (event.button !== 0 || cell === null) return;
    const { from, to } = cell;
    setAnchor(from);
    setFocus(to);
    setDragging(true);
    props.onSelecting(true);
    root.setPointerCapture(event.pointerId);
  };
  const extend = (event: PointerEvent): void => {
    if (!dragging()) return;
    const cell = cellAt(document.elementFromPoint(event.clientX, event.clientY));
    if (cell !== null) setFocus(cell.to);
  };
  const stop = (): void => {
    setDragging(false);
    props.onSelecting(false);
  };
  // The actions take their hold on the row before the gesture lets go of it.
  const end = (event: PointerEvent): void => {
    if (!dragging()) return;
    const box = area();
    if (box !== null)
      props.onSelect(selectionOf(box), { x: event.clientX, y: event.clientY, source: source() });
    stop();
  };
  // A highlight is drawn by position, which rows that move no longer match.
  createEffect(
    on(
      rows,
      () => {
        if (dragging()) return;
        setAnchor(null);
        setFocus(null);
      },
      { defer: true },
    ),
  );

  const selectionOf = (box: Area): AgentSelection => {
    const picked = props.table.columns.slice(box.left, box.right + 1);
    const span =
      box.top === box.bottom ? `row ${box.top + 1}` : `rows ${box.top + 1}-${box.bottom + 1}`;
    const where = describeFilters(
      props.table.columns.map((column) => column.name),
      filters(),
    );
    return blockSelection(
      "Table",
      { id: props.id, title: props.title },
      { label: span, detail: `${span} of ${rows().length}${where ? ` where ${where}` : ""}` },
      picked.map((column) => column.name),
      rows()
        .slice(box.top, box.bottom + 1)
        .map((row) =>
          picked.map((column, index) => rawValue(column.type, row[box.left + index] ?? null)),
        ),
    );
  };

  onCleanup(() => {
    if (dragging()) stop();
  });
  return {
    selected,
    begin,
    extend,
    end,
    stop,
    bind: (element: HTMLDivElement) => {
      root = element;
    },
  };
}
