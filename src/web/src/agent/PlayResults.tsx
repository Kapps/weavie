import { Play } from "lucide-solid";
import { createEffect, type JSX, onCleanup, useContext } from "solid-js";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import { AgentRowContext } from "./agent-row-context";
import { stopPlayingIn } from "./word-player";

/** The Play Results icon: a press, or a play its pane owes `owedId`, runs `play` on the element `card` finds. */
export function PlayResults(props: {
  owedId: string;
  /** The element the stream plays in, which takes the stream with it when it leaves the page. */
  card: (button: HTMLElement) => HTMLElement | null;
  play: (card: HTMLElement) => void;
}): JSX.Element {
  let button: HTMLButtonElement | undefined;
  const row = useContext(AgentRowContext);
  const card = () => (button && props.card(button)) ?? undefined;
  const play = () => {
    const shown = card();
    if (shown) props.play(shown);
  };
  onCleanup(() => stopPlayingIn(card()));
  createEffect(() => {
    if (button && row?.takePlay(props.owedId)) play();
  });
  return (
    <button
      type="button"
      class="ui-icon-button agent-play-results"
      title={`Play Results${liveKeyHint(CommandIds.playAgentResults)}`}
      aria-label="Play Results"
      ref={button}
      onClick={play}
    >
      <span class="ui-icon">
        <Play aria-hidden="true" />
      </span>
    </button>
  );
}
