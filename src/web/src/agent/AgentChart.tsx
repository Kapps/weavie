import type { ECharts } from "echarts/core";
import { createEffect, createSignal, type JSX, on, onCleanup, onMount, Show } from "solid-js";
import type { AgentBlockValue, AgentChart as AgentChartData } from "../bridge";
import { onPreviewThemeChanged } from "../theme/controller";
import {
  type BlockSelect,
  chartPointSelection,
  chartRangeSelection,
} from "./agent-block-selection";
import { chartOption, chartPalette, loadECharts } from "./agent-charts";

/** A block chart; dragging across it selects that range, clicking a point selects the point. */
export function AgentChart(props: {
  chart: AgentChartData;
  id: string;
  title: string;
  onSelect: BlockSelect;
  onSelecting: (active: boolean) => void;
}): JSX.Element {
  let host: HTMLDivElement | undefined;
  let chart: ECharts | undefined;
  const [error, setError] = createSignal<string | null>(null);
  const block = () => ({ id: props.id, title: props.title });
  // Where the pointer was pressed or released, which the selection's actions open under.
  let pointer = { x: 0, y: 0 };
  const track = (event: PointerEvent): void => {
    pointer = { x: event.clientX, y: event.clientY };
  };

  const draw = (): void => {
    if (chart === undefined || host === undefined) return;
    chart.setOption(chartOption(props.chart, chartPalette(host)), {
      replaceMerge: ["series", "yAxis"],
    });
  };

  onMount(() => {
    let disposed = false;
    let resize: ResizeObserver | undefined;
    const failed = (failure: unknown) => setError(`Chart unavailable: ${String(failure)}`);
    const mount = (mounted: ECharts): void => {
      chart = mounted;
      draw();
      mounted.dispatchAction({
        type: "takeGlobalCursor",
        key: "brush",
        brushOption: { brushType: "lineX", brushMode: "single" },
      });
      mounted.getZr().on("mousedown", () => {
        props.onSelecting(true);
        // A brush can end outside the chart; its pointerup precedes the mouseup that ends it.
        document.addEventListener("pointerup", track, { capture: true, once: true });
      });
      mounted.getZr().on("mouseup", () => props.onSelecting(false));
      mounted.on("brushEnd", (event) => {
        const range = (event as { areas: { coordRange?: number[] }[] }).areas[0]?.coordRange;
        mounted.dispatchAction({ type: "brush", areas: [] });
        if (range?.length === 2)
          props.onSelect(chartRangeSelection(block(), props.chart, range[0]!, range[1]!), {
            ...pointer,
            source: mounted.getDom(),
          });
      });
      mounted.on("click", (point) => {
        if (point.seriesName === undefined || !Array.isArray(point.value)) return;
        props.onSelect(
          chartPointSelection(
            block(),
            props.chart,
            point.seriesName,
            point.value as [AgentBlockValue, AgentBlockValue],
          ),
          { ...pointer, source: mounted.getDom() },
        );
      });
    };
    loadECharts()
      .then((echarts) => {
        if (disposed || host === undefined) return;
        const element = host;
        resize = new ResizeObserver(([entry]) => {
          const { width, height } = entry!.contentRect;
          if (chart) chart.resize({ width, height });
          else if (width > 0 && height > 0) {
            try {
              mount(echarts.init(element, null, { renderer: "canvas", width, height }));
            } catch (failure) {
              failed(failure);
            }
          }
        });
        resize.observe(element);
      })
      .catch(failed);
    const offTheme = onPreviewThemeChanged(draw);
    onCleanup(() => {
      disposed = true;
      offTheme();
      resize?.disconnect();
      chart?.dispose();
    });
  });
  createEffect(on(() => props.chart, draw, { defer: true }));

  return (
    <Show
      when={error() === null}
      fallback={
        <p class="agent-block-error" role="status">
          {error()}
        </p>
      }
    >
      <div class="agent-chart" ref={host} onPointerDown={track} />
    </Show>
  );
}
