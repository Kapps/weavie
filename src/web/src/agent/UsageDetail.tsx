import { For, type JSX, Show } from "solid-js";
import { formatTokenCount } from "./AgentUsageFormat";
import { tokenLabel, type UsageSummary } from "./model-usage";

export function UsageRow(props: {
  title: string;
  value: string;
  detail?: string | undefined;
  status?: string | undefined;
}): JSX.Element {
  return (
    <div class="agent-usage-tooltip-section">
      <span class="agent-usage-tooltip-title">{props.title}</span>
      <span class="agent-usage-tooltip-value" data-status={props.status}>
        {props.value}
      </span>
      <Show when={props.detail}>
        {(detail) => <span class="agent-usage-tooltip-detail">{detail()}</span>}
      </Show>
    </div>
  );
}

export function UsageDetail(props: {
  title: string;
  summary: UsageSummary | undefined;
  status?: string | undefined;
}): JSX.Element {
  const figures = () => props.summary?.figures;
  const count = (value: number | null | undefined) =>
    value != null && Number.isSafeInteger(value) ? formatTokenCount(value) : "Unavailable";
  const component = (key: keyof UsageSummary["figures"]["tokens"]) => {
    const f = figures();
    const value = f?.tokens[key];
    if (value == null || !Number.isSafeInteger(value)) return "Unavailable";
    return f?.partialComponents.includes(key) ? `At least ${count(value)}` : count(value);
  };
  const cost = () => figures()?.cost;
  return (
    <>
      <UsageRow
        title={props.title}
        value={props.status || tokenLabel(figures())}
        detail={
          figures()
            ? [
                ...figures()!.gaps,
                "Covers reported model activity. Hidden provider or tool work may add usage.",
              ].join(" · ")
            : undefined
        }
      />
      <Show when={figures()}>
        {(f) => (
          <>
            <UsageRow
              title="Input / output"
              value={`${component("inputTokens")} / ${component("outputTokens")}`}
            />
            <UsageRow
              title="Cache read / write"
              value={`${component("cachedInputTokens")} / ${component("cachedWriteTokens")}`}
            />
            <Show when={f().tokens.freshInputTokens !== null}>
              <UsageRow title="Fresh input" value={component("freshInputTokens")} />
            </Show>
            <Show when={f().tokens.thoughtTokens !== null}>
              <UsageRow title="Reasoning" value={component("thoughtTokens")} />
            </Show>
            <UsageRow title="Model requests" value={count(f().requests)} />
            <UsageRow
              title="Estimated API cost"
              value={cost() ? `${cost()!.amount} ${cost()!.currency}` : "Unavailable"}
            />
          </>
        )}
      </Show>
      <For each={props.summary?.contributors}>
        {(row) => (
          <UsageRow
            title={row.activity}
            value={tokenLabel(row.figures)}
            detail={[
              `${row.count} ×`,
              row.provider,
              row.model,
              row.lastReading?.tokens?.totalTokens != null
                ? `${row.lastReading.provisional ? "Provisional agent reading" : "Last agent reading"} ${count(row.lastReading.tokens.totalTokens)} tokens · scope uncertain`
                : "",
              row.figures.cost
                ? `Estimated API cost ${row.figures.cost.amount} ${row.figures.cost.currency}`
                : row.reportedCosts
                    .map((c) => `Estimated API cost ${c.amount} ${c.currency} (individual report)`)
                    .join(" · "),
            ]
              .filter(Boolean)
              .join(" · ")}
          />
        )}
      </For>
    </>
  );
}
