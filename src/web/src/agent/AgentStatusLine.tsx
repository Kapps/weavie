import { ChevronDown, Map as MapIcon, Zap } from "lucide-solid";
import {
  createEffect,
  createSignal,
  For,
  type JSX,
  Match,
  onCleanup,
  Show,
  Switch,
} from "solid-js";
import type { ClientSession } from "../bridge";
import { ChangeMark } from "../chrome/ChangeMark";
import { ContextMenu, type ContextMenuState } from "../chrome/ContextMenu";
import { gitStatusOf } from "../chrome/git-status-store";
import { scrollWheelHorizontally } from "../chrome/horizontal-overflow";
import { currentPullRequestStatus, type PullRequest } from "../chrome/pull-request-store";
import { reviewBranchOf, reviewPullRequestTitle } from "../chrome/review-branch-title";
import { setContext } from "../commands/context";
import { keyHint } from "../commands/key-hint";
import { captureCommandRunnerFor, onCommandsChanged } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { prCommentsFor } from "../editor/pr-comments/pr-comments-store";
import { AgentControlPicker } from "./AgentControlPicker";
import { closeRoleNamePrompt, roleNamePromptSession } from "./AgentRoleMenu";
import { AgentUsageIndicator } from "./AgentUsageIndicator";
import { agentControlCommand } from "./agent-control-commands";
import {
  agentControlState,
  closeControlPicker,
  openControlAxis,
  toggleControlPicker,
} from "./agent-controls-store";
import { changedAxes, changedGlyph, controlSummary, modelAxis, ROLE_MENU } from "./agent-roles";
import { agentUsage } from "./agent-usage-store";
import { usageRevision } from "./model-usage";

// The dim strip under the composer: provider-owned ACP controls, Git diff totals, and PR status.
export function AgentStatusLine(props: {
  compact: boolean;
  session: ClientSession | null;
}): JSX.Element {
  const state = (): ReturnType<typeof agentControlState> => agentControlState(props.session);
  const [commandsVersion, setCommandsVersion] = createSignal(0);
  onCleanup(onCommandsChanged(() => setCommandsVersion((version) => version + 1)));
  const prStatus = () => currentPullRequestStatus(props.session);
  const pullRequest = () => prStatus()?.pullRequest ?? null;
  const prError = (): string | null => prStatus()?.error ?? null;
  const reviewTitle = (pr: PullRequest): string => {
    const refreshError = prError() === null ? "" : ` — last refresh failed: ${prError()}`;
    const commentError = comments()?.error;
    const commentNote =
      commentError == null ? "" : ` — review comments failed to load: ${commentError}`;
    return `${reviewPullRequestTitle(pr)}${refreshError}${commentNote}`;
  };
  const comments = () => prCommentsFor(props.session);
  const pullRequestLabel = (pr: PullRequest): string => {
    const threads = comments()?.set?.threads.length ?? 0;
    const state = pr.state === "open" ? "" : ` · ${pr.state === "merged" ? "Merged" : "Closed"}`;
    return `#${pr.number}${state}${threads === 0 ? "" : ` · ${threads} ${threads === 1 ? "thread" : "threads"}`}`;
  };
  const diffAdded = (): number | null => gitStatusOf(props.session)?.added ?? null;
  const diffRemoved = (): number | null => gitStatusOf(props.session)?.removed ?? null;
  const hasDiff = (): boolean => {
    const added = diffAdded();
    const removed = diffRemoved();
    return added !== null && removed !== null && (added > 0 || removed > 0);
  };
  const diffError = (): string | null => gitStatusOf(props.session)?.error ?? null;
  const diffTitle = (): string =>
    `${diffAdded()} lines added, ${diffRemoved()} removed since HEAD — review a diff`;
  // Clicking the totals offers the session's diffs; each opens on the session overview.
  const [diffMenu, setDiffMenu] = createSignal<ContextMenuState | null>(null);
  const openDiffMenu = (anchor: HTMLElement): void => {
    const session = props.session;
    if (session === null) return;
    const rect = anchor.getBoundingClientRect();
    setDiffMenu({
      x: rect.left,
      y: rect.top,
      header: "Review a diff",
      entries: [
        { commandId: CommandIds.reviewOverview, label: "Current review" },
        { commandId: CommandIds.diffAgainstHead, label: "Uncommitted" },
        { commandId: CommandIds.diffAgainstParent, label: "Last commit" },
        { commandId: CommandIds.diffAgainstBranchBase, label: "Branch" },
      ],
      runCommand: captureCommandRunnerFor(session, new Map()),
    });
  };
  const axisTitle = (axis: ReturnType<typeof state>["axes"][number]): string => {
    commandsVersion();
    const description = axis.description === null ? "" : ` — ${axis.description}`;
    const command = agentControlCommand(axis, state().roles);
    const hint = command === null ? "" : keyHint(command);
    return `${axis.label}: ${axis.valueLabel}${hint}${description}`;
  };
  type Axis = ReturnType<typeof state>["axes"][number];
  const glyphOn = (axis: Axis): boolean =>
    changedGlyph(axis, state().roles) === "plan" ||
    (changedGlyph(axis, state().roles) === "fast" && state().roles.on.includes(axis.id));
  const roleLabel = (): string => {
    const { role, edited } = state().roles;
    const model = modelAxis(state().axes)?.valueLabel ?? "Agent";
    return `Model ${model}${role === null ? "" : `, role ${role}`}${edited ? ", changed" : ""}`;
  };
  const roleTitle = (): string => {
    commandsVersion();
    return `Model and role${keyHint(CommandIds.selectRole)} — ${controlSummary(state().axes)}`;
  };
  // Switching sessions abandons an open picker so it can't apply to the wrong session.
  createEffect(() => {
    props.session;
    closeControlPicker();
    closeRoleNamePrompt();
  });
  // Single owner of the composer's Enter/Escape gate: true whenever any control picker is open.
  createEffect(() =>
    setContext(
      "agentControlPickerOpen",
      openControlAxis() !== null || roleNamePromptSession() === props.session,
    ),
  );
  onCleanup(() => setContext("agentControlPickerOpen", false));

  return (
    <Show
      when={
        usageRevision(props.session) != null ||
        agentUsage(props.session)?.contextWindow != null ||
        state().axes.length > 0 ||
        hasDiff() ||
        diffError() !== null ||
        pullRequest() !== null ||
        prError() !== null
      }
    >
      <div class="agent-status-line" classList={{ "agent-status-line-compact": props.compact }}>
        <AgentUsageIndicator session={props.session} />
        <div
          class="agent-status-scroll"
          onFocusIn={(event) => {
            if (event.target instanceof HTMLElement) {
              event.target.scrollIntoView({ block: "nearest", inline: "nearest" });
            }
          }}
          onWheel={scrollWheelHorizontally}
        >
          <Show when={hasDiff()}>
            <button
              type="button"
              class="agent-status-segment agent-status-diff"
              aria-label={diffTitle()}
              title={diffTitle()}
              aria-haspopup="menu"
              aria-expanded={diffMenu() !== null}
              onClick={(event) => openDiffMenu(event.currentTarget)}
            >
              <span class="agent-status-diff-added">+{diffAdded()}</span>
              <span aria-hidden="true">/</span>
              <span class="agent-status-diff-removed">-{diffRemoved()}</span>
              <span class="ui-icon ui-icon-sm agent-status-diff-more" aria-hidden="true">
                <ChevronDown />
              </span>
            </button>
          </Show>
          <Show when={diffError()}>
            {(error) => (
              <span
                class="agent-status-segment agent-status-unavailable"
                title={`Git could not calculate the diff against HEAD: ${error()}`}
              >
                Δ ?
              </span>
            )}
          </Show>
          <Show when={state().axes.length > 0}>
            <button
              type="button"
              class="agent-status-segment agent-status-axis agent-status-role"
              title={roleTitle()}
              aria-label={roleLabel()}
              aria-haspopup="listbox"
              aria-expanded={openControlAxis() === ROLE_MENU}
              onClick={() => toggleControlPicker(ROLE_MENU)}
            >
              <span class="agent-status-value">
                {modelAxis(state().axes)?.valueLabel ?? "Agent"}
                <Show
                  when={state().roles.role}
                  fallback={
                    <Show when={state().roles.edited}>
                      <ChangeMark />
                    </Show>
                  }
                >
                  {(role) => (
                    <>
                      {" ("}
                      {role()}
                      <Show when={state().roles.edited}>
                        <ChangeMark />
                      </Show>
                      {")"}
                    </>
                  )}
                </Show>
              </span>
            </button>
          </Show>
          <For each={changedAxes(state()).filter((axis) => axis !== modelAxis(state().axes))}>
            {(axis) => (
              <button
                type="button"
                class="agent-status-segment agent-status-axis"
                classList={{ "agent-status-on": glyphOn(axis) }}
                title={axisTitle(axis)}
                aria-label={`${axis.label} ${axis.valueLabel}`}
                onClick={() => toggleControlPicker(axis.id)}
              >
                <Switch fallback={<span class="agent-status-value">{axis.valueLabel}</span>}>
                  <Match when={changedGlyph(axis, state().roles) === "fast"}>
                    <span class="ui-icon ui-icon-sm">
                      <Zap
                        class="agent-status-glyph"
                        fill={glyphOn(axis) ? "currentColor" : "none"}
                      />
                    </span>
                  </Match>
                  <Match when={changedGlyph(axis, state().roles) === "plan"}>
                    <span class="ui-icon ui-icon-sm">
                      <MapIcon class="agent-status-glyph" fill="currentColor" />
                    </span>
                  </Match>
                </Switch>
              </button>
            )}
          </For>
          <Show when={pullRequest()}>
            {(pr) => (
              <button
                type="button"
                class="agent-status-segment agent-status-pr"
                classList={{ "agent-status-warn": comments()?.error != null }}
                title={reviewTitle(pr())}
                onClick={() => reviewBranchOf(props.session)}
              >
                {pullRequestLabel(pr())}
              </button>
            )}
          </Show>
          <Show when={pullRequest() === null ? prError() : null}>
            {(error) => (
              <span
                class="agent-status-segment agent-status-unavailable"
                title={`Pull request detection unavailable: ${error()}`}
              >
                PR ?
              </span>
            )}
          </Show>
        </div>
        <AgentControlPicker session={props.session} />
      </div>
      <Show when={diffMenu()}>
        {(menu) => <ContextMenu menu={menu()} onClose={() => setDiffMenu(null)} />}
      </Show>
    </Show>
  );
}
