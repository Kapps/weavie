import type {
  LaunchOrigin,
  RoleProvider,
  WorkflowStartCatalog,
  WorkflowStartOption,
  WorkflowSuggestion,
} from "../bridge";

export const WORKFLOW_SAMPLE_MS = 2000;

/** Where a new session would start: the host, what it starts from, and its provider. */
export interface WorkflowTarget {
  backendId: string;
  origin: LaunchOrigin;
  providerId: string;
}

export interface WorkflowChoiceState {
  options: readonly WorkflowStartOption[];
  /** The providers a role's agent can be on: the session's first. */
  providers: readonly RoleProvider[];
  /** The workflow a start would run; null for none. */
  workflow: string | null;
  problem: string | null;
  status: "loading" | "ready" | "suggesting";
}

/** Whether a workflow can be suggested on demand from the current composer inputs. */
export const canRefreshWorkflow = (
  state: WorkflowChoiceState,
  prompt: string,
  online: boolean,
): boolean =>
  online &&
  state.status === "ready" &&
  prompt.trim().length > 0 &&
  state.options.some((option) => option.error === null);

type CatalogRequest = (
  target: WorkflowTarget,
  signal: AbortSignal,
) => Promise<WorkflowStartCatalog>;

type SuggestionRequest = (
  target: WorkflowTarget,
  prompt: string,
  userInitiated: boolean,
  signal: AbortSignal,
) => Promise<WorkflowSuggestion>;

const sameOrigin = (left: WorkflowTarget | null, right: WorkflowTarget | null): boolean =>
  left === right ||
  (left !== null &&
    right !== null &&
    left.backendId === right.backendId &&
    left.origin.sourceId === right.origin.sourceId &&
    left.origin.repo === right.origin.repo);

/** The text of a failed request. */
export const errorMessage = (error: unknown): string =>
  error instanceof Error ? error.message : String(error);

/**
 * Owns the workflow a new session starts with: the configured default, until one suggestion for the composed
 * prompt or the user's own pick replaces it. While typing, at most one request samples the changing draft
 * at a time. Start keeps a settled choice and judges the submitted prompt if a choice is still outstanding.
 */
export class NewSessionWorkflowChoice {
  private target: WorkflowTarget | null = null;
  private prompt = "";
  /** The user chose a workflow for this draft, so no suggestion is wanted for it. */
  private picked = false;
  /** The value is a pick or an applied suggestion, kept while the catalog being read still offers it. */
  private held = false;
  private online = false;
  private claimed = false;
  private judged: { prompt: string; userInitiated: boolean } | null = null;
  private pending: Promise<void> | null = null;
  private due = false;
  private loaded = false;
  private automaticSuggestions = false;
  private fallback: string | null = null;
  private catalogProblem: string | null = null;
  private suggestionError: string | null = null;
  private catalogLoad: AbortController | null = null;
  private suggestion: AbortController | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  private state: WorkflowChoiceState = {
    options: [],
    providers: [],
    workflow: null,
    problem: null,
    status: "loading",
  };

  constructor(
    private readonly requestCatalog: CatalogRequest,
    private readonly requestSuggestion: SuggestionRequest,
    private readonly changed: (state: WorkflowChoiceState) => void,
  ) {}

  /** Reads the catalog `target` offers; null while its host is unreachable, which changes nothing but waits. */
  retarget(target: WorkflowTarget | null): void {
    this.catalogLoad?.abort();
    this.catalogLoad = null;
    this.online = target !== null;
    if (target === null) {
      this.clearTimer();
      if (this.suggestion !== null) this.judged = null;
      this.dropSuggestion();
      return;
    }
    const sameLaunch = sameOrigin(this.target, target);
    if (!sameLaunch || this.target?.providerId !== target.providerId) {
      if (!sameLaunch) this.held = this.picked;
      this.target = target;
      this.judged = null;
      this.dropSuggestion();
      this.loaded = false;
      this.catalogProblem = null;
      this.publish({ options: [], status: "loading" });
    }

    const load = new AbortController();
    this.catalogLoad = load;
    this.requestCatalog(target, load.signal).then(
      (catalog) => this.catalogLanded(load, catalog),
      (error: unknown) => this.catalogFailed(load, error),
    );
  }

  /** A running sampling window always reads the latest text when it fires. */
  draft(prompt: string): void {
    this.prompt = prompt;
    if (this.judged?.prompt === prompt) this.due = false;
    if (!prompt) {
      this.clearTimer();
      this.dropSuggestion();
      this.judged = null;
      this.due = false;
      if (!this.picked) this.held = false;
      this.publish({
        workflow: this.held ? this.state.workflow : this.fallback,
        status: this.loaded ? "ready" : "loading",
      });
      return;
    }
    this.schedule();
  }

  private schedule(): void {
    if (!this.maySample || this.timer !== null || this.due) return;
    this.timer = setTimeout(() => this.flush(), WORKFLOW_SAMPLE_MS);
  }

  private clearTimer(): void {
    if (this.timer !== null) clearTimeout(this.timer);
    this.timer = null;
  }

  /** Leaving the prompt samples even a short draft immediately. */
  flush(): void {
    this.clearTimer();
    if (!this.maySample) return;
    this.due = true;
    this.sample();
  }

  private sample(): void {
    if (!this.due || !this.maySample || this.suggestion !== null) return;
    this.ask(false);
  }

  /** Whether the current prompt can be explicitly reconsidered. */
  get canRefresh(): boolean {
    return canRefreshWorkflow(this.state, this.prompt, this.online);
  }

  /** Explicitly reconsider the current prompt, including a previous suggestion or manual pick. */
  refresh(): void {
    if (!this.canRefresh) return;
    this.clearTimer();
    this.held = false;
    this.picked = false;
    this.claimed = false;
    this.ask(true);
  }

  /** The user moved onto the field: it is theirs to set, so nothing is asked or applied until they leave it. */
  claim(): void {
    this.claimed = true;
    this.clearTimer();
    this.due = false;
    if (this.suggestion !== null) {
      this.judged = null;
      this.dropSuggestion();
      this.publish({ status: "ready" });
    }
  }

  /** They left the field without choosing; a draft still owed its suggestion can settle again. */
  release(): void {
    this.claimed = false;
    this.schedule();
  }

  /** The user chose `workflow` (null for none); nothing automatic writes over it. */
  pick(workflow: string | null): void {
    this.due = false;
    this.picked = true;
    this.held = true;
    this.clearTimer();
    this.dropSuggestion();
    this.publish({ workflow, status: this.loaded ? "ready" : "loading" });
  }

  /** Settles on the workflow a start runs, asking about the submitted draft if nothing has; null when that failed. */
  async resolve(): Promise<{ workflow: string | null } | null> {
    this.clearTimer();
    this.due = false;
    if (!this.loaded || !this.online) return null;
    this.claimed = false;
    const prompt = this.prompt;
    const target = this.target;
    if (
      this.automaticSuggestions &&
      !this.held &&
      this.prompt &&
      (this.judged?.prompt !== this.prompt || this.suggestionError !== null)
    ) {
      this.ask(false);
    }
    const submitted = this.pending;
    await submitted;
    if (
      !this.online ||
      this.target !== target ||
      this.prompt !== prompt ||
      (!this.picked && this.pending !== submitted)
    )
      return null;
    return this.suggestionError === null ? { workflow: this.state.workflow } : null;
  }

  /** The draft was submitted: the next one starts from the default and is owed its own suggestion. */
  reset(): void {
    this.prompt = "";
    this.picked = false;
    this.held = false;
    this.judged = null;
    this.due = false;
    this.clearTimer();
    this.dropSuggestion();
    this.publish({ workflow: this.fallback, status: this.loaded ? "ready" : "loading" });
  }

  cancel(): void {
    this.clearTimer();
    this.catalogLoad?.abort();
    this.catalogLoad = null;
    this.online = false;
    this.dropSuggestion();
  }

  private get maySample(): boolean {
    return (
      this.online &&
      (!this.loaded || this.automaticSuggestions) &&
      !this.picked &&
      !this.claimed &&
      !this.held &&
      !!this.prompt &&
      this.judged?.prompt !== this.prompt
    );
  }

  private selectable(workflow: string | null): boolean {
    return (
      workflow === null ||
      this.state.options.some((option) => option.id === workflow && option.error === null)
    );
  }

  private catalogLanded(load: AbortController, catalog: WorkflowStartCatalog): void {
    if (this.catalogLoad !== load) {
      return;
    }

    this.catalogLoad = null;
    this.loaded = true;
    this.automaticSuggestions = catalog.automaticSuggestions;
    if (!this.automaticSuggestions) {
      this.clearTimer();
      this.due = false;
      if (!this.judged?.userInitiated) {
        // Start can still complete with the displayed workflow when policy retires its request.
        this.stopSuggestion();
        this.judged = null;
      }
    }
    this.fallback = catalog.default;
    this.catalogProblem = catalog.defaultProblem;
    this.state = { ...this.state, options: catalog.workflows, providers: catalog.providers };
    this.held &&= this.selectable(this.state.workflow);
    this.picked &&= this.held;
    if (!this.held) {
      this.state = { ...this.state, workflow: catalog.default };
    }
    this.publish({ status: this.suggestion === null ? "ready" : "suggesting" });
    if (this.due) this.sample();
    else this.schedule();
  }

  // What was read before still stands; only the reason is new.
  private catalogFailed(load: AbortController, error: unknown): void {
    if (this.catalogLoad !== load) {
      return;
    }

    this.catalogLoad = null;
    this.catalogProblem = `Couldn't list workflows: ${errorMessage(error)}`;
    this.publish({ status: this.suggestion === null ? "ready" : "suggesting" });
  }

  private ask(userInitiated: boolean): void {
    const target = this.target;
    if (!this.loaded || !this.online || target === null) return;
    // With nothing startable there is no choice to suggest; the draft stays owed one for a later catalog.
    if (!this.state.options.some((option) => option.error === null)) {
      return;
    }

    this.due = false;
    this.judged = { prompt: this.prompt, userInitiated };
    this.suggestion?.abort();
    const suggestion = new AbortController();
    this.suggestion = suggestion;
    this.suggestionError = null;
    this.publish({ status: "suggesting" });
    this.pending = this.requestSuggestion(
      target,
      this.prompt,
      userInitiated,
      suggestion.signal,
    ).then(
      (result) => this.suggestionLanded(suggestion, result),
      (error: unknown) =>
        this.suggestionLanded(suggestion, {
          applies: false,
          workflow: null,
          error: errorMessage(error),
        }),
    );
  }

  private suggestionLanded(suggestion: AbortController, result: WorkflowSuggestion): void {
    if (this.suggestion !== suggestion) {
      return;
    }

    this.suggestion = null;
    // An answer to an earlier prefix can arrive while typing. A replaced draft owes its own answer.
    const relevant = this.judged !== null && this.prompt.startsWith(this.judged.prompt);
    if (!relevant) this.judged = null;
    this.suggestionError = relevant ? result.error : null;
    if (relevant && result.applies && !this.claimed && this.selectable(result.workflow)) {
      this.held = true;
      this.state = { ...this.state, workflow: result.workflow };
    }
    this.publish({ status: "ready" });
    if (this.held) {
      this.clearTimer();
      this.due = false;
    } else if (this.due) {
      this.sample();
    }
  }

  private stopSuggestion(): void {
    this.suggestion?.abort();
    this.suggestion = null;
    this.suggestionError = null;
  }

  private dropSuggestion(): void {
    this.stopSuggestion();
    this.pending = null;
  }

  private publish(change: Partial<WorkflowChoiceState>): void {
    const problem =
      this.suggestionError === null
        ? this.catalogProblem
        : `Workflow suggestion failed: ${this.suggestionError}`;
    this.state = { ...this.state, ...change, problem };
    this.changed(this.state);
  }
}
