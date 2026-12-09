import { PanelTop } from "lucide-solid";
import type { JSX } from "solid-js";
import type { ClientSession } from "../bridge";
import type { AgentCardRef } from "../editor/tab-entry";
import { openCard, openCardTitle } from "./agent-cards";

/** A card's Open: its content in an editor tab. */
export function AgentCardOpenButton(props: {
  session: ClientSession;
  card: AgentCardRef;
}): JSX.Element {
  return (
    <button
      type="button"
      class="ui-icon-button"
      aria-label="Open"
      title={openCardTitle()}
      onClick={() => void openCard(props.session, props.card)}
    >
      <span class="ui-icon">
        <PanelTop aria-hidden="true" />
      </span>
    </button>
  );
}
