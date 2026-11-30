import { createVirtualizer } from "@tanstack/solid-virtual";
import { createSignal, For, type JSX } from "solid-js";
import { observedRowHeight } from "./AgentPaneLayout";

/** A bounded table viewport. One measured item includes the row and any open details. */
export function AgentTableViewport(props: {
  count: number;
  filtered: boolean;
  header?: JSX.Element;
  children: (index: number) => JSX.Element;
}): JSX.Element {
  let scroller!: HTMLDivElement;
  const header = props.header;
  const [headerHeight, setHeaderHeight] = createSignal(0);
  const [unfilteredHeight, setUnfilteredHeight] = createSignal(0);
  const virtualizer = createVirtualizer<HTMLDivElement, HTMLDivElement>({
    get count() {
      return props.count;
    },
    get scrollMargin() {
      return headerHeight();
    },
    estimateSize: () => 30,
    getScrollElement: () => scroller,
    observeElementRect: (instance, notify) => {
      const viewport = instance.scrollElement;
      if (viewport === null) return;
      const observer = new ResizeObserver((entries) => {
        for (const entry of entries) {
          const { inlineSize: width, blockSize: height } = entry.borderBoxSize[0]!;
          if (entry.target === viewport) {
            if (!props.filtered) setUnfilteredHeight(height);
            notify({ width, height });
          } else setHeaderHeight(height);
        }
      });
      observer.observe(viewport, { box: "border-box" });
      if (header instanceof HTMLElement) observer.observe(header, { box: "border-box" });
      return () => observer.disconnect();
    },
    measureElement: observedRowHeight,
    overscan: 8,
  });
  return (
    <div
      class="agent-table-body"
      ref={scroller}
      style={{
        "--agent-table-header-height": `${headerHeight()}px`,
        "--agent-table-unfiltered-height": props.filtered ? `${unfilteredHeight()}px` : undefined,
      }}
    >
      {header}
      <div class="agent-table-rows" style={{ height: `${virtualizer.getTotalSize()}px` }}>
        <For each={virtualizer.getVirtualItems()}>
          {(item) => (
            <div
              class="agent-table-item"
              data-index={item.index}
              ref={(element) =>
                queueMicrotask(() => element.isConnected && virtualizer.measureElement(element))
              }
              style={{ transform: `translateY(${item.start - headerHeight()}px)` }}
            >
              {props.children(item.index)}
            </div>
          )}
        </For>
      </div>
    </div>
  );
}
