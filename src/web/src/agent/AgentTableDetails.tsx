import { For, type JSX } from "solid-js";
import type { AgentTable } from "../bridge";
import { cellText } from "./agent-table-model";

/** A record's complete fields, including multiline and empty values. */
export function AgentTableDetails(props: {
  table: AgentTable;
  row: AgentTable["rows"][number];
}): JSX.Element {
  return (
    <dl class="agent-table-details">
      <For each={props.table.columns}>
        {(column, index) => (
          <div>
            <dt>{column.name}</dt>
            <dd>{cellText(props.table, index(), props.row[index()] ?? null)}</dd>
          </div>
        )}
      </For>
    </dl>
  );
}
