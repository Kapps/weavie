import { For, type JSX, Show } from "solid-js";
import { formatTokenCount } from "./AgentUsageFormat";
import { costValue, tokenValue, type UsageFigures, type UsageValue } from "./model-usage";

/** A label and its value. A partial figure carries an asterisk that the footnote explains. */
export function UsageRow(props: {
  title: string;
  value: string | readonly UsageValue[];
  detail?: string | undefined;
  status?: string | undefined;
}): JSX.Element {
  const parts = () =>
    typeof props.value === "string" ? [{ text: props.value, partial: false }] : props.value;
  return (
    <div class="agent-usage-tooltip-section">
      <span class="agent-usage-tooltip-label">{props.title}</span>
      <span class="agent-usage-tooltip-value" data-status={props.status}>
        <For each={parts()}>
          {(part, index) => (
            <>
              {index() > 0 ? " · " : ""}
              {part.text}
              <Show when={part.partial}>
                <sup
                  class="agent-usage-tooltip-mark"
                  classList={{ "agent-usage-tooltip-mark-hang": index() === parts().length - 1 }}
                >
                  *
                </sup>
              </Show>
            </>
          )}
        </For>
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

/** Components share a row; when one is partial, the row's value is a lower bound. */
function components(figures: UsageFigures | undefined, ...keys: TokenKey[]): UsageValue | null {
  const values = keys.map((key) => count(figures?.tokens[key]));
  if (values.every((value) => !value)) return null;
  return {
    text: values.map((value) => value ?? "—").join(" / "),
    partial: keys.some((key) => figures?.partialComponents.includes(key)),
  };
}

/** The tokens and cost that are known, or null when neither is. */
export function spendValues(figures: UsageFigures): UsageValue[] | null {
  const parts = [
    figures.coverage === "unavailable" ? null : tokenValue(figures),
    figures.cost ? costValue(figures) : null,
  ].filter((part) => part !== null);
  return parts.length > 0 ? parts : null;
}

/** A scope's headline figures and the token breakdown that was reported. */
export function UsageDetail(props: {
  title: string;
  note?: string | undefined;
  figures: UsageFigures | undefined;
  status: string;
}): JSX.Element {
  const row = (title: string, ...keys: TokenKey[]) => (
    <Show when={components(props.figures, ...keys)}>
      {(value) => <UsageRow title={title} value={[value()]} />}
    </Show>
  );
  return (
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
        <UsageRow title="Tokens" value={[tokenValue(props.figures)]} />
        <UsageRow title="Estimated API cost" value={[costValue(props.figures)]} />
        {row("Input / output", "inputTokens", "outputTokens")}
        {row("Cache read / write", "cachedInputTokens", "cachedWriteTokens")}
        {row("Fresh input", "freshInputTokens")}
        {row("Reasoning", "thoughtTokens")}
        <Show when={count(props.figures?.requests)}>
          {(value) => <UsageRow title="Model requests" value={value()} />}
        </Show>
      </Show>
    </UsageGroup>
  );
}

/** The popup's last line: the work whose usage was not reported, which is why a figure is starred. */
export function UsageFootnote(props: { figures: UsageFigures | undefined }): JSX.Element {
  const names = () => {
    const gaps = props.figures?.gaps ?? [];
    return gaps.length === 0 && props.figures?.costCoverage === "partial" ? ["some prices"] : gaps;
  };
  return (
    <Show when={names().length > 0}>
      <UsageGroup>
        <span class="agent-usage-tooltip-detail">* Not reported: {names().join(", ")}</span>
      </UsageGroup>
    </Show>
  );
}
