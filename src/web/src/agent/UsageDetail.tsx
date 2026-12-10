import { For, type JSX, Show } from "solid-js";
import { formatTokenCount } from "./AgentUsageFormat";
import { costLabel, tokenLabel, type UsageFigures, type UsageSummary } from "./model-usage";

export function UsageRow(props: {
  title: string;
  value: string;
  detail?: string | undefined;
  status?: string | undefined;
}): JSX.Element {
  return (
    <div class="agent-usage-tooltip-section">
      <span class="agent-usage-tooltip-label">{props.title}</span>
      <span class="agent-usage-tooltip-value" data-status={props.status}>
        {props.value}
      </span>
      <Show when={props.detail}>
        {(detail) => <span class="agent-usage-tooltip-detail">{detail()}</span>}
      </Show>
    </div>
  );
}

/** Rows read together; groups are divided from each other. */
export function UsageGroup(props: { children: JSX.Element }): JSX.Element {
  return <div class="agent-usage-tooltip-group">{props.children}</div>;
}

type TokenKey = keyof UsageFigures["tokens"];

const count = (value: number | null | undefined) =>
  value != null && Number.isSafeInteger(value) ? formatTokenCount(value) : null;

/** Components share a row; a partial one is the lower bound of what was reported, so its whole row reads "At least". */
function components(figures: UsageFigures | undefined, ...keys: TokenKey[]): string | null {
  const values = keys.map((key) => count(figures?.tokens[key]));
  if (values.every((value) => !value)) return null;
  const bound = keys.some((key) => figures?.partialComponents.includes(key));
  return `${bound ? "At least " : ""}${values.map((value) => value ?? "—").join(" / ")}`;
}

/** The tokens and cost that are known, or null when neither is. */
export function spendLabel(figures: UsageFigures): string | null {
  const parts = [
    figures.coverage === "unavailable" ? null : tokenLabel(figures),
    figures.cost ? costLabel(figures) : null,
  ].filter(Boolean);
  return parts.length > 0 ? parts.join(" · ") : null;
}

/** A scope's headline figures, the breakdown that was reported, what was not, and who contributed. */
export function UsageDetail(props: {
  title: string;
  note?: string | undefined;
  summary: UsageSummary | undefined;
  status: string;
}): JSX.Element {
  const figures = () => props.summary?.figures;
  const io = () => components(figures(), "inputTokens", "outputTokens");
  const cache = () => components(figures(), "cachedInputTokens", "cachedWriteTokens");
  const contributors = () => props.summary?.contributors ?? [];
  const unreported = () => [
    ...new Set(
      [
        io() ? null : "input / output",
        cache() ? null : "cache",
        count(figures()?.requests) ? null : "requests",
        !figures()?.cost && contributors().some((row) => row.figures.cost)
          ? "cost (mixed units)"
          : null,
        // "<activity> usage" already names an unreported share's cost.
        ...(figures()?.costCoverage === "partial"
          ? contributors()
              .filter((row) => row.figures.costCoverage !== "complete")
              .map((row) => `${row.activity[0]?.toLowerCase()}${row.activity.slice(1)}`)
              .filter((name) => !figures()?.gaps.includes(`${name} usage`))
              .map((name) => `${name} cost`)
          : []),
        ...(figures()?.gaps ?? []),
      ].filter(Boolean),
    ),
  ];
  return (
    <>
      <UsageGroup>
        <div class="agent-usage-tooltip-section agent-usage-tooltip-head">
          <span class="agent-usage-tooltip-title" title={props.title}>
            {props.title}
          </span>
          <span class="agent-usage-tooltip-value">{props.note}</span>
        </div>
        <Show
          when={!props.status}
          fallback={<span class="agent-usage-tooltip-detail">{props.status}</span>}
        >
          <UsageRow title="Tokens" value={tokenLabel(figures())} />
          <UsageRow title="Estimated API cost" value={costLabel(figures())} />
          <Show when={io()}>{(value) => <UsageRow title="Input / output" value={value()} />}</Show>
          <Show when={cache()}>
            {(value) => <UsageRow title="Cache read / write" value={value()} />}
          </Show>
          <Show when={components(figures(), "freshInputTokens")}>
            {(value) => <UsageRow title="Fresh input" value={value()} />}
          </Show>
          <Show when={components(figures(), "thoughtTokens")}>
            {(value) => <UsageRow title="Reasoning" value={value()} />}
          </Show>
          <Show when={count(figures()?.requests)}>
            {(value) => <UsageRow title="Model requests" value={value()} />}
          </Show>
          <Show when={unreported().length > 0}>
            <span class="agent-usage-tooltip-detail">Not reported: {unreported().join(", ")}</span>
          </Show>
        </Show>
      </UsageGroup>
      <Show when={props.summary?.contributors.length}>
        <UsageGroup>
          <For each={props.summary?.contributors}>
            {(row) => (
              <UsageRow
                title={[row.activity, row.model ?? row.provider].join(" · ")}
                value={
                  spendLabel(row.figures) ?? `${row.count} ${row.count === 1 ? "run" : "runs"}`
                }
              />
            )}
          </For>
        </UsageGroup>
      </Show>
    </>
  );
}
