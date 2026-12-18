import { createEffect, createSignal, type JSX, onCleanup, Show } from "solid-js";
import type { ClientSession } from "../bridge";
import type { FileIndex } from "../files/file-index";
import type { FileAnchor } from "../files/reveal";
import type { SymbolActions } from "../symbols/symbol-match";
import { onCaptionContextMenu, onCaptionMouseDown } from "./caption-press";
import { Menu } from "./Menu";
import { Omnibar } from "./Omnibar";
import { WeavieIcon } from "./WeavieIcon";
import { WindowControls } from "./WindowControls";

// The window's title bar on every host, drawn from the host's chrome description: menus, omnibar, build
// badge, and whichever window buttons the page draws. Empty bar space is marked `data-caption`; on Windows
// CSS `app-region` makes it the caption, elsewhere a press there goes to the host (caption-press.ts).
export function TitleBar(props: {
  chrome: WeavieWindowChrome;
  readingColumn: Element | null;
  maximized: boolean;
  focused: boolean;
  session: ClientSession | null;
  index: FileIndex;
  root: string | null;
  currentFile: string | null;
  onOpenFile: (abs: string, anchor: FileAnchor) => void;
  symbols: (session: ClientSession | null) => SymbolActions;
}): JSX.Element {
  const shell = window.__WEAVIE_SHELL__;
  const label = (): string => shell?.workspaceLabel ?? "weavie";
  const build = (): string => shell?.buildNumber ?? "";
  let bar!: HTMLDivElement;
  let left!: HTMLDivElement;
  let right!: HTMLDivElement;
  const [searchStyle, setSearchStyle] = createSignal<JSX.CSSProperties>({});
  createEffect(() => {
    const column = props.readingColumn;
    if (!column) {
      setSearchStyle({});
      return;
    }
    const observer = new ResizeObserver(() => {
      const box = column.getBoundingClientRect();
      setSearchStyle(
        searchPlacement(
          box.left + box.width / 2,
          left.getBoundingClientRect().right,
          right.getBoundingClientRect().left,
        ),
      );
    });
    // Panel and window resizes can move a fixed-width column or the controls beside it.
    for (const element of [column, column.parentElement!, bar, left, right]) {
      observer.observe(element, { box: "border-box" });
    }
    onCleanup(() => observer.disconnect());
  });

  return (
    // biome-ignore lint/a11y/noStaticElementInteractions: window dragging is pointer-only; the OS owns its keyboard path.
    <div
      class="titlebar"
      ref={bar}
      classList={{ blurred: !props.focused, reading: props.readingColumn !== null }}
      style={barStyle(props.chrome)}
      data-caption
      onMouseDown={onCaptionMouseDown}
      onContextMenu={onCaptionContextMenu}
    >
      <div class="tb-left" ref={left} data-caption>
        <WindowControls actions={props.chrome.controls.start} maximized={props.maximized} />
        <Show when={props.chrome.menus}>
          <span class="tb-icon ui-icon" aria-hidden="true" data-caption>
            <WeavieIcon />
          </span>
          <Menu />
        </Show>
      </div>

      <div class="tb-center" style={searchStyle()} data-caption>
        <Omnibar
          session={props.session}
          index={props.index}
          root={props.root}
          currentFile={props.currentFile}
          workspaceLabel={label()}
          onOpenFile={props.onOpenFile}
          symbols={props.symbols}
        />
      </div>

      <div class="tb-controls" ref={right} data-caption>
        <Show when={build()}>
          <span class="tb-build" title={`Weavie ${build()}`} data-caption>
            {build()}
          </span>
        </Show>
        <WindowControls actions={props.chrome.controls.end} maximized={props.maximized} />
      </div>
    </div>
  );
}

// Includes the slot padding, search icon and room to type.
const MIN_SEARCH_SLOT = 120;

function searchPlacement(target: number, start: number, end: number): JSX.CSSProperties {
  const minHalfWidth = Math.min(MIN_SEARCH_SLOT, end - start) / 2;
  const x = Math.max(start + minHalfWidth, Math.min(target, end - minHalfWidth));
  // Removing twice the offset from one side centres the remaining space on the column.
  const offset = 2 * x - start - end;
  return {
    "margin-left": `${Math.max(0, offset)}px`,
    "margin-right": `${Math.max(0, -offset)}px`,
    "--search-center": `${x}px`,
  };
}

/** The bar's measured height and the room its ends leave for buttons the OS draws over it. */
export function barStyle(chrome: WeavieWindowChrome): JSX.CSSProperties {
  return {
    "--titlebar-h": chrome.barHeight === null ? undefined : `${chrome.barHeight}px`,
    "--titlebar-inset-start": `${chrome.inset.start}px`,
    "--titlebar-inset-end": `${chrome.inset.end}px`,
  };
}
