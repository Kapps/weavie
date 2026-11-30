import { ChevronDown, ChevronUp } from "lucide-solid";
import { For, type JSX, lazy, Show } from "solid-js";
import { agentProviders } from "../chrome/agent-default";
import { hasTextSelection } from "../commands/context";
import { liveKeyHint } from "../commands/keys-live";
import { runCommandInSessionWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { AgentStatusLine } from "./AgentStatusLine";
import { AgentWorkingStatus } from "./AgentWorkingStatus";
import type { AgentPaneModel } from "./pane-store";
import { WorkflowRunStatus } from "./WorkflowRunStatus";

const AgentPaneBody = lazy(() =>
  import("./AgentPaneBody").then((module) => ({ default: module.AgentPaneBody })),
);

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
    if (surface instanceof HTMLElement) {
      surface
        .querySelector<HTMLTextAreaElement>("[data-agent-composer] textarea")
        ?.focus({ preventScroll: true });
    }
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
      target instanceof Element &&
      target.closest(
        "textarea, input, select, .ui-draft, [contenteditable]:not([contenteditable='false'])",
      ) !== null
    ) {
      return;
    }
    if (hasTextSelection()) {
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
          <AgentWorkingStatus
            compact
            interruptHint={false}
            pendingKind={props.model.pendingRequestKind()}
            turnActive={props.model.turnActive()}
            turnStartedAt={props.model.turnStartedAt()}
          />
          <AgentStatusLine compact session={props.model.session} />
        </Show>
        <Show when={props.model.findingNavigation.rows().length > 0}>
          <div class="ui-button-group">
            <For
              each={[
                {
                  command: CommandIds.previousAgentFinding,
                  label: "Previous Finding",
                  icon: ChevronUp,
                },
                { command: CommandIds.nextAgentFinding, label: "Next Finding", icon: ChevronDown },
              ]}
            >
              {(item) => (
                <button
                  type="button"
                  class="ui-icon-button"
                  title={item.label + liveKeyHint(item.command)}
                  aria-label={item.label}
                  onClick={() =>
                    void runCommandInSessionWithFeedback(props.model.session, item.command)
                  }
                >
                  <item.icon aria-hidden="true" />
                </button>
              )}
            </For>
          </div>
        </Show>
        <WorkflowRunStatus session={props.model.session} />
        {props.headEnd}
      </div>
      <AgentPaneBody
        compact={props.compact}
        inputProtocol={props.inputProtocol}
        model={props.model}
        providerName={providerName()}
      />
      <Show when={!props.compact}>
        <AgentStatusLine compact={false} session={props.model.session} />
      </Show>
    </div>
  );
}
