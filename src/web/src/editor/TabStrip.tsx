import {
  Activity,
  BookOpen,
  Bot,
  ChartLine,
  ChevronLeft,
  ChevronRight,
  Code,
  Eye,
  FileText,
  Globe,
  MessageSquare,
  Pin,
  Timer,
  X,
} from "lucide-solid";
import { createEffect, createMemo, createSignal, For, type JSX, Show } from "solid-js";
import { backgroundItem } from "../agent/agent-background-store";
import { cardName } from "../agent/agent-cards";
import { agentScript, scriptIdOf } from "../agent/agent-scripts-store";
import { cardForTabEntry } from "../agent/card-tab";
import { ContextMenu, type ContextMenuEntry, type ContextMenuState } from "../chrome/ContextMenu";
import { createHorizontalOverflow } from "../chrome/horizontal-overflow";
import { formatKey } from "../commands/keybindings";
import { captureCommandRunnerFor, dispatchCommand, findCommand } from "../commands/registry";
import { CommandIds } from "../commands/types";
import type { ClientSession } from "../messaging/host-connection";
import { isDirtyPath } from "./dirty-store";
import type { EditorController } from "./editor-controller";
import { basename } from "./fs-path";
import { agentPlan } from "./plan/plan-store";
import { canPreview } from "./preview/preview-registry";
import type { EditorSessionEntry } from "./session-types";
import { sourceTabIcon } from "./source/source-icons";
import { sourceDoc } from "./source/source-store";
import { captureTabCommands } from "./tab-command-bindings";
import { isFileTab, type TabKind } from "./tab-entry";
import { isPreviewMode } from "./view-mode-store";

// The structural fields the strip renders. Excludes view state and the dirty marker, so neither cursor moves nor
// typing rebuild the rows or re-reveal the active tab.
interface TabView {
  path: string;
  // "web" for an iframe web tab (globe icon + host label); a file tab otherwise.
  kind?: NonNullable<EditorSessionEntry["kind"]>;
  preview: boolean;
  pinned: boolean;
}

// A card tab's name before its transcript has loaded.
const cardKindNames = new Map<TabKind, string>([
  ["subagent", "Subagent"],
  ["aside", "Side conversation"],
  ["dashboard", "Dashboard"],
  ["block", "Chart"],
  ["walkthrough", "Walkthrough"],
]);

// A web tab shows its URL host; source/plan tabs show their document title; file tabs show their basename.
function tabLabel(view: TabView, session: ClientSession | null): string {
  if (view.kind === "review") return "Review Changes";
  if (view.kind === "web") {
    try {
      return new URL(view.path).host || view.path;
    } catch {
      return view.path;
    }
  }
  if (view.kind === "source") {
    return sourceDoc(session, view.path)?.title || basename(view.path);
  }
  if (view.kind === "plan") {
    return agentPlan(session, view.path)?.title || "Plan";
  }
  const kindName = cardKindNames.get(view.kind ?? "file");
  if (kindName !== undefined) {
    const entry = cardForTabEntry(session, view.kind!, view.path);
    return entry === undefined ? kindName : cardName(entry);
  }
  if (view.kind === "task") {
    const name = backgroundItem(session, view.path)?.name;
    return name === undefined ? "Task" : `Task · ${name}`;
  }
  if (view.kind === "script") {
    const name = agentScript(session, scriptIdOf(view.path))?.name;
    return name === undefined ? "Script" : `Script · ${name}`;
  }
  return basename(view.path);
}

/**
 * Editor tab strip: one row per open file. Mouse gestures drive the controller's tab actions directly; the
 * right-click menu dispatches editor-tab commands via ContextMenu for palette/Claude parity.
 */
export function TabStrip(props: {
  session: () => ClientSession | null;
  tabs: () => EditorSessionEntry[];
  activePath: () => string | null;
  controller: EditorController;
  // Persistent right-edge content (the pane-switch shortcut badge), placed past the scroll controls.
  trailing: JSX.Element;
}): JSX.Element {
  const actions = (path: string) => {
    const session = props.session();
    return session === null ? undefined : props.controller.tabs.capture(session, path);
  };
  const sameTabs = (a: TabView[], b: TabView[]): boolean =>
    a.length === b.length &&
    a.every((tab, i) => {
      const other = b[i];
      return (
        other !== undefined &&
        tab.path === other.path &&
        tab.kind === other.kind &&
        tab.preview === other.preview &&
        tab.pinned === other.pinned
      );
    });
  const views = createMemo<TabView[]>(
    () => {
      return props.tabs().map((tab) => ({
        path: tab.path,
        ...(tab.kind !== undefined ? { kind: tab.kind } : {}),
        preview: tab.preview === true,
        pinned: tab.pinned === true,
      }));
    },
    [],
    { equals: sameTabs },
  );
  const active = createMemo(() => props.activePath());
  // The active file's path when it's previewable (drives the Source/Preview toggle's visibility), else null.
  const activePreviewable = createMemo(() => {
    const path = props.activePath();
    const tab = props.tabs().find((tab) => tab.path === path);
    return tab !== undefined && isFileTab(tab) && canPreview(tab.path) ? tab.path : null;
  });
  const previewing = createMemo(() => {
    const path = activePreviewable();
    const session = props.session();
    return path !== null && session !== null && isPreviewMode(session, path);
  });
  // Tooltip: the verb + the live shortcut from the command catalog (never hardcoded).
  const toggleTitle = (): string => {
    const keys = findCommand(CommandIds.toggleEditorPreview)?.keys ?? [];
    const suffix = keys.length > 0 ? ` (${keys.map(formatKey).join(" / ")})` : "";
    return (previewing() ? "Show source" : "Show preview") + suffix;
  };

  // The scrollable tab track: chevron buttons drive it (the native scrollbar is hidden). `overflow` gates the
  // buttons' visibility and dims the one with nothing further to reveal.
  let track!: HTMLDivElement;
  const { overflow, track: trackOverflow } = createHorizontalOverflow();
  const nudge = (dir: -1 | 1): void => {
    track.scrollBy({ left: dir * track.clientWidth * 0.8, behavior: "smooth" });
  };
  // A changed tab set or active tab can push the active tab off-screen (e.g. Ctrl+Tab stepping to a hidden
  // tab); reveal it after the DOM settles.
  createEffect(() => {
    void views();
    void active();
    queueMicrotask(() =>
      track.querySelector<HTMLElement>(".editor-tab.active")?.scrollIntoView({
        block: "nearest",
        inline: "nearest",
      }),
    );
  });

  // Right-click menu targets the clicked tab via each command's `path` arg; keyboard/palette omit it to act
  // on the active tab.
  const [menu, setMenu] = createSignal<ContextMenuState | null>(null);
  const menuEntries = (view: TabView): ContextMenuEntry[] => {
    const args = { path: view.path };
    return [
      { commandId: CommandIds.closeTab, args, label: "Close" },
      { commandId: CommandIds.closeOtherTabs, args, label: "Close Others" },
      { commandId: CommandIds.closeTabsToLeft, args, label: "Close to the Left" },
      { commandId: CommandIds.closeTabsToRight, args, label: "Close to the Right" },
      { commandId: CommandIds.closeAllTabs, args, label: "Close All" },
      { kind: "separator" },
      { commandId: CommandIds.togglePinTab, args, label: view.pinned ? "Unpin" : "Pin" },
      // Copy fans out to the file's name / repo-relative / absolute path. File tabs only — overlay tabs don't
      // name a workspace path.
      ...(!isFileTab(view)
        ? []
        : [
            {
              kind: "submenu" as const,
              label: "Copy",
              entries: [
                { commandId: CommandIds.copyTabName, args, label: "Name" },
                {
                  commandId: CommandIds.copyTabRelativePath,
                  args,
                  label: "Path (Relative to Repo)",
                },
                { commandId: CommandIds.copyTabPath, args, label: "Path (Absolute)" },
              ],
            },
          ]),
    ];
  };
  const openMenu = (event: MouseEvent, view: TabView): void => {
    event.preventDefault();
    const session = props.session();
    if (session === null) return;
    setMenu({
      runCommand: captureCommandRunnerFor(
        session,
        captureTabCommands(props.controller, session, view.path),
      ),
      x: event.clientX,
      y: event.clientY,
      entries: menuEntries(view),
    });
  };

  return (
    <>
      <div class="editor-tabs pane-tabs">
        {/* Scroll-left: the dedicated left edge, shown only when the tabs overflow. */}
        <Show when={overflow().left || overflow().right}>
          <button
            type="button"
            class="editor-tab-scroll left"
            disabled={!overflow().left}
            title="Scroll tabs left"
            aria-label="Scroll tabs left"
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => nudge(-1)}
          >
            <ChevronLeft />
          </button>
        </Show>
        <div
          class="editor-tabs-track pane-tabs-track"
          ref={(element) => {
            track = element;
            trackOverflow(element);
          }}
        >
          <For each={views()}>
            {(view) => (
              <div
                class="editor-tab pane-tab"
                classList={{
                  active: active() === view.path,
                  preview: view.preview,
                  pinned: view.pinned,
                }}
                title={
                  view.kind === "plan" ||
                  view.kind === "task" ||
                  view.kind === "script" ||
                  cardKindNames.has(view.kind ?? "file")
                    ? tabLabel(view, props.session())
                    : view.path
                }
              >
                {/* data-middle-click claims the middle button (close) from the app's autoscroll. */}
                <button
                  type="button"
                  class="editor-tab-main pane-tab-main"
                  data-middle-click="close"
                  onClick={() => actions(view.path)?.activate()}
                  onDblClick={() => actions(view.path)?.promote()}
                  onMouseDown={(event) => {
                    if (event.button === 1) {
                      event.preventDefault();
                      actions(view.path)?.close();
                    }
                  }}
                  onContextMenu={(event) => openMenu(event, view)}
                >
                  <Show when={view.kind === "web"}>
                    <Globe class="editor-tab-icon" />
                  </Show>
                  <Show when={view.kind === "source"}>
                    {sourceTabIcon(props.session(), view.path)}
                  </Show>
                  <Show when={view.kind === "subagent"}>
                    <Bot class="editor-tab-icon" />
                  </Show>
                  <Show when={view.kind === "aside"}>
                    <MessageSquare class="editor-tab-icon" />
                  </Show>
                  <Show when={view.kind === "dashboard" || view.kind === "block"}>
                    <ChartLine class="editor-tab-icon" />
                  </Show>
                  <Show when={view.kind === "walkthrough"}>
                    <BookOpen class="editor-tab-icon" />
                  </Show>
                  <Show when={view.kind === "task"}>
                    <Activity class="editor-tab-icon" />
                  </Show>
                  <Show when={view.kind === "script"}>
                    <Timer class="editor-tab-icon" />
                  </Show>
                  <Show when={view.kind === "plan"}>
                    <FileText class="editor-tab-icon" />
                  </Show>
                  <span class="editor-tab-label pane-tab-label">
                    {tabLabel(view, props.session())}
                  </span>
                  {/* Unsaved changes, until autosave reaches disk; overlay tabs have no local working copy. */}
                  <Show when={isFileTab(view) && isDirtyPath(props.session(), view.path)}>
                    <span class="editor-tab-dirty" role="img" aria-label="Unsaved changes">
                      *
                    </span>
                  </Show>
                </button>
                <button
                  type="button"
                  class="editor-tab-close pane-tab-close ui-icon-button"
                  title={view.pinned ? "Unpin" : "Close"}
                  onClick={() => {
                    if (view.pinned) {
                      actions(view.path)?.togglePin();
                    } else {
                      actions(view.path)?.close();
                    }
                  }}
                >
                  {view.pinned ? <Pin /> : <X />}
                </button>
              </div>
            )}
          </For>
        </div>
        {/* Scroll-right: the dedicated right edge, mirroring scroll-left. */}
        <Show when={overflow().left || overflow().right}>
          <button
            type="button"
            class="editor-tab-scroll right"
            disabled={!overflow().right}
            title="Scroll tabs right"
            aria-label="Scroll tabs right"
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => nudge(1)}
          >
            <ChevronRight />
          </button>
        </Show>
        {/* Source/Preview toggle: shown only for previewable files. Routes through the command so button /
            keybinding / palette / Claude share one handler. */}
        <Show when={activePreviewable()}>
          <button
            type="button"
            class="editor-preview-toggle"
            title={toggleTitle()}
            aria-pressed={previewing()}
            onMouseDown={(event) => event.preventDefault()}
            onClick={() => dispatchCommand(CommandIds.toggleEditorPreview)}
          >
            {previewing() ? <Code /> : <Eye />}
          </button>
        </Show>
        {props.trailing}
      </div>
      <Show when={menu()}>{(m) => <ContextMenu menu={m()} onClose={() => setMenu(null)} />}</Show>
    </>
  );
}
