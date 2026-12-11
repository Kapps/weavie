import { ChevronDown } from "lucide-solid";
import { createSignal, Index, type JSX, Show } from "solid-js";
import { AgentCard } from "../agent/AgentCard";
import { ControlBar } from "../chrome/ControlBar";
import { AGENT, type RoleChoiceState, type RoleRow } from "../chrome/new-session-role-choice";

/** The shown workflow's roles as the composer's Roles card reads and changes them. */
export interface NewSessionRolesView {
  state: () => RoleChoiceState;
  /** Whether a role can be moved to another provider, so its pickers start with Agent. */
  manyProviders: () => boolean;
  providerName: () => string;
  open: (role: string) => void;
  pick: (role: string, axisId: string, value: string) => void;
}

/**
 * The roles the shown workflow asks for, as a card like a BTW's: collapsed it shows only the roles a start saves (those
 * that need a model, and those changed), so a workflow whose roles are all set is one line; opened it shows every role.
 */
export function NewSessionRolesCard(props: { view: NewSessionRolesView }): JSX.Element {
  const [collapsed, setCollapsed] = createSignal(true);
  const rows = (): readonly RoleRow[] => props.view.state().rows;
  const needing = () => rows().filter((row) => row.saves);
  const shown = () => (collapsed() ? needing() : rows());
  return (
    <Show when={rows().length > 0}>
      <div class="session-composer-field">
        <AgentCard
          label="Roles"
          title={null}
          class="session-composer-roles-card"
          collapsed={collapsed()}
          headOnly={collapsed() && needing().length === 0}
          expandable={true}
          wrapLabel={false}
          meta={null}
          onToggle={() => setCollapsed(!collapsed())}
          toggleName={null}
          toggleHint=""
          actions={null}
          onOwn={() => {}}
          data={{}}
        >
          <section class="session-composer-roles" aria-label="Roles">
            <span class="session-composer-roles-note">
              Start saves changes for all your {props.view.providerName()} sessions.
            </span>
            <Index each={shown()}>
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
                        onClick={() => props.view.open(row().role)}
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
                      placeholders={props.view.manyProviders() ? ["Agent", "Model"] : ["Model"]}
                      disabled={false}
                      busy={row().pending}
                      locked={
                        row().immovable === null ? {} : { [AGENT]: row().immovable as string }
                      }
                      menuClass="session-composer-workflow-menu"
                      onPick={(axisId, value) => props.view.pick(row().role, axisId, value)}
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
        </AgentCard>
      </div>
    </Show>
  );
}
