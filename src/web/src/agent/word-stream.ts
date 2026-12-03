// One word at a time: how a text splits, where the eye fixes in each word, and how long each word holds.

/** The words of `text` in order, split on whitespace. */
export const streamWords = (text: string): string[] => text.split(/\s+/).filter(Boolean);

/** The index of the letter the eye fixes on in `word`, a little left of its middle. */
export function fixationIndex(word: string): number {
  const length = word.length;
  return length < 2 ? 0 : length < 6 ? 1 : length < 10 ? 2 : length < 14 ? 3 : 4;
}

/**
 * How long word `index` of a stream holds at `wordsPerMinute`, in milliseconds: the first four words run slower so
 * the eye can settle, a long word and a clause's last word hold longer.
 */
export function wordHold(word: string, index: number, wordsPerMinute: number): number {
  const base = 60000 / wordsPerMinute;
  const settle = index < 4 ? 1.8 - index * 0.2 : 1;
  const long = word.length > 9 ? 0.5 : 0;
  const clause = /[,;:]$/.test(word) ? 0.7 : 0;
  return base * settle * (1 + long + clause);
}

/** Whether `word` ends a sentence, after which the stream shows nothing for a beat. */
export const endsSentence = (word: string): boolean => /[.!?]["')\]]*$/.test(word);

/** The empty beat after a sentence at `wordsPerMinute`, in milliseconds. */
export const sentenceBeat = (wordsPerMinute: number): number =>
  Math.max(260, (60000 / wordsPerMinute) * 3);

/** Words stepped back on a pause, so resuming repeats a few words of context. */
export const pauseRewind = 3;

/** How long the stream waits before its first word. */
export const startDelay = 500;

/** A running stream of words: `show` gets each word, null for a beat, and `done` fires after the last. */
export interface WordStream {
  pause(): void;
  resume(): void;
  stop(): void;
  readonly paused: boolean;
}

/** Plays `words` at `wordsPerMinute` through `show`, calling `done` once after the last word. */
export function playWords(
  words: readonly string[],
  wordsPerMinute: number,
  show: (word: string | null) => void,
  done: () => void,
): WordStream {
  let next = 0;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let paused = false;
  let ended = false;
  const wait = (ms: number, then: () => void) => {
    timer = setTimeout(then, ms);
  };
  const end = () => {
    if (ended) return;
    ended = true;
    clearTimeout(timer);
    done();
  };
  const tick = (): void => {
    if (next >= words.length) {
      end();
      return;
    }
    const word = words[next]!;
    show(word);
    const hold = wordHold(word, next, wordsPerMinute);
    next += 1;
    wait(
      hold,
      endsSentence(word)
        ? () => {
            show(null);
            wait(sentenceBeat(wordsPerMinute), tick);
          }
        : tick,
    );
  };
  wait(startDelay, tick);
  return {
    pause() {
      if (paused || ended) return;
      paused = true;
      clearTimeout(timer);
      next = Math.max(0, next - pauseRewind);
    },
    resume() {
      if (!paused || ended) return;
      paused = false;
      wait(300, tick);
    },
    stop: end,
    get paused() {
      return paused;
    },
  };
}
