import { type JSX, Show, useContext } from "solid-js";
import type { AgentChart as ChartData, ClientSession, AgentTable as TableData } from "../bridge";
import { AgentChart } from "./AgentChart";
import { AgentTable } from "./AgentTable";
import { holdRow } from "./agent-block-selection";
import { AgentRowContext } from "./agent-row-context";
import { tableView } from "./block-store";
import type { AgentSelection } from "./composer-state";

/**
 * The chart or table of block `id`, where what the user selects attaches to the next prompt. `entryId` is the
 * transcript row a table's sort and filters are held for.
 */
export function AgentBlockContent(props: {
  session: ClientSession;
  onSelect: (selection: AgentSelection) => void;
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
  return (
    <>
      <Show when={props.chart}>
        {(chart) => (
          <AgentChart
            chart={chart()}
            id={props.id}
            title={props.title}
            onSelect={props.onSelect}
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
                onSelect={props.onSelect}
                onSelecting={selecting}
              />
            )}
          </Show>
        )}
      </Show>
    </>
  );
}
