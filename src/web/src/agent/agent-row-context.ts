import { createContext } from "solid-js";

/** The transcript row an entry renders in: what stays mounted for it, and how to scroll to another entry. */
export interface AgentRow {
  readonly rowId: string;
  reveal(entryId: string): void;
  /** A reading action is about to change this row's height: keep the row where the reader sees it. */
  read(): void;
  /** A reading action is about to move `element` inside this row: keep it where the reader sees it. */
  readAt(element: HTMLElement, change: () => void): void;
  /** Stepping a finding keeps the bottom edge or, while reading above it, the card's top. */
  beforeFindingSwitch(): void;
  /** Whether Play Results owes a play to entry `entryId`, tracked; taking it clears the debt. */
  takePlay(entryId: string): boolean;
}

/** Absent outside the agent pane's transcript, such as in an editor tab. */
export const AgentRowContext = createContext<AgentRow>();

/** The toggle of the card an entry renders inside, for a lone block's Alt+B. */
export const AgentCardToggleContext = createContext<() => void>();
