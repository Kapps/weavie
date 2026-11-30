import { ChevronDown, ChevronRight } from "lucide-solid";
import { createMemo, createSignal, For, type JSX, Show } from "solid-js";
import type { AgentTable as AgentTableData, ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import { AgentTableDetails } from "./AgentTableDetails";
import { AgentTableHead } from "./AgentTableHead";
import { AgentTableViewport } from "./AgentTableViewport";
import { ownOnFocus } from "./agent-command-owner";
import { agentDisplay } from "./agent-display";
import { type FocusedTable, tableFocusContext, tableModes } from "./agent-table-commands";
import {
  cellText,
  compareCells,
  filterActive,
  passesFilter,
  tableColumns,
  tableLevel,
} from "./agent-table-model";
import { tableSelection } from "./agent-table-selection";
import type { TableView } from "./block-store";
import type { AgentSelection } from "./composer-state";
import "./agent-table.css";

type Row = AgentTableData["rows"][number];

export function AgentTable(props: {
  session: ClientSession;
  heading: (() => JSX.Element) | undefined;
  id: string;
  table: AgentTableData;
  title: string;
  view: TableView;
  onSelect: (selection: AgentSelection) => void;
  onSelecting: (active: boolean) => void;
}): JSX.Element {
  const {
    sort,
    setSort,
    filters,
    setFilters,
    mode: [override, setMode],
    expanded: [expanded, setExpanded],
    inspected: [inspected, setInspected],
  } = props.view;
  const mode = () => override() ?? agentDisplay().tableView;
  const rows = createMemo(() => {
    const active = props.table.columns.flatMap((column, index) => {
      const filter = filters().get(column.name);
      return filterActive(filter) ? [{ index, filter: filter! }] : [];
    });
    const shown = props.table.rows.filter((row) =>
      active.every(({ index, filter }) =>
        passesFilter(filter, cellText(props.table, index, row[index] ?? null)),
      ),
    );
    const order = sort();
    if (order !== null) {
      shown.sort(
        (left, right) =>
          compareCells(left[order.column], right[order.column]) * (order.descending ? -1 : 1),
      );
    }
    return shown;
  });

  const tracks = createMemo(() => tableColumns(props.table));
  const selection = tableSelection(props, rows, filters);
  const [focused, setFocused] = createSignal<Row | null>(null);
  const activeRecord = createMemo(() => {
    const picked = inspected();
    return picked && rows().includes(picked) ? picked : rows()[0];
  });
  const showRow = (row: Row): void => {
    if (mode() === "inspector") setInspected(row);
    else setExpanded(expanded() === row ? null : row);
  };
  const owner = ownOnFocus<FocusedTable>(tableFocusContext, () => ({
    session: props.session,
    setMode,
    showRow: () => {
      const current = focused();
      const row = current && rows().includes(current) ? current : rows()[0];
      if (!row) return false;
      showRow(row);
      return true;
    },
  }));
  const takeFocus = (event: Event): void => {
    owner(event);
    const item = (event.target as Element).closest<HTMLElement>("[data-index]");
    if (item && event.currentTarget instanceof Element && event.currentTarget.contains(item))
      setFocused(rows()[Number(item.dataset.index)] ?? null);
  };
  const head = () => (
    <AgentTableHead
      table={props.table}
      sort={sort()}
      onSort={setSort}
      filters={filters()}
      onFilters={setFilters}
    />
  );
  const rowHint = createMemo(() => liveKeyHint(CommandIds.showAgentTableRow));
  const gridRow = (index: number): JSX.Element => {
    const row = () => rows()[index];
    const open = () => row() !== undefined && expanded() === row();
    return (
      <Show when={row()}>
        {(record) => (
          <>
            <div class="agent-table-row">
              <span class="agent-table-gutter">
                <button
                  type="button"
                  class="ui-icon-button"
                  aria-expanded={open()}
                  aria-label={`${open() ? "Collapse" : "Expand"} row ${index + 1}`}
                  title={`${open() ? "Collapse" : "Expand"} row ${index + 1}${rowHint()}`}
                  onClick={() => showRow(record())}
                >
                  {open() ? <ChevronDown /> : <ChevronRight />}
                </button>
                <span data-cell={index} title={`Attach row ${index + 1}`}>
                  {index + 1}
                </span>
              </span>
              <For each={props.table.columns}>
                {(column, columnIndex) => {
                  const value = () => record()[columnIndex()] ?? null;
                  const text = () => cellText(props.table, columnIndex(), value());
                  return (
                    <span
                      class="agent-table-cell"
                      classList={{
                        "agent-table-selected": selection.selected(index, columnIndex()),
                        "agent-table-number": column.type === "number",
                      }}
                      title={text()}
                      data-level={column.type === "level" ? tableLevel(value()) : undefined}
                      data-cell={`${index}:${columnIndex()}`}
                    >
                      {text()}
                    </span>
                  );
                }}
              </For>
            </div>
            <Show when={open()}>
              <AgentTableDetails table={props.table} row={record()} />
            </Show>
          </>
        )}
      </Show>
    );
  };
  const recordButton = (index: number): JSX.Element => (
    <Show when={rows()[index]}>
      {(row) => (
        <button
          type="button"
          class="ui-row agent-table-record"
          aria-pressed={row() === activeRecord()}
          title={`Inspect row ${index + 1}${rowHint()}`}
          onClick={() => showRow(row())}
        >
          <span class="agent-table-index">{index + 1}</span>
          <span>{cellText(props.table, 0, row()[0] ?? null)}</span>
        </button>
      )}
    </Show>
  );
  return (
    <div
      class="agent-table"
      data-mode={mode()}
      style={{
        "--agent-table-columns": tracks().template,
        "--agent-table-min-width": tracks().minimum,
      }}
      ref={selection.bind}
      onFocusIn={takeFocus}
      onPointerDown={(event) => {
        takeFocus(event);
        selection.begin(event);
      }}
      onPointerMove={selection.extend}
      onPointerUp={selection.end}
      onPointerCancel={selection.stop}
    >
      <div class="agent-table-tools">
        {props.heading?.()}
        <Show when={!props.heading}>
          <span>
            {rows().length === props.table.rows.length
              ? rows().length
              : `${rows().length} of ${props.table.rows.length}`}{" "}
            {props.table.rows.length === 1 ? "row" : "rows"}
          </span>
        </Show>
        <fieldset class="ui-button-group" aria-label="Table view">
          <For each={tableModes}>
            {(option) => (
              <button
                type="button"
                class="ui-button"
                aria-pressed={mode() === option.mode}
                title={`${option.label} View${liveKeyHint(option.command)}`}
                onClick={() => setMode(option.mode)}
              >
                {option.label}
              </button>
            )}
          </For>
        </fieldset>
      </div>
      <Show when={mode()} keyed>
        {(current) =>
          current === "inspector" ? (
            <div class="agent-table-inspector">
              <AgentTableViewport count={rows().length} filtered={false}>
                {recordButton}
              </AgentTableViewport>
              <div class="agent-table-inspected">
                <Show when={activeRecord()} fallback={<span>No rows</span>}>
                  {(row) => <AgentTableDetails table={props.table} row={row()} />}
                </Show>
              </div>
            </div>
          ) : (
            <AgentTableViewport
              count={rows().length}
              filtered={rows().length !== props.table.rows.length}
              header={head()}
            >
              {gridRow}
            </AgentTableViewport>
          )
        }
      </Show>
    </div>
  );
}
