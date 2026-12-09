import { ChevronDown, RefreshCw } from "lucide-solid";
import {
  createEffect,
  createMemo,
  createSignal,
  Index,
  type JSX,
  onCleanup,
  onMount,
  Show,
} from "solid-js";
import {
  backendPhase,
  hostConnection,
  type LaunchOrigin,
  type RolePick,
  requestRoleControls,
  requestRoleSuggestion,
  requestWorkflowCatalog,
  requestWorkflowSuggestion,
} from "../bridge";
import { agentProviders } from "../chrome/agent-default";
import { ControlBar } from "../chrome/ControlBar";
import {
  AGENT,
  NewSessionRoleChoice,
  type RoleChoiceState,
  rolesReady,
} from "../chrome/new-session-role-choice";
import {
  canRefreshWorkflow,
  NewSessionWorkflowChoice,
  type WorkflowChoiceState,
  type WorkflowTarget,
} from "../chrome/new-session-workflow-choice";
import { keyHint } from "../commands/key-hint";
import { registerCommand, runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { NewSessionPicker } from "./NewSessionPicker";

/** What a start runs: the workflow (null for none) and what to save for each role it still needs. */
export interface NewSessionWorkflowStart {
  workflow: string | null;
  roles: Record<string, RolePick>;
}

export interface NewSessionWorkflowActions {
  /** Settles on the workflow and role models to start with; null when the suggestion failed or a role needs a model. */
  resolve: () => Promise<NewSessionWorkflowStart | null>;
  flush: () => void;
  reset: () => void;
}

const NONE = "";
const NONE_HINT = "Tell your agent how you like to work and ask it to create a workflow around it.";

/**
 * The workflow a new session starts in, suggested from the changing prompt and the user's to change, and under it the
 * roles it asks for: a filled one as its saved agent, opened to change it, and the rest with the agent, model, effort,
 * and Fast Mode pickers.
 */
export function NewSessionWorkflowField(props: {
  active: boolean;
  backendId: string;
  origin: LaunchOrigin;
  providerId: string;
  prompt: string;
  /** Whether a start would run what the field shows: its catalog is read and every role has a model. */
  onReady: (ready: boolean) => void;
  register: (actions: NewSessionWorkflowActions) => void;
}): JSX.Element {
  const [state, setState] = createSignal<WorkflowChoiceState>({
    options: [],
    providers: [],
    workflow: null,
    problem: null,
    status: "loading",
  });
  const [roles, setRoles] = createSignal<RoleChoiceState>({ rows: [], error: null });
  let target: WorkflowTarget | null = null;
  const choice = new NewSessionWorkflowChoice(
    (to, signal) => requestWorkflowCatalog(to.backendId, to.origin, to.providerId, signal),
    (to, prompt, userInitiated, signal) =>
      requestWorkflowSuggestion(
        to.backendId,
        to.origin,
        to.providerId,
        prompt,
        userInitiated,
        signal,
      ),
    setState,
  );
  const roleChoice = new NewSessionRoleChoice(
    (to, providerId, model, signal) => requestRoleControls(to.backendId, providerId, model, signal),
    (pair, role, signal) =>
      requestRoleSuggestion(
        pair.target.backendId,
        pair.target.origin,
        pair.target.providerId,
        pair.workflow,
        role,
        signal,
      ),
    setRoles,
  );
  props.register({
    resolve: async () => {
      const settled = await choice.resolve();
      return settled === null || !rolesReady(roles())
        ? null
        : { workflow: settled.workflow, roles: roleChoice.capture() };
    },
    flush: () => choice.flush(),
    reset: () => choice.reset(),
  });

  const online = createMemo(() => backendPhase(props.backendId) === "online");
  // Opening Sessions re-reads the catalog, so a workflow written since the last visit is offered.
  createEffect(() => {
    target =
      props.active && online()
        ? { backendId: props.backendId, origin: props.origin, providerId: props.providerId }
        : null;
    choice.retarget(target);
    const connection = target === null ? undefined : hostConnection(target.backendId);
    if (connection) {
      onCleanup(
        connection.host
          .feature("sessionCreation")
          .on("workflowCatalogChanged", () => choice.retarget(target)),
      );
    }
  });
  createEffect(() => choice.draft(props.prompt.trim()));
  createEffect(() => {
    const shown = state().options.find((option) => option.id === state().workflow);
    roleChoice.show(
      shown === undefined || target === null
        ? null
        : { target, workflow: shown.id, roles: shown.roles, providers: state().providers },
    );
  });
  createEffect(() => props.onReady(state().status !== "loading" && rolesReady(roles())));
  onCleanup(() => {
    choice.cancel();
    roleChoice.cancel();
  });

  const canRefresh = (): boolean =>
    props.active && canRefreshWorkflow(state(), props.prompt, online());
  onMount(() =>
    onCleanup(
      registerCommand(CommandIds.resuggestWorkflow, () => {
        if (!canRefresh()) return false;
        choice.refresh();
        return true;
      }),
    ),
  );

  const providerName = (): string =>
    agentProviders(props.backendId).find((provider) => provider.id === props.providerId)?.name ??
    props.providerId;
  const startable = () => state().options.filter((option) => option.error === null);
  const broken = () => state().options.filter((option) => option.error !== null);

  return (
    <>
      <NewSessionPicker
        label="Workflow"
        value={state().workflow ?? "No workflow"}
        selected={state().workflow ?? NONE}
        options={[
          { id: NONE, label: "No workflow", description: NONE_HINT, group: null },
          ...startable().map((option) => ({
            id: option.id,
            label: option.id,
            description: option.description,
            group: null,
          })),
          ...broken().map((option) => ({
            id: option.id,
            label: option.id,
            description: option.error,
            group: "Unavailable",
            unavailable: true,
          })),
        ]}
        busy={state().status === "suggesting" ? "Suggesting…" : null}
        disabled={state().status === "loading"}
        problem={state().problem}
        open={props.active}
        onFocus={() => choice.claim()}
        onBlur={() => choice.release()}
        onPick={(id) => choice.pick(id === NONE ? null : id)}
        action={
          <button
            type="button"
            class="session-composer-resuggest ui-icon-button"
            aria-label="Suggest a workflow again"
            title={`Suggest Workflow Again${keyHint(CommandIds.resuggestWorkflow)}`}
            disabled={!canRefresh()}
            onClick={() => void runCommandWithFeedback(CommandIds.resuggestWorkflow)}
          >
            <RefreshCw aria-hidden="true" />
          </button>
        }
      />
      <Show when={roles().rows.length > 0}>
        <section class="session-composer-roles" aria-labelledby="new-session-roles-label">
          <span id="new-session-roles-label" class="ui-section-label">
            Roles for {state().workflow}
          </span>
          <span class="session-composer-roles-note">
            Start saves changes for all your {providerName()} sessions.
          </span>
          <Show when={roles().error}>{(problem) => <small role="alert">{problem()}</small>}</Show>
          <Index each={roles().error === null ? roles().rows : []}>
            {(row) => (
              <div class="session-composer-role">
                <span>{row().role}</span>
                <Show
                  when={row().open}
                  fallback={
                    <button
                      type="button"
                      class="session-composer-workflow-toggle ui-field"
                      aria-label={`${row().role} role ${row().summary}`}
                      aria-expanded="false"
                      title="Change"
                      onClick={() => roleChoice.open(row().role)}
                    >
                      <span class="session-composer-workflow-value">{row().summary}</span>
                      <span class="ui-icon" aria-hidden="true">
                        <ChevronDown />
                      </span>
                    </button>
                  }
                >
                  <ControlBar
                    label={`${row().role} role`}
                    axes={row().axes}
                    placeholders={state().providers.length > 1 ? ["Agent", "Model"] : ["Model"]}
                    disabled={false}
                    busy={row().pending}
                    locked={row().immovable === null ? {} : { [AGENT]: row().immovable as string }}
                    menuClass="session-composer-workflow-menu"
                    onPick={(axisId, value) => roleChoice.pick(row().role, axisId, value)}
                  />
                </Show>
                <Show when={row().suggesting}>
                  <span class="ui-row-desc">Suggesting…</span>
                </Show>
                <Show when={row().problem}>
                  {(problem) => <small role="alert">{problem()}</small>}
                </Show>
              </div>
            )}
          </Index>
        </section>
      </Show>
    </>
  );
}
