import type {
  LaunchOrigin,
  WorkflowStartCatalog,
  WorkflowStartOption,
  WorkflowSuggestion,
} from "../bridge";
import { DraftSettleTimer, draftWorthQuerying } from "./new-session-draft-settle";

/** Where a new session would start: the host, what it starts from, and its provider. */
export interface WorkflowTarget {
  backendId: string;
  origin: LaunchOrigin;
  providerId: string;
}

export interface WorkflowChoiceState {
  options: readonly WorkflowStartOption[];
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

const sameTarget = (left: WorkflowTarget | null, right: WorkflowTarget | null): boolean =>
  left === right ||
  (left !== null &&
    right !== null &&
    left.backendId === right.backendId &&
    left.origin.sourceId === right.origin.sourceId &&
    left.origin.repo === right.origin.repo &&
    left.providerId === right.providerId);

/** The text of a failed request. */
export const errorMessage = (error: unknown): string =>
  error instanceof Error ? error.message : String(error);

/**
 * Owns the workflow a new session starts with: the configured default, until one suggestion for the composed
 * prompt or the user's own pick replaces it. Automatic suggestions run once per substantial draft, a start
 * asks about the draft it submits, and explicit refreshes use the current prompt. None lands over a later pick.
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
  private asked = false;
  /** The prompt the last suggestion was asked about. */
  private judged: string | null = null;
  private pending: Promise<void> | null = null;
  private due = false;
  private loaded = false;
  private fallback: string | null = null;
  private catalogProblem: string | null = null;
  private suggestionError: string | null = null;
  private catalogLoad: AbortController | null = null;
  private suggestion: AbortController | null = null;
  private readonly settle = new DraftSettleTimer(() => this.settled());
  private state: WorkflowChoiceState = {
    options: [],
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
      return;
    }
    if (!sameTarget(this.target, target)) {
      this.target = target;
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

  /** The prompt as it stands; a draft worth judging that then sits unchanged gets the one suggestion. */
  draft(prompt: string): void {
    this.prompt = prompt;
    // An edited draft has to settle again before it is asked about.
    this.due = false;
    if (this.mayAsk) {
      this.settle.arm(prompt);
    } else {
      this.settle.clear();
    }
  }

  /** Focus left the prompt, so no further typing is coming: suggest now if the draft is worth judging. */
  flush(): void {
    this.settle.clear();
    if (draftWorthQuerying(this.prompt)) {
      this.settled();
    }
  }

  /** Whether the current prompt can be explicitly reconsidered. */
  get canRefresh(): boolean {
    return canRefreshWorkflow(this.state, this.prompt, this.online);
  }

  /** Explicitly reconsider the current prompt, including a previous suggestion or manual pick. */
  refresh(): void {
    if (!this.canRefresh) return;
    this.settle.clear();
    this.asked = false;
    this.picked = false;
    this.claimed = false;
    this.due = true;
    this.ask(true);
  }

  /** The user moved onto the field: it is theirs to set, so nothing is asked or applied until they leave it. */
  claim(): void {
    this.claimed = true;
    this.settle.clear();
  }

  /** They left the field without choosing; a draft still owed its suggestion can settle again. */
  release(): void {
    this.claimed = false;
    this.draft(this.prompt);
  }

  /** The user chose `workflow` (null for none); nothing automatic writes over it. */
  pick(workflow: string | null): void {
    this.picked = true;
    this.held = true;
    this.settle.clear();
    this.dropSuggestion();
    this.publish({ workflow, status: this.loaded ? "ready" : "loading" });
  }

  /** Settles on the workflow a start runs, asking about the submitted draft if nothing has; null when that failed. */
  async resolve(): Promise<{ workflow: string | null } | null> {
    this.settle.clear();
    // A draft nothing has judged, or one whose suggestion failed, is asked about now; an older failure is not this start's.
    if (this.judged !== this.prompt || this.suggestionError !== null) {
      this.asked = false;
    }
    this.suggestionError = null;
    this.publish({});
    this.due = this.prompt.length > 0;
    this.ask(false);
    await this.pending;
    return this.suggestionError === null ? { workflow: this.state.workflow } : null;
  }

  /** The draft was submitted: the next one starts from the default and is owed its own suggestion. */
  reset(): void {
    this.prompt = "";
    this.picked = false;
    this.held = false;
    this.asked = false;
    this.judged = null;
    this.due = false;
    this.settle.clear();
    this.dropSuggestion();
    this.publish({ workflow: this.fallback, status: this.loaded ? "ready" : "loading" });
  }

  cancel(): void {
    this.settle.clear();
    this.catalogLoad?.abort();
    this.dropSuggestion();
  }

  private get mayAsk(): boolean {
    return !this.asked && !this.picked && !this.claimed;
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
    this.fallback = catalog.default;
    this.catalogProblem = catalog.defaultProblem;
    this.state = { ...this.state, options: catalog.workflows };
    this.held &&= this.selectable(this.state.workflow);
    if (!this.held) {
      this.state = { ...this.state, workflow: catalog.default };
    }
    this.publish({ status: this.suggestion === null ? "ready" : "suggesting" });
    this.ask(false);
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

  private settled(): void {
    this.due = true;
    this.ask(false);
  }

  private ask(userInitiated: boolean): void {
    const target = this.target;
    if (!this.due || !this.mayAsk || !this.loaded || !this.online || target === null) {
      return;
    }
    // With nothing startable there is no choice to suggest; the draft stays owed one for a later catalog.
    if (!this.state.options.some((option) => option.error === null)) {
      return;
    }

    this.due = false;
    this.asked = true;
    this.judged = this.prompt;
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
    this.suggestionError = result.error;
    if (result.applies && !this.claimed && this.selectable(result.workflow)) {
      this.held = true;
      this.state = { ...this.state, workflow: result.workflow };
    }
    this.publish({ status: "ready" });
  }

  private dropSuggestion(): void {
    this.suggestion?.abort();
    this.suggestion = null;
    this.suggestionError = null;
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
