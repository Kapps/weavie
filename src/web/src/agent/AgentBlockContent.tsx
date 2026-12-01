import { createSignal, type JSX, onCleanup, onMount, Show, useContext } from "solid-js";
import type { AgentChart as ChartData, ClientSession, AgentTable as TableData } from "../bridge";
import { notify } from "../notify/notify";
import { AgentChart } from "./AgentChart";
import { AgentTable } from "./AgentTable";
import { type BlockSelect, holdRow } from "./agent-block-selection";
import { rowSelectionActions } from "./agent-reply-selection";
import { AgentRowContext } from "./agent-row-context";
import { tableView } from "./block-store";
import type { ConversationSelections } from "./composer-store";

/**
 * The chart or table of block `id`, where what the user selects offers to comment on it or attach it. `entryId` is the
 * transcript row a table's sort and filters are held for.
 */
export function AgentBlockContent(props: {
  session: ClientSession;
  selections: ConversationSelections;
  entryId: string;
  id: string;
  title: string;
  chart: ChartData | null | undefined;
  tableHeading?: () => JSX.Element;
  table: TableData | null | undefined;
}): JSX.Element {
  const row = useContext(AgentRowContext);
  // The row holding the block stays mounted mid-gesture; in a tab nothing unmounts it.
  const selecting = (active: boolean): void => {
    if (row !== undefined) holdRow("gesture", row.rowId, active);
  };
  let host!: HTMLDivElement;
  let actions: ReturnType<typeof rowSelectionActions> | undefined;
  // A table's selection stays drawn while its actions are open.
  const [open, setOpen] = createSignal(false);
  onMount(() => {
    actions = rowSelectionActions(host, props.selections, row, setOpen);
    onCleanup(() => actions?.dispose());
  });
  const select: BlockSelect = (selection, point) => {
    const reason = props.selections.unavailable();
    if (reason !== null) notify("warn", reason);
    else actions?.show(selection, point);
  };
  return (
    <div class="agent-block-content" ref={host}>
      <Show when={props.chart}>
        {(chart) => (
          <AgentChart
            chart={chart()}
            id={props.id}
            title={props.title}
            onSelect={select}
            onSelecting={selecting}
          />
        )}
      </Show>
      <Show when={props.table}>
        {(table) => (
          <Show when={tableView(props.session, props.entryId)} keyed>
            {(view) => (
              <AgentTable
                layout={row === undefined ? view.layouts.tab : view.layouts.transcript}
                heading={props.tableHeading}
                session={props.session}
                table={table()}
                view={view}
                id={props.id}
                title={props.title}
                onSelect={select}
                onSelecting={selecting}
                selectionOpen={open()}
              />
            )}
          </Show>
        )}
      </Show>
    </div>
  );
}
