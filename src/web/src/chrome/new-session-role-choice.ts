import type { RoleControls, RolePick, RoleProvider, RoleSuggestion, WorkflowRole } from "../bridge";
import type { AgentControlAxis } from "../messaging/protocol-types";
import { errorMessage, type WorkflowTarget } from "./new-session-workflow-choice";

/** The roles the shown workflow asks for, and the providers an agent filling one can be on: the session's first. */
export interface RolePair {
  target: WorkflowTarget;
  workflow: string;
  roles: readonly WorkflowRole[];
  providers: readonly RoleProvider[];
}

export interface RoleRow {
  role: string;
  /** The provider of the agent filling the role. */
  provider: string;
  /** The saved agent in one line, for a filled role the user hasn't changed; null otherwise. */
  summary: string | null;
  /** Its pickers are shown; a filled role starts with only its summary. */
  open: boolean;
  /** Why no other provider's agent can fill the role; null when one can. */
  immovable: string | null;
  /** The model a start saves for the role; null until one is picked or suggested. */
  model: string | null;
  /** The option values picked with the model, by the provider's ids; an option left on Default is absent. */
  options: Readonly<Record<string, string>>;
  /** The pickers as they stand; undefined while the agent is being asked for the models. */
  axes: readonly AgentControlAxis[] | undefined;
  /** The agent is being asked what the row's model offers, so its pickers aren't all there yet. */
  pending: boolean;
  problem: string | null;
  suggesting: boolean;
}

export interface RoleChoiceState {
  rows: readonly RoleRow[];
}

type ControlsRequest = (
  target: WorkflowTarget,
  providerId: string,
  model: string,
  signal: AbortSignal,
) => Promise<RoleControls>;

type SuggestionRequest = (
  pair: RolePair,
  role: string,
  signal: AbortSignal,
) => Promise<RoleSuggestion>;

const MODEL = "model";
/** The id of the picker that chooses a role's provider. */
export const AGENT = "agent";

/** Whether every role a start needs has a model and its pickers, so a start saves what is on screen. */
export const rolesReady = (state: RoleChoiceState): boolean =>
  state.rows.every((row) => row.model !== null && !row.pending);

// The agent's pickers with the row's own picks shown on them.
const shown = (
  base: readonly AgentControlAxis[],
  model: string | null,
  options: Readonly<Record<string, string>>,
): AgentControlAxis[] =>
  base.map((axis) => {
    const value = axis.category === MODEL ? (model ?? "") : (options[axis.id] ?? "");
    const picked = axis.options.find((option) => option.id === value);
    return value === axis.value || picked === undefined
      ? axis
      : { ...axis, value, valueLabel: picked.label };
  });

/**
 * Owns the shown workflow's roles: a filled one as its saved agent until the user opens it, and for the rest the
 * pickers (the agent, its model, then the effort and Fast Mode that model offers, as the agent reports them), one
 * model suggestion for each role with nothing saved, and the user's picks, which nothing automatic writes over. A
 * new pair starts over.
 */
export class NewSessionRoleChoice {
  private pair: RolePair | null = null;
  private key: string | null = null;
  private load = new AbortController();
  /** The agent's pickers by provider and chosen model ("" for none), asked once per pair. */
  private readonly controls = new Map<string, Promise<RoleControls>>();
  private readonly base = new Map<string, readonly AgentControlAxis[]>();
  private readonly suggestions = new Map<string, AbortController>();
  private readonly picked = new Set<string>();
  /** The roles a start saves: those that needed an agent, and those the user changed. */
  private readonly saved = new Set<string>();
  /** The roles whose provider's models couldn't be listed, which showing the same pair again asks for again. */
  private readonly unlisted = new Set<string>();
  private state: RoleChoiceState = { rows: [] };

  constructor(
    private readonly requestControls: ControlsRequest,
    private readonly requestSuggestion: SuggestionRequest,
    private readonly changed: (state: RoleChoiceState) => void,
  ) {}

  /** Shows the roles of `pair`; null for none. The same pair again only asks again for the models that failed to list. */
  show(pair: RolePair | null): void {
    const key =
      pair === null ? "" : JSON.stringify([pair.target, pair.workflow, pair.roles, pair.providers]);
    if (key === this.key) {
      for (const row of this.state.rows) {
        if (this.unlisted.has(row.role) && !row.pending) this.list(row.role, row.provider);
      }
      return;
    }

    this.cancel();
    this.key = key;
    this.pair = pair;
    this.load = new AbortController();
    this.controls.clear();
    this.base.clear();
    this.picked.clear();
    this.saved.clear();
    this.unlisted.clear();
    const rows = (pair?.roles ?? []).map((role): RoleRow => {
      const filled = role.problem === null ? role.agent : null;
      // A saved agent whose provider can't be chosen any more starts over on the session's.
      const provider = pair?.providers.find((candidate) => candidate.id === role.agent?.provider);
      return {
        role: role.role,
        provider: provider?.id ?? pair?.target.providerId ?? "",
        summary: filled?.summary ?? null,
        open: filled === null,
        immovable: role.immovable,
        model: filled?.model ?? null,
        options: { ...filled?.options },
        axes: undefined,
        pending: false,
        problem: role.problem,
        suggesting: false,
      };
    });
    this.publish({ rows });
    for (const row of rows.filter((candidate) => candidate.open)) {
      this.saved.add(row.role);
      this.list(row.role, row.provider);
    }
  }

  // Lists the models for a role that needs an agent, as the catalog described it. A saved agent that can't be used
  // is the user's to replace; only a role with nothing saved is suggested.
  private list(role: string, providerId: string): void {
    const described = this.pair?.roles.find((candidate) => candidate.role === role);
    this.update(role, { problem: described?.problem ?? null });
    this.offer(role, providerId, "").then((listed) => {
      if (listed && described?.problem === null && !this.picked.has(role)) this.suggest(role);
    });
  }

  /** Shows a filled role's pickers, as its saved agent stands. */
  open(role: string): void {
    const row = this.state.rows.find((candidate) => candidate.role === role);
    if (row === undefined || row.open || row.model === null) {
      return;
    }
    this.update(role, { open: true });
    void this.offer(role, row.provider, row.model);
  }

  /** The user chose `value` on a row's `axisId` picker; nothing automatic writes over it. */
  pick(role: string, axisId: string, value: string): void {
    const row = this.state.rows.find((candidate) => candidate.role === role);
    const axis = row?.axes?.find((candidate) => candidate.id === axisId);
    if (row === undefined || axis === undefined) {
      return;
    }
    this.saved.add(role);
    if (axisId === AGENT) {
      this.picked.add(role);
      this.dropSuggestion(role);
      this.base.set(role, []);
      this.update(role, {
        provider: value,
        model: null,
        options: {},
        summary: null,
        problem: null,
      });
      void this.offer(role, value, "");
      return;
    }
    if (axis.category === MODEL) {
      this.picked.add(role);
      this.dropSuggestion(role);
      this.setModel(role, value);
      return;
    }
    const { [axisId]: _, ...rest } = row.options;
    this.update(role, { options: value === "" ? rest : { ...rest, [axisId]: value } });
  }

  /** What a start saves, as shown now: each role that needed an agent or that the user changed; a suggestion still on its way is discarded. */
  capture(): Record<string, RolePick> {
    for (const role of [...this.suggestions.keys()]) {
      this.dropSuggestion(role);
      this.update(role, { suggesting: false });
    }
    return Object.fromEntries(
      this.state.rows.flatMap((row) =>
        row.model === null || !this.saved.has(row.role)
          ? []
          : [[row.role, { provider: row.provider, model: row.model, options: { ...row.options } }]],
      ),
    );
  }

  cancel(): void {
    this.load.abort();
    for (const role of [...this.suggestions.keys()]) this.dropSuggestion(role);
  }

  // Asked once per provider and model; a failed ask is forgotten, so picking the model again asks again.
  private ask(providerId: string, model: string): Promise<RoleControls> {
    const pair = this.pair;
    const key = JSON.stringify([providerId, model]);
    const cached = this.controls.get(key);
    if (cached !== undefined || pair === null) {
      return cached ?? Promise.resolve({ axes: [], error: null });
    }
    const asked: Promise<RoleControls> = this.requestControls(
      pair.target,
      providerId,
      model,
      this.load.signal,
    )
      .catch((error: unknown) => ({ axes: [], error: errorMessage(error) }))
      .then((result) => {
        if (result.error !== null && this.controls.get(key) === asked) this.controls.delete(key);
        return result;
      });
    this.controls.set(key, asked);
    return asked;
  }

  // The options belong to the model, so a new model starts with none and asks the agent what it offers.
  private setModel(role: string, model: string): void {
    const row = this.state.rows.find((candidate) => candidate.role === role);
    if (row === undefined) {
      return;
    }
    this.base.set(
      role,
      (this.base.get(role) ?? []).filter((axis) => axis.category === MODEL),
    );
    this.update(role, { model, options: {}, summary: null, problem: null });
    void this.offer(role, row.provider, model);
  }

  // Asks what `providerId` offers with `model` chosen ("" for its models alone) and shows it on the row, if the row
  // still wants it; a failure is the row's own, so its other pickers stay. Answers whether the row now shows them.
  private async offer(role: string, providerId: string, model: string): Promise<boolean> {
    this.update(role, { pending: true, suggesting: false });
    const load = this.load;
    const result = await this.ask(providerId, model);
    const row = this.state.rows.find((candidate) => candidate.role === role);
    if (this.load !== load || row?.provider !== providerId || (row.model ?? "") !== model) {
      return false;
    }
    const none = model === "" && result.axes.length === 0;
    if (none) this.unlisted.add(role);
    else this.unlisted.delete(role);
    this.base.set(role, result.axes.length > 0 ? result.axes : (this.base.get(role) ?? []));
    this.update(role, {
      pending: false,
      ...(result.error === null && !none
        ? {}
        : {
            problem: `Couldn't ${model === "" ? "list models" : "get the options"}: ${result.error ?? "none offered"}`,
          }),
    });
    return !none;
  }

  private suggest(role: string): void {
    const pair = this.pair;
    if (pair === null) {
      return;
    }
    const ask = new AbortController();
    this.suggestions.set(role, ask);
    this.update(role, { suggesting: true });
    this.requestSuggestion(pair, role, ask.signal).then(
      (result) => this.suggestionLanded(role, ask, result),
      (error: unknown) =>
        this.suggestionLanded(role, ask, {
          applies: false,
          model: null,
          error: errorMessage(error),
        }),
    );
  }

  private suggestionLanded(role: string, ask: AbortController, result: RoleSuggestion): void {
    if (this.suggestions.get(role) !== ask) {
      return;
    }

    this.suggestions.delete(role);
    const offered = this.base
      .get(role)
      ?.find((axis) => axis.category === MODEL)
      ?.options.some((option) => option.id === result.model);
    if (result.applies && result.model !== null && offered === true && !this.picked.has(role)) {
      this.setModel(role, result.model);
      return;
    }
    this.update(role, {
      suggesting: false,
      ...(result.error === null ? {} : { problem: `Model suggestion failed: ${result.error}` }),
    });
  }

  private dropSuggestion(role: string): void {
    this.suggestions.get(role)?.abort();
    this.suggestions.delete(role);
  }

  private update(role: string, change: Partial<RoleRow>): void {
    const base = this.base.get(role);
    this.publish({
      rows: this.state.rows.map((row) => {
        if (row.role !== role) {
          return row;
        }
        const next = { ...row, ...change };
        return {
          ...next,
          axes:
            base === undefined
              ? undefined
              : [...this.agentAxis(next.provider), ...shown(base, next.model, next.options)],
        };
      }),
    });
  }

  // The picker for the role's provider, when there is another to choose.
  private agentAxis(providerId: string): AgentControlAxis[] {
    const providers = this.pair?.providers ?? [];
    return providers.length < 2
      ? []
      : [
          {
            id: AGENT,
            label: "Agent",
            description: null,
            category: AGENT,
            kind: "select",
            value: providerId,
            valueLabel:
              providers.find((provider) => provider.id === providerId)?.name ?? providerId,
            options: providers.map((provider) => ({
              id: provider.id,
              label: provider.name,
              description: null,
              group: null,
            })),
          },
        ];
  }

  private publish(change: Partial<RoleChoiceState>): void {
    this.state = { ...this.state, ...change };
    this.changed(this.state);
  }
}
