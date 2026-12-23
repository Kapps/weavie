import { ChevronLeft, ChevronRight } from "lucide-solid";
import { createResource, createSignal, For, type JSX, Show } from "solid-js";
import {
  type AcpRegistryAgent,
  AcpRegistryList,
  acpRegistryFeature,
  installAcpAgent,
} from "../chrome/AcpRegistryList";
import {
  agentProviders,
  defaultAgentProvider,
  refreshAgentProviders,
  setDefaultAgentProvider,
} from "../chrome/agent-default";
import type { SetupRun } from "./steps";

// Registry agents offered even before they're installed; everything shown about them comes from the live registry.
const SUGGESTED_AGENTS = ["claude-acp", "codex-acp"];

const ACP_TOOLTIP = "Made by a third party and maintained outside Weavie.";
// How every ACP agent differs from Claude Code's terminal.
const ACP_SURFACE = "Uses Weavie's own interface instead of a terminal";

function AcpTag(): JSX.Element {
  return (
    <span class="ui-badge gs-tag" title={ACP_TOOLTIP}>
      ACP
    </span>
  );
}

export function AgentStep(props: { run: SetupRun }): JSX.Element {
  const [browsing, setBrowsing] = createSignal(false);
  const [installing, setInstalling] = createSignal<string | null>(null);
  const [registry] = createResource(() =>
    acpRegistryFeature(props.run.machine).request<AcpRegistryAgent[]>("list", {}),
  );
  const installed = () => new Set(agentProviders(props.run.machine).map((provider) => provider.id));
  // An unreachable registry is reported below; reading a failed resource would throw mid-render.
  const suggested = () =>
    (registry.error ? [] : (registry() ?? [])).filter(
      (agent) => SUGGESTED_AGENTS.includes(agent.id) && !installed().has(agent.id),
    );
  const use = (id: string) =>
    props.run.attempt(() => {
      props.run.agentChoice += 1;
      return setDefaultAgentProvider(props.run.machine, id);
    });
  // A slow install only becomes the default if no other agent was chosen while it ran, even from a later view.
  const installAndUse = (agent: AcpRegistryAgent, distribution: string) =>
    props.run.attempt(async () => {
      const choice = ++props.run.agentChoice;
      setInstalling(agent.id);
      try {
        await installAcpAgent(props.run.machine, agent.id, distribution);
      } finally {
        setInstalling(null);
      }
      if (props.run.agentChoice === choice) {
        await setDefaultAgentProvider(props.run.machine, agent.id);
      }
    });

  return (
    <Show
      when={!browsing()}
      fallback={
        <>
          <button type="button" class="gs-link" onClick={() => setBrowsing(false)}>
            <span class="ui-icon ui-icon-sm" aria-hidden="true">
              <ChevronLeft />
            </span>
            Back to your agents
          </button>
          <div class="gs-registry">
            <AcpRegistryList backendId={props.run.machine} removable={false} />
          </div>
        </>
      }
    >
      <fieldset class="gs-choices" aria-label="Agent">
        <For each={agentProviders(props.run.machine)}>
          {(provider) => (
            <button
              type="button"
              class="gs-choice ui-row ui-row-stack"
              aria-pressed={defaultAgentProvider(props.run.machine) === provider.id}
              disabled={!provider.available || installing() !== null}
              onClick={() => use(provider.id)}
            >
              <span class="ui-icon" aria-hidden="true">
                <span class="gs-radio" />
              </span>
              <span class="gs-text">
                <strong>
                  {provider.name}
                  <Show when={provider.surface === "structured"}>
                    <AcpTag />
                  </Show>
                </strong>
                <small>
                  {provider.unavailableReason ??
                    (provider.surface === "terminal"
                      ? "Runs in a terminal inside Weavie"
                      : ACP_SURFACE)}
                </small>
                <Show when={provider.warning}>
                  {(warning) => <small class="gs-warning">{warning()}</small>}
                </Show>
              </span>
            </button>
          )}
        </For>
        <For each={suggested()}>
          {(agent) => (
            <button
              type="button"
              class="gs-choice ui-row ui-row-stack"
              aria-pressed={false}
              disabled={installing() !== null || agent.distributions[0] === undefined}
              onClick={() => installAndUse(agent, agent.distributions[0]!)}
            >
              <span class="ui-icon" aria-hidden="true">
                <span class="gs-radio" />
              </span>
              <span class="gs-text">
                <strong>
                  {agent.name}
                  <AcpTag />
                </strong>
                <small>{ACP_SURFACE}</small>
                <small class="gs-note">
                  {installing() === agent.id
                    ? "Installing… The first download can take a minute."
                    : agent.distributions[0] === undefined
                      ? "Not available to install right now."
                      : "Not installed yet. Choosing it installs it."}
                </small>
              </span>
            </button>
          )}
        </For>
      </fieldset>
      <Show when={registry.error}>
        {(error) => <small class="gs-warning">Couldn't load more agents: {String(error())}</small>}
      </Show>
      <div class="gs-links">
        <button type="button" class="gs-link" onClick={() => setBrowsing(true)}>
          Browse more agents
          <span class="ui-icon ui-icon-sm" aria-hidden="true">
            <ChevronRight />
          </span>
        </button>
        <Show
          when={agentProviders(props.run.machine).some((provider) => provider.warning !== null)}
        >
          <button
            type="button"
            class="gs-link"
            onClick={() => props.run.attempt(() => refreshAgentProviders(props.run.machine))}
          >
            Installed it? Check again
          </button>
        </Show>
      </div>
    </Show>
  );
}
