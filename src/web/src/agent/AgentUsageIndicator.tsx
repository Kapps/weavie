import { createEffect, createMemo, createSignal, For, type JSX, onCleanup, Show } from "solid-js";
import type { AgentUsageLimit, ClientSession } from "../bridge";
import {
  contextUsedPercent,
  formatLimitLabel,
  formatLimitValue,
  formatResetTime,
  formatTokenCount,
} from "./AgentUsageFormat";
import { agentUsage } from "./agent-usage-store";
import { observeLiveLimits, usageCircle } from "./live-usage-limits";
import { inspectUsage, usageRevision } from "./model-usage";
import { spendValues, UsageDetail, UsageFootnote, UsageGroup, UsageRow } from "./UsageDetail";
import { createUsagePreview } from "./UsagePreview";

export function AgentUsageIndicator(props: { session: ClientSession | null }): JSX.Element {
  const usage = () => agentUsage(props.session);
  const preview = createUsagePreview(() => props.session);
  const inspection = inspectUsage(
    () => props.session,
    preview.visible,
    () => ({ run: null, visit: 0 }),
  );
  const [liveLimits, setLiveLimits] = createSignal<AgentUsageLimit[]>([]);
  createEffect(() => onCleanup(observeLiveLimits(usage()?.limits ?? [], setLiveLimits)));
  const quotaLabel = createMemo(() =>
    liveLimits()
      .map((limit) => `${formatLimitLabel(limit.id)}: ${formatLimitValue(limit)}`)
      .join(", "),
  );
  const used = () => (usage()?.contextWindow ? contextUsedPercent(usage()!.contextWindow!) : null);
  const circle = createMemo(() => usageCircle(liveLimits(), used() ?? 0));
  return (
    <Show when={usage()?.contextWindow || usageRevision(props.session) !== null}>
      <button
        type="button"
        class="ui-link-button agent-status-segment agent-status-usage"
        aria-description="Inspect session tokens and estimated API cost"
        aria-label={[
          used() === null ? "Session usage" : `Context window ${used()}% used`,
          quotaLabel(),
        ]
          .filter(Boolean)
          .join(", ")}
        {...preview.bind}
      >
        <span class="ui-icon" aria-hidden="true">
          <span
            class="agent-usage-circle"
            style={{
              color: circle().color,
              "--agent-usage-percent": `${circle().fillPercent}%`,
            }}
          />
        </span>
      </button>
      {preview.render(() => (
        <>
          <UsageDetail
            title="Session usage"
            figures={inspection.detail()?.summary?.figures}
            status={inspection.detail() ? "" : inspection.status()}
          />
          <Show when={inspection.detail()?.subtotals.length}>
            <UsageGroup>
              <For each={inspection.detail()?.subtotals}>
                {(subtotal) => (
                  <UsageRow
                    title={subtotal.label}
                    value={spendValues(subtotal.figures) ?? "Not reported"}
                  />
                )}
              </For>
            </UsageGroup>
          </Show>
          <Show when={usage()?.contextWindow || liveLimits().length > 0}>
            <UsageGroup>
              <Show when={usage()?.contextWindow}>
                {(context) => (
                  <UsageRow
                    title="Context window"
                    value={`${used()}% used`}
                    detail={`${formatTokenCount(context().usedTokens)} of ${formatTokenCount(context().capacityTokens)} tokens`}
                  />
                )}
              </Show>
              <For each={liveLimits()}>
                {(limit) => (
                  <UsageRow
                    title={formatLimitLabel(limit.id)}
                    value={formatLimitValue(limit)}
                    status={limit.status}
                    detail={
                      limit.resetsAtMs === null
                        ? undefined
                        : `Resets ${formatResetTime(limit.resetsAtMs)}`
                    }
                  />
                )}
              </For>
            </UsageGroup>
          </Show>
          <UsageFootnote figures={inspection.detail()?.summary?.figures} />
        </>
      ))}
    </Show>
  );
}
