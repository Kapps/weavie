import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  endsSentence,
  fixationIndex,
  playWords,
  sentenceBeat,
  startDelay,
  streamWords,
  wordHold,
} from "./word-stream";

describe("word timing", () => {
  it("splits on whitespace and fixes a little left of each word's middle", () => {
    expect(streamWords("  The  save\nraces.\t")).toEqual(["The", "save", "races."]);
    expect(["a", "save", "restore", "registration", "notifications!"].map(fixationIndex)).toEqual([
      0, 1, 2, 3, 4,
    ]);
  });

  it("holds the first words longer, and a long word or a clause's last word longer still", () => {
    const base = 60000 / 600;
    expect(wordHold("the", 0, 600)).toBeCloseTo(base * 1.8);
    expect(wordHold("the", 3, 600)).toBeCloseTo(base * 1.2);
    expect(wordHold("the", 4, 600)).toBeCloseTo(base);
    expect(wordHold("restoration", 9, 600)).toBeCloseTo(base * 1.5);
    expect(wordHold("first,", 9, 600)).toBeCloseTo(base * 1.7);
    expect(wordHold("the", 9, 300)).toBeCloseTo(200);
    expect([endsSentence("races."), endsSentence('done."'), endsSentence("mid,")]).toEqual([
      true,
      true,
      false,
    ]);
  });
});

describe("playing words", () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it("shows each word for its hold, a blank beat after a sentence, then ends once", () => {
    const shown: (string | null)[] = [];
    const done = vi.fn();
    const words = ["It", "races.", "Fix", "it."];
    playWords(words, 600, (word) => shown.push(word), done);
    vi.advanceTimersByTime(startDelay);
    expect(shown).toEqual(["It"]);
    vi.advanceTimersByTime(wordHold("It", 0, 600));
    expect(shown).toEqual(["It", "races."]);
    vi.advanceTimersByTime(wordHold("races.", 1, 600));
    expect(shown.at(-1)).toBeNull();
    vi.advanceTimersByTime(sentenceBeat(600));
    expect(shown.at(-1)).toBe("Fix");
    vi.runAllTimers();
    expect(shown.filter((word) => word !== null)).toEqual(words);
    expect(done).toHaveBeenCalledTimes(1);
  });

  it("steps back three words on a pause and goes on from there, and a stop ends it at once", () => {
    const shown: (string | null)[] = [];
    const done = vi.fn();
    const words = streamWords("one two three four five six seven");
    const stream = playWords(words, 600, (word) => shown.push(word), done);
    vi.advanceTimersByTime(startDelay);
    for (let index = 0; index < 4; index++)
      vi.advanceTimersByTime(wordHold(words[index]!, index, 600));
    expect(shown.at(-1)).toBe("five");
    stream.pause();
    expect(stream.paused).toBe(true);
    vi.advanceTimersByTime(10_000);
    expect(shown.at(-1)).toBe("five");
    stream.resume();
    vi.advanceTimersByTime(300);
    expect(shown.at(-1)).toBe("three");
    stream.stop();
    stream.stop();
    vi.runAllTimers();
    expect(shown.at(-1)).toBe("three");
    expect(done).toHaveBeenCalledTimes(1);
  });
});
