import { createVirtualizer } from "@tanstack/solid-virtual";
import { createEffect, createSignal, For, type JSX, onCleanup } from "solid-js";
import type { AgentDisplay, AgentTable } from "../bridge";
import { observedRowHeight } from "./AgentPaneLayout";
import type { TableLayout } from "./block-store";
import { limitWheelStep } from "./wheel-step";

export interface TableNavigation {
  readonly scroller: HTMLElement;
  firstVisible(): number;
  reveal(index: number): void;
}

/** A bounded table viewport. One measured item includes the row and any open details. */
export function AgentTableViewport(props: {
  rows: readonly number[];
  table: AgentTable;
  filtered: boolean;
  header?: JSX.Element;
  mode: AgentDisplay["tableView"];
  layout: TableLayout;
  bind(navigation: TableNavigation): void;
  children: (index: number) => JSX.Element;
}): JSX.Element {
  let scroller!: HTMLDivElement;
  const header = props.header;
  const grid = props.mode !== "inspector";
  let restore = grid ? props.layout.anchor : undefined;
  const [headerHeight, setHeaderHeight] = createSignal(0);
  const [rect, setRect] = createSignal({ width: 0, height: 0 });
  createEffect(() => {
    if (!grid || props.filtered || !rect().height) return;
    props.layout.heights[props.mode] = {
      ...rect(),
      replacementCount: props.table.replacementCount,
    };
  });
  const cover = () => Math.min(headerHeight(), rect().height / 2);
  const virtualizer = createVirtualizer<HTMLDivElement, HTMLDivElement>({
    get count() {
      return props.rows.length;
    },
    get scrollMargin() {
      return headerHeight();
    },
    get scrollPaddingStart(): number {
      return cover();
    },
    estimateSize: () => 30,
    // Rows enough to fill any table on its first frame, before its viewport is observed.
    initialRect: { width: 0, height: window.innerHeight },
    getScrollElement: () => scroller,
    observeElementRect: (instance, notify) => {
      const viewport = instance.scrollElement;
      if (viewport === null) return;
      const observer = new ResizeObserver((entries) => {
        for (const entry of entries) {
          const { inlineSize, blockSize } = entry.borderBoxSize[0]!;
          if (entry.target === viewport) {
            const size = { width: inlineSize, height: blockSize };
            setRect(size);
            notify(size);
          } else setHeaderHeight(blockSize);
        }
        if (restore !== undefined && rect().width > 0 && headerHeight() > 0) {
          const index = props.rows.indexOf(restore);
          restore = undefined;
          if (index > 0) navigation.reveal(index);
        }
      });
      observer.observe(viewport, { box: "border-box" });
      if (header instanceof HTMLElement) observer.observe(header, { box: "border-box" });
      return () => observer.disconnect();
    },
    measureElement: observedRowHeight,
    overscan: 8,
  });
  const firstAt = (offset: number) =>
    virtualizer.getVirtualItemForOffset(offset + cover())?.index ?? 0;
  onCleanup(() => {
    if (!grid || restore !== undefined) return;
    const id = props.rows[firstAt(virtualizer.scrollOffset ?? 0)];
    if (id === undefined) delete props.layout.anchor;
    else props.layout.anchor = id;
  });
  const navigation: TableNavigation = {
    get scroller() {
      return scroller;
    },
    firstVisible: () => firstAt(scroller.scrollTop),
    reveal: (index) => virtualizer.scrollToIndex(index, { align: "start", behavior: "instant" }),
  };
  props.bind(navigation);
  const reserve = () => {
    if (!props.filtered) return undefined;
    const sample = props.layout.heights[props.mode];
    const measured =
      sample &&
      props.table.replacementCount === sample.replacementCount &&
      (!rect().width || sample.width === rect().width)
        ? sample.height
        : 0;
    // Appends keep the measured frame and can raise its single-line minimum.
    return `clamp(${measured}px, calc(var(--agent-table-header-height) + ${props.table.rows.length} * var(--agent-table-single-line)), var(--agent-table-viewport))`;
  };
  const spacers = () => {
    const items = virtualizer.getVirtualItems();
    const margin = headerHeight();
    const top = (items[0]?.start ?? margin) - margin;
    return { top, bottom: virtualizer.getTotalSize() - ((items.at(-1)?.end ?? margin) - margin) };
  };
  return (
    <div
      class="agent-table-body"
      ref={(element) => {
        scroller = element;
        limitWheelStep(element);
      }}
      style={{
        "--agent-table-header-height": `${headerHeight()}px`,
        "--agent-table-unfiltered-height": reserve(),
        // The sticky heading covers this much of the top, so a page or wheel step leaves it out.
        "scroll-padding-top": `${cover()}px`,
      }}
    >
      {header}
      {/* Rows lie in flow between spacers, so the first layout gives them their real heights. */}
      <div
        class="agent-table-rows"
        style={{ "padding-top": `${spacers().top}px`, "padding-bottom": `${spacers().bottom}px` }}
      >
        <For each={virtualizer.getVirtualItems()}>
          {(item) => (
            <div
              class="agent-table-item"
              data-index={item.index}
              ref={(element) =>
                queueMicrotask(() => element.isConnected && virtualizer.measureElement(element))
              }
            >
              {props.children(item.index)}
            </div>
          )}
        </For>
      </div>
    </div>
  );
}
