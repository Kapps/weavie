import { Play } from "lucide-solid";
import { createEffect, type JSX, onCleanup, useContext } from "solid-js";
import { liveKeyHint } from "../commands/keys-live";
import { CommandIds } from "../commands/types";
import { AgentRowContext } from "./agent-row-context";
import { stopPlayingIn } from "./word-player";

/** Presses the Play Results button `root` shows; false when it shows none. */
export function pressPlayResults(root: Element): boolean {
  const button = root.querySelector<HTMLElement>(".agent-play-results");
  button?.click();
  return button !== null;
}

/** The Play Results icon: a press, or a play its pane owes `owedId`, runs `play` on the element `host` finds. */
export function PlayResults(props: {
  /** The entry the Play Results command reveals and then plays; null where the command presses the button. */
  owedId: string | null;
  /** The element the stream plays in, which takes the stream with it when it leaves the page. */
  host: (button: HTMLElement) => HTMLElement | null;
  play: (host: HTMLElement) => void;
}): JSX.Element {
  let button: HTMLButtonElement | undefined;
  const row = useContext(AgentRowContext);
  const host = () => (button && props.host(button)) ?? undefined;
  const play = () => {
    const shown = host();
    if (shown) props.play(shown);
  };
  onCleanup(() => stopPlayingIn(host()));
  createEffect(() => {
    if (button && props.owedId !== null && row?.takePlay(props.owedId)) play();
  });
  return (
    <button
      type="button"
      class="ui-icon-button agent-play-results"
      // The command plays in the pane alone, so only there does the button name its shortcut.
      title={`Play Results${row === undefined ? "" : liveKeyHint(CommandIds.playAgentResults)}`}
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
