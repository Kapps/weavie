import { type JSX, lazy, Show } from "solid-js";
import { agentProviders } from "../chrome/agent-default";
import { hasTextSelection } from "../commands/context";
import { AgentImagePresentation, viewableImage } from "./AgentImage";
import { AgentStatusLine } from "./AgentStatusLine";
import { FindingEntry } from "./FindingPeek";
import type { AgentPaneModel } from "./pane-store";
import { WorkflowRunStatus } from "./WorkflowRunStatus";

const AgentPaneBody = lazy(() =>
  import("./AgentPaneBody").then((module) => ({ default: module.AgentPaneBody })),
);

/** Focuses the agent composer inside `root` without scrolling the conversation. */
export const focusAgentComposer = (root: ParentNode | null): void =>
  root
    ?.querySelector<HTMLTextAreaElement>("[data-agent-composer] textarea")
    ?.focus({ preventScroll: true });

export function AgentPane(props: {
  inputProtocol: number;
  compact: boolean;
  model: AgentPaneModel;
  providerId: string | null;
  active: boolean;
  headEnd: JSX.Element;
  onFocus: () => void;
  backendId: string;
}): JSX.Element {
  const providerName = (): string =>
    agentProviders(props.backendId).find((provider) => provider.id === props.providerId)?.name ??
    props.providerId ??
    "Agent";

  const focusPromptIn = (surface: EventTarget | null): void => {
    props.onFocus();
    if (surface instanceof HTMLElement) focusAgentComposer(surface);
  };

  // WebKit reports a tap's click as pointerType "mouse" (bug 282988); only its pointerdown names the device.
  let pressedWithMouse = false;

  const focusPrompt = (event: MouseEvent): void => {
    if (!pressedWithMouse || event.button !== 0 || event.detail === 0) {
      return;
    }
    // A portaled panel's clicks arrive here from outside the surface; the path survives a click removing its target.
    if (!event.composedPath().includes(event.currentTarget as EventTarget)) {
      return;
    }

    const target = event.target;
    if (
      !(target instanceof Element) ||
      target.closest(
        // A findings card keeps a press: it takes the keys that step and play it.
        "textarea, input, select, .ui-draft, [contenteditable]:not([contenteditable='false']), [data-agent-finding-card], [data-finding], .finding-entry",
      ) !== null
    ) {
      return;
    }
    if (hasTextSelection()) {
      return;
    }
    // A prompt opened by this very press (naming a role) already holds the keys.
    if (document.activeElement?.closest("[data-agent-keeps-focus]") != null) {
      return;
    }
    // A mouse click can leave focus on the scroller even when it activates a control inside it.
    const owner = target.closest<HTMLElement>("a, button, label, summary, [tabindex]");
    if (owner?.matches(".agent-transcript-scroller") && owner.scrollHeight > owner.clientHeight) {
      owner.focus({ preventScroll: true });
      return;
    }
    focusPromptIn(event.currentTarget);
  };

  const focusPromptFromDisabled = (event: PointerEvent): void => {
    if (
      event.pointerType === "mouse" &&
      event.button === 0 &&
      event.target instanceof Element &&
      event.target.closest(":disabled") !== null &&
      !hasTextSelection()
    ) {
      focusPromptIn(event.currentTarget);
    }
  };

  return (
    // biome-ignore lint/a11y/noStaticElementInteractions: Surface clicks are a pointer convenience; the textarea remains keyboard-focusable.
    // biome-ignore lint/a11y/useKeyWithClickEvents: Keyboard activation already keeps the activated control focused.
    <div
      class="agent-surface"
      classList={{ active: props.active }}
      data-kind="terminal:claude"
      data-agent-provider={props.providerId ?? "unknown"}
      data-surface="structured-agent"
      on:pointerdown={(event) => {
        pressedWithMouse = event.pointerType === "mouse";
      }}
      onClick={focusPrompt}
      onPointerUp={focusPromptFromDisabled}
    >
      <div class="pane-head" role="toolbar">
        <span class="pane-label">{providerName()}</span>
        <Show when={props.compact}>
          <AgentStatusLine compact session={props.model.session} />
        </Show>
        <WorkflowRunStatus session={props.model.session} interactive={true} />
        <FindingEntry model={props.model} />
        {props.headEnd}
      </div>
      <AgentImagePresentation.Provider
        value={(image, link) => viewableImage(props.model.session, image, link)}
      >
        <AgentPaneBody
          compact={props.compact}
          inputProtocol={props.inputProtocol}
          model={props.model}
          providerName={providerName()}
        />
      </AgentImagePresentation.Provider>
      <Show when={!props.compact}>
        <AgentStatusLine compact={false} session={props.model.session} />
      </Show>
    </div>
  );
}
