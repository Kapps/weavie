import { ChevronDown, ChevronRight } from "lucide-solid";
import { createEffect, createMemo, createSignal, For, type JSX, on, Show } from "solid-js";
import type { AgentTable as AgentTableData, ClientSession } from "../bridge";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import { AgentTableDetails } from "./AgentTableDetails";
import { AgentTableHead } from "./AgentTableHead";
import { AgentTableViewport, type TableNavigation } from "./AgentTableViewport";
import type { BlockSelect } from "./agent-block-selection";
import { ownOnFocus } from "./agent-command-owner";
import { agentDisplay } from "./agent-display";
import { type FocusedTable, tableFocusContext, tableModes } from "./agent-table-commands";
import { cellText, describeFilters, tableLevel, visibleRowIds } from "./agent-table-model";
import { tableSelection } from "./agent-table-selection";
import type { TableLayout, TableView } from "./block-store";
import "./agent-table.css";
import { limitWheelStep } from "./wheel-step";

export function AgentTable(props: {
  session: ClientSession;
  heading: (() => JSX.Element) | undefined;
  id: string;
  table: AgentTableData;
  title: string;
  view: TableView;
  layout: TableLayout;
  onSelect: BlockSelect;
  onSelecting: (active: boolean) => void;
  selectionOpen: boolean;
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
  const ids = createMemo(() => visibleRowIds(props.table, filters(), sort()));
  const record = (id: number) => props.table.rows[id - props.table.firstRowId]!;
  const rows = createMemo(() => ids().map(record));
  const filterSummary = createMemo(() =>
    describeFilters(
      props.table.columns.map((column) => column.name),
      filters(),
    ),
  );
  const tracks = createMemo(() =>
    mode() === "inspector" ? undefined : props.view.columns.tracks(props.table, mode() === "sheet"),
  );
  let navigation!: TableNavigation;
  const selection = tableSelection(props, rows, filters, () => navigation.scroller);
  const [focused, setFocused] = createSignal<number | null>(null);
  const activeId = createMemo(() => {
    const picked = inspected();
    return picked !== null && ids().includes(picked) ? picked : ids()[0];
  });
  const activeRecord = () => (activeId() === undefined ? undefined : record(activeId()!));
  let details: HTMLDivElement | undefined;
  let modes!: HTMLFieldSetElement;
  createEffect(
    on(activeId, () => {
      if (details) details.scrollTop = 0;
    }),
  );
  const showRow = (id: number): void => {
    if (mode() === "inspector") setInspected(id);
    else setExpanded(expanded() === id ? null : id);
  };
  const clearFilters = (): boolean => {
    if (!filterSummary()) return false;
    setFilters(new Map());
    return true;
  };
  const owner = ownOnFocus<FocusedTable>(tableFocusContext, () => ({
    session: props.session,
    setMode,
    clearFilters,
    showRow: () => {
      const current = focused();
      const index = current === null ? -1 : ids().indexOf(current);
      const target = index < 0 ? navigation.firstVisible() : index;
      const id = ids()[target];
      if (id === undefined) return false;
      showRow(id);
      navigation.reveal(target);
      return true;
    },
  }));
  const takeFocus = (event: Event): void => {
    owner(event);
    const item = (event.target as Element).closest<HTMLElement>("[data-index]");
    if (item && event.currentTarget instanceof Element && event.currentTarget.contains(item))
      setFocused(ids()[Number(item.dataset.index)] ?? null);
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
    const open = () => row() !== undefined && expanded() === ids()[index];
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
                  onClick={() => showRow(ids()[index]!)}
                >
                  {open() ? <ChevronDown /> : <ChevronRight />}
                </button>
                <span data-cell={index} title={`Select row ${index + 1}`}>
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
          aria-pressed={ids()[index] === activeId()}
          title={`Inspect row ${index + 1}${rowHint()}`}
          onClick={() => showRow(ids()[index]!)}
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
        "--agent-table-columns": tracks()?.template,
        "--agent-table-min-width": tracks()?.minimum,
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
        <Show when={!props.heading && !(mode() === "inspector" && filterSummary())}>
          <span>
            {rows().length === props.table.rows.length
              ? rows().length
              : `${rows().length} of ${props.table.rows.length}`}{" "}
            {props.table.rows.length === 1 ? "row" : "rows"}
          </span>
        </Show>
        <fieldset ref={modes} class="ui-button-group" aria-label="Table view">
          <For each={tableModes}>
            {(option) => (
              <button
                type="button"
                class="ui-button"
                aria-label={option.label}
                aria-pressed={mode() === option.mode}
                title={`${option.label} View${liveKeyHint(option.command)}`}
                onClick={() => setMode(option.mode)}
              >
                <span class="ui-icon" aria-hidden="true">
                  <option.icon />
                </span>
              </button>
            )}
          </For>
        </fieldset>
      </div>
      <Show when={mode()} keyed>
        {(current) =>
          current === "inspector" ? (
            <>
              <Show when={filterSummary()}>
                {(summary) => (
                  <div class="agent-table-filter-summary">
                    <span title={summary()}>
                      {ids().length} of {props.table.rows.length} rows · {summary()}
                    </span>
                    <button
                      type="button"
                      class="ui-button"
                      title={`Clear Table Filters${liveKeyHint(CommandIds.clearAgentTableFilters)}`}
                      onClick={() => {
                        modes.querySelector<HTMLButtonElement>('[aria-pressed="true"]')?.focus();
                        clearFilters();
                      }}
                    >
                      Clear filters
                    </button>
                  </div>
                )}
              </Show>
              <div class="agent-table-inspector">
                <AgentTableViewport
                  rows={ids()}
                  table={props.table}
                  layout={props.layout}
                  mode={current}
                  filtered={false}
                  bind={(nav) => (navigation = nav)}
                >
                  {recordButton}
                </AgentTableViewport>
                <div
                  class="agent-table-inspected"
                  ref={(element) => {
                    details = element;
                    limitWheelStep(element);
                  }}
                >
                  <Show
                    when={activeRecord()}
                    fallback={<span>{filterSummary() ? "No matching rows" : "No rows"}</span>}
                  >
                    {(row) => <AgentTableDetails table={props.table} row={row()} />}
                  </Show>
                </div>
              </div>
            </>
          ) : (
            <AgentTableViewport
              rows={ids()}
              table={props.table}
              layout={props.layout}
              mode={current}
              bind={(nav) => (navigation = nav)}
              filtered={!!filterSummary()}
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
