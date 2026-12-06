import {
  createEffect,
  createMemo,
  createSignal,
  createUniqueId,
  For,
  type JSX,
  onCleanup,
  Show,
} from "solid-js";
import { Portal } from "solid-js/web";
import type { AgentUsageLimit, ClientSession } from "../bridge";
import {
  contextUsedPercent,
  formatLimitLabel,
  formatLimitValue,
  formatResetTime,
  formatTokenCount,
} from "./AgentUsageFormat";
import { agentUsage } from "./agent-usage-store";
import { observeLiveLimits, usageQuotaColor } from "./live-usage-limits";

export function AgentUsageIndicator(props: { session: ClientSession | null }): JSX.Element {
  const usage = () => agentUsage(props.session);
  const tooltipId = `agent-usage-${createUniqueId()}`;
  const [anchor, setAnchor] = createSignal<DOMRect | null>(null);
  const [liveLimits, setLiveLimits] = createSignal<AgentUsageLimit[]>([]);
  createEffect(() => onCleanup(observeLiveLimits(usage()?.limits ?? [], setLiveLimits)));
  const quotaColor = createMemo(() => usageQuotaColor(liveLimits()));
  const quotaLabel = createMemo(() =>
    liveLimits()
      .map((limit) => `${formatLimitLabel(limit.id)}: ${formatLimitValue(limit)}`)
      .join(", "),
  );
  let tooltip: HTMLDivElement | undefined;
  const open = (element: HTMLElement): void => {
    const bounds = element.getBoundingClientRect();
    setAnchor(bounds);
    queueMicrotask(() => tooltip !== undefined && placeTooltip(tooltip, bounds));
  };
  return (
    <Show when={usage()?.contextWindow}>
      {(context) => {
        const used = () => contextUsedPercent(context());
        return (
          <button
            type="button"
            class="ui-link-button agent-status-segment agent-status-usage"
            aria-label={[`Context window ${used()}% used`, quotaLabel()].filter(Boolean).join(", ")}
            aria-describedby={anchor() ? tooltipId : undefined}
            onPointerEnter={(event) => open(event.currentTarget)}
            onPointerLeave={() => setAnchor(null)}
            onFocus={(event) => open(event.currentTarget)}
            onBlur={() => setAnchor(null)}
            onClick={(event) => event.stopPropagation()}
            onKeyDown={(event) => {
              if (event.key === "Escape") setAnchor(null);
            }}
          >
            <span class="ui-icon" aria-hidden="true">
              <span
                class="agent-usage-circle"
                classList={{
                  "agent-usage-alert": liveLimits().some((limit) => limit.status !== "allowed"),
                }}
                style={{ color: quotaColor(), "--agent-usage-percent": `${used()}%` }}
              />
            </span>
            <Show when={anchor() !== null}>
              <Portal>
                <div id={tooltipId} ref={tooltip} class="agent-usage-tooltip" role="tooltip">
                  <UsageRow
                    title="Context window"
                    value={`${used()}% used`}
                    detail={`${formatTokenCount(context().usedTokens)} of ${formatTokenCount(context().capacityTokens)} tokens`}
                  />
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
                </div>
              </Portal>
            </Show>
          </button>
        );
      }}
    </Show>
  );
}

function UsageRow(props: {
  title: string;
  value: string;
  detail?: string | undefined;
  status?: AgentUsageLimit["status"] | undefined;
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

function placeTooltip(tooltip: HTMLDivElement, anchor: DOMRect): void {
  const margin = 8;
  tooltip.style.left = `${Math.max(
    margin,
    Math.min(anchor.left, window.innerWidth - tooltip.offsetWidth - margin),
  )}px`;
  const above = anchor.top - tooltip.offsetHeight - 6;
  tooltip.style.top = `${above >= margin ? above : anchor.bottom + 6}px`;
}
