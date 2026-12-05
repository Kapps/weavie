// The one word stream on the page: a card's text shown one word at a time in a band over its head.

import { captureKeys } from "../commands/keybindings";
import { fixationIndex, playWords, streamWords, type WordStream } from "./word-stream";

interface Playing {
  stream: WordStream;
  card: HTMLElement;
  host: HTMLElement;
  band: HTMLElement;
  release: () => void;
}

let playing: Playing | null = null;
let spent = false;

/** Whether the press now down was spent on stopping the stream, so no gesture starts from it. */
export function pressSpent(): boolean {
  return spent;
}

/**
 * Plays `text` one word at a time in a band laid over `host`, dimming the rest of `card` until it ends. Space pauses
 * and resumes; any other key or a press anywhere stops it, and the key or press that stops it does nothing else;
 * hiding the page pauses it. Starting a stream stops the one before.
 */
export function playText(
  card: HTMLElement,
  host: HTMLElement,
  text: string,
  wordsPerMinute: number,
): boolean {
  stopPlaying();
  const words = streamWords(text);
  if (words.length === 0) return false;
  const band = document.createElement("div");
  band.className = "agent-play-band";
  band.setAttribute("aria-hidden", "true");
  const before = document.createElement("span");
  const fixed = document.createElement("span");
  const after = document.createElement("span");
  before.className = "agent-play-before";
  fixed.className = "agent-play-fixed";
  band.append(before, fixed, after);
  host.classList.add("agent-play-host");
  host.append(band);
  card.dataset.playing = "";

  const show = (word: string | null): void => {
    const at = word === null ? 0 : fixationIndex(word);
    before.textContent = word?.slice(0, at) ?? "";
    fixed.textContent = word?.[at] ?? "";
    after.textContent = word?.slice(at + 1) ?? "";
  };
  const onKey = (event: KeyboardEvent): void => {
    // A held key repeats; only its first press counts.
    if (event.repeat) return;
    if (event.key === " ") {
      if (playing?.stream.paused) playing.stream.resume();
      else playing?.stream.pause();
      return;
    }
    if (!["Shift", "Control", "Alt", "Meta"].includes(event.key)) stopPlaying();
  };
  // The press that stops the stream is spent on it: neither it nor its click reaches the page.
  const swallow = (event: Event): void => {
    event.preventDefault();
    event.stopPropagation();
  };
  const onPress = (event: PointerEvent): void => {
    swallow(event);
    window.addEventListener("click", swallow, { capture: true, once: true });
    spent = true;
    // The press's click follows its release; a touch that turns into a scroll is cancelled and has none.
    const disarm = (): void => {
      window.removeEventListener("pointerup", disarm, { capture: true });
      window.removeEventListener("pointercancel", disarm, { capture: true });
      spent = false;
      setTimeout(() => window.removeEventListener("click", swallow, { capture: true }), 0);
    };
    window.addEventListener("pointerup", disarm, { capture: true });
    window.addEventListener("pointercancel", disarm, { capture: true });
    stopPlaying();
  };
  const onHidden = (): void => {
    if (document.hidden) playing?.stream.pause();
  };
  const releaseKeys = captureKeys(onKey);
  window.addEventListener("pointerdown", onPress, { capture: true });
  document.addEventListener("visibilitychange", onHidden);
  const stream = playWords(words, wordsPerMinute, show, () => stopPlaying());
  playing = {
    stream,
    card,
    host,
    band,
    release: () => {
      releaseKeys();
      window.removeEventListener("pointerdown", onPress, { capture: true });
      document.removeEventListener("visibilitychange", onHidden);
    },
  };
  return true;
}

/** Stops the stream if it plays in `card`: a card leaving the page takes its stream, and the keyboard, with it. */
export function stopPlayingIn(card: Element | undefined): void {
  if (card !== undefined && playing?.card === card) stopPlaying();
}

/** Stops the stream playing, if one is, leaving its card as it was. */
export function stopPlaying(): void {
  const current = playing;
  if (current === null) return;
  playing = null;
  current.stream.stop();
  current.release();
  current.band.remove();
  current.host.classList.remove("agent-play-host");
  delete current.card.dataset.playing;
}

/** The prose of rendered `element` as plain words: its tables, code and controls left out. */
export function proseText(element: Element): string {
  const prose = element.cloneNode(true) as Element;
  for (const left of prose.querySelectorAll("pre, table, code, button, .agent-mermaid-block"))
    left.remove();
  // Block ends are sentence or line breaks a reader hears as a pause, so they keep a space between them.
  for (const block of prose.querySelectorAll("p, li, h1, h2, h3, h4, h5, h6, td, th, div"))
    block.append(" ");
  return (prose.textContent ?? "").replace(/\s+/g, " ").trim();
}

/** Plays a reply row's prose, without its tables or code, in a band over the top of its text. */
export function playReply(entry: HTMLElement, wordsPerMinute: number): boolean {
  const main = entry.querySelector<HTMLElement>(".agent-entry-main");
  return main !== null && playText(entry, main, proseText(main), wordsPerMinute);
}

/** Plays the nearest rendered nested reply `entryId`, its prose only, in a band over `row`, where its Play is. */
export function playNestedReply(
  row: HTMLElement,
  entryId: string,
  wordsPerMinute: number,
): boolean {
  const selector = `[data-agent-entry="${CSS.escape(entryId)}"] .agent-entry-main`;
  for (let at = row.parentElement; at !== null; at = at.parentElement) {
    const main = at.querySelector(selector);
    if (main !== null) return playText(row, row, proseText(main), wordsPerMinute);
  }
  return false;
}
