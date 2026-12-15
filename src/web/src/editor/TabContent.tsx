import {
  createEffect,
  createMemo,
  createResource,
  createSignal,
  ErrorBoundary,
  For,
  type JSX,
  lazy,
  Match,
  onCleanup,
  Show,
  Suspense,
  Switch,
} from "solid-js";
import type { BlocksTabViewState } from "../agent/AgentBlocksTab";
import type { WalkthroughViewState } from "../agent/walkthrough/walkthrough-view";
import type { ClientSession } from "../bridge";
import { setContext } from "../commands/context";
import type { EditorController } from "./editor-controller";
import MediaPane, { type EditorPanePresence } from "./media/MediaPane";
import { mediaRevision } from "./media/media-revision";
import { mediaTypeOf } from "./media/media-types";
import { canPreview } from "./preview/preview-registry";
import { activeTabFor, openTabsFor, tabOwnerFor } from "./session-store";
import { sourceDoc } from "./source/source-store";
import { tabKind } from "./tab-entry";
import { focusTabContent, type TabOwner } from "./tab-owner";
import { isPreviewMode } from "./view-mode-store";

const PlanView = lazy(() => import("./plan/PlanView"));
const AgentConversationTab = lazy(() => import("../agent/AgentConversationTab"));
const AgentBlocksTab = lazy(() => import("../agent/AgentBlocksTab"));
const AgentTaskTab = lazy(() => import("../agent/AgentTaskTab"));
const FindingActivity = lazy(() => import("../agent/FindingActivity"));
const AgentScriptTab = lazy(() => import("../agent/AgentScriptTab"));
const WalkthroughTab = lazy(() => import("../agent/walkthrough/WalkthroughTab"));
const PreviewPane = lazy(() => import("./preview/PreviewPane"));
const SourceView = lazy(() => import("./source/SourceView"));
const ReviewTab = lazy(() => import("./review/ReviewTab"));

/** Each tab mounts through the same lifecycle, including retained browsing contexts. */
function ActiveTabContent(props: {
  tab: TabOwner;
  controller: EditorController;
  active: () => boolean;
  pane: EditorPanePresence;
}): JSX.Element {
  const { tab, controller } = props;
  const kind = tabKind(tab.entry);
  const file = kind === "file";
  const media = file && mediaTypeOf(tab.entry.path) !== null;
  const [view, setView] = createSignal<HTMLElement>();
  // An overlay's saved view state: what it hands back on capture, and what a blocks tab sizes its rows from.
  const [viewState, setViewState] = createSignal<unknown>(tab.entry.viewState);
  const saveViewState = (state: unknown): void => {
    setViewState(state);
    controller.captureTab(tab);
  };
  const bind = (element: HTMLElement): (() => void) => {
    setView(element);
    return () => {
      if (view() === element) setView(undefined);
    };
  };
  const preview = () =>
    file &&
    !media &&
    canPreview(tab.entry.path) &&
    isPreviewMode(tab.session, tab.entry.path) &&
    !controller.reviewActive();
  const overlay = () => !file || media || preview();
  const [host] = createResource(() => controller.hostReady);
  let placed: (line: number | undefined) => void = () => {};
  createEffect(() => {
    const ready = host();
    if (
      !props.active() ||
      ready === undefined ||
      kind === "review" ||
      (overlay() && view() === undefined)
    )
      return;
    const presenter =
      file && !media
        ? controller.filePresenter(
            tab,
            () => (overlay() ? view() : undefined),
            (line) => placed(line),
          )
        : {
            text: false,
            capture: () => ({ state: viewState(), text: null }),
            restore: async () => ready.clear(),
            focus: () => {
              focusTabContent(view()!);
            },
            actions: () => undefined,
          };
    const unregister = tab.mount(presenter);
    setContext("diffActive", false);
    onCleanup(() => {
      controller.captureTab(tab);
      unregister();
    });
  });
  return (
    <div
      class="editor-tab-content"
      data-kind="editor"
      hidden={!props.active()}
      inert={!props.active()}
    >
      <Suspense>
        <Switch>
          <Match when={kind === "review"}>
            <Show when={host()}>
              {(ready) => <ReviewTab tab={tab} controller={controller} host={ready()} />}
            </Show>
          </Match>
          <Match when={kind === "web"}>
            <div
              class="editor-web"
              data-kind="editor"
              data-url={tab.entry.path}
              tabindex={0}
              ref={(element) => {
                onCleanup(bind(element));
              }}
            >
              <iframe
                class="editor-web-frame"
                src={tab.entry.path}
                title="Web preview"
                sandbox="allow-scripts allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox allow-downloads allow-modals allow-presentation"
              />
            </div>
          </Match>
          <Match when={kind === "source"}>
            <SourceView
              session={tab.session}
              target={() => tab.entry.path}
              doc={() => sourceDoc(tab.session, tab.entry.path)}
              bind={bind}
            />
          </Match>
          <Match when={kind === "subagent" || kind === "aside"}>
            <AgentConversationTab
              session={tab.session}
              kind={kind as "subagent" | "aside"}
              path={tab.entry.path}
              bind={bind}
            />
          </Match>
          <Match when={kind === "dashboard" || kind === "block"}>
            <AgentBlocksTab
              session={tab.session}
              kind={kind as "dashboard" | "block"}
              path={tab.entry.path}
              viewState={() => viewState() as BlocksTabViewState | null}
              setViewState={saveViewState}
              bind={bind}
            />
          </Match>
          <Match when={kind === "walkthrough" && host()}>
            {(ready) => (
              <WalkthroughTab
                session={tab.session}
                path={tab.entry.path}
                createScope={() => ready().createFileModelScope(tab.session)}
                viewState={() => viewState() as WalkthroughViewState | null}
                setViewState={saveViewState}
                bind={bind}
              />
            )}
          </Match>
          <Match when={kind === "task"}>
            <AgentTaskTab session={tab.session} path={tab.entry.path} bind={bind} />
          </Match>
          <Match when={kind === "findings"}>
            <FindingActivity session={tab.session} bind={bind} />
          </Match>
          <Match when={kind === "script"}>
            <AgentScriptTab
              session={tab.session}
              path={tab.entry.path}
              bind={bind}
              openFile={(path) => props.controller.openFile(tab.session, path, undefined)}
            />
          </Match>
          <Match when={kind === "plan"}>
            <PlanView session={tab.session} path={tab.entry.path} bind={bind} />
          </Match>
          <Match when={media}>
            <MediaPane
              session={tab.session}
              path={tab.entry.path}
              revision={mediaRevision(tab)}
              pane={props.pane}
              bind={bind}
            />
          </Match>
          <Match when={preview()}>
            <PreviewPane
              session={() => tab.session}
              path={() => tab.entry.path}
              content={controller.activeContent}
              document={controller.previewDocument(tab)}
              onPlaced={(handler) => {
                placed = handler;
              }}
              bind={bind}
            />
          </Match>
        </Switch>
      </Suspense>
    </div>
  );
}

/** Restored tabs stay dormant until selected; only browsing contexts need retention while hidden. */
export default function TabContent(props: {
  controller: EditorController;
  // The session on screen, whose active tab is the one shown.
  session: ClientSession | null;
  sessions: () => ClientSession[];
  pane: EditorPanePresence;
}): JSX.Element {
  const active = createMemo(() =>
    props.session === null ? undefined : activeTabFor(props.session),
  );
  createEffect(() => {
    if (active() === undefined) setContext("diffActive", false);
  });
  const mounted = createMemo<TabOwner[]>((previous) => {
    const live = new Set(
      props
        .sessions()
        .flatMap((session) =>
          openTabsFor(session).map((entry) => tabOwnerFor(session, entry.path)!),
        ),
    );
    const current = active();
    const next = previous.filter(
      (tab) => live.has(tab) && (tab === current || tabKind(tab.entry) === "web"),
    );
    if (current !== undefined && !next.includes(current)) next.push(current);
    return next;
  }, []);
  return (
    <For each={mounted()}>
      {(tab) => (
        <ErrorBoundary
          fallback={(error: unknown) => {
            const failure = error instanceof Error ? error : new Error(String(error));
            tab.failed(failure);
            return (
              <div class="editor-tab-error" role="alert" hidden={active() !== tab}>
                Could not open this tab: {failure.message}
              </div>
            );
          }}
        >
          <ActiveTabContent
            tab={tab}
            controller={props.controller}
            active={() => active() === tab}
            pane={props.pane}
          />
        </ErrorBoundary>
      )}
    </For>
  );
}
