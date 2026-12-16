import { describe, expect, it } from "vitest";
import type { AgentPaneUpdate, AgentPaneWireUpdate } from "../bridge";
import { AgentPaneAccumulator } from "./AgentPaneAccumulator";
import type { AgentPaneConversationRows } from "./AgentPaneConversationRows";

describe("AgentPaneAccumulator", () => {
  it("keeps an injected steer at its accepted attempt on delivery and history reload", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let rows: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows) => {
      rows = value.messages;
    };
    const position = { ...wireUpdate(1, 1, 1, ""), type: "steer-position" };
    const retry = { ...position, ordinal: 2, revision: 2 };
    const answer = { ...wireUpdate(1, 3, 3, "Beta"), itemId: "answer", type: "item-completed" };
    const accepted = { ...retry, type: "user-steer", text: "Which build?", revision: 4 };
    accumulator.ingestBatch("live", [position, retry, answer, accepted], publish);
    expect(rows).toEqual([position, accepted, answer]);
    accumulator.mergeHistory("reload", 1, [position, accepted, answer], true, publish);
    expect(rows).toEqual([position, accepted, answer]);
  });

  it("preserves initial text and first media through live deltas and history reconciliation", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let rows: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows) => {
      rows = value.messages;
    };
    const start = {
      ...wireUpdate(1, 1, 1, "Initial"),
      type: "item-started",
      mediaType: "image/png",
      mediaData: "original",
      resourceUri: "resource:first",
    };
    const delta = { ...wireUpdate(1, 1, 2, " caption"), type: "agent-message-delta" };
    accumulator.ingest("pane", start, publish);
    accumulator.ingest("pane", delta, publish);
    expect(rows[0]).toMatchObject({
      text: "Initial caption",
      mediaData: "original",
      resourceUri: "resource:first",
    });
    const later: AgentPaneWireUpdate = { ...delta, revision: 3, text: " tail", mediaData: "later" };
    accumulator.ingest("pane", later, publish);
    accumulator.mergeHistory(
      "pane",
      1,
      [
        {
          ...delta,
          text: "Initial caption",
          mediaType: "image/png",
          mediaData: "original",
          resourceUri: "resource:first",
        },
      ],
      true,
      publish,
    );
    expect(rows[0]).toMatchObject({
      text: "Initial caption tail",
      mediaData: "original",
      resourceUri: "resource:first",
    });
    const completed: AgentPaneWireUpdate = {
      ...delta,
      type: "item-completed",
      revision: 4,
      text: "Done",
    };
    accumulator.ingest("pane", completed, publish);
    const segment: AgentPaneWireUpdate = { ...delta, revision: 5, text: "New segment" };
    accumulator.ingest("pane", segment, publish);
    expect(rows[0]?.text).toBe("New segment");
    expect(rows[0]?.mediaData).toBeUndefined();
  });

  it("buffers chunks and publishes one cumulative item per render cadence", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    for (let index = 0; index < 1_000; index += 1) {
      accumulator.ingest("slot-1", update("agent-message-delta", "x"), (value) => {
        messages = value.messages;
      });
    }

    expect(scheduled).toHaveLength(1);
    scheduled[0]?.();
    expect(messages).toHaveLength(1);
    expect(messages[0]?.text).toHaveLength(1_000);
  });

  it("buffers thought and user chunks with the same delta contract", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    for (const [type, itemId] of [
      ["thought-message-delta", "thought"],
      ["user-message-delta", "user"],
    ] as const) {
      accumulator.ingest("slot-1", { ...update(type, "first"), itemId }, publish);
      accumulator.ingest("slot-1", { ...update(type, " second"), itemId }, publish);
    }
    scheduled[0]?.();

    expect(messages.map((message) => [message.itemId, message.text])).toEqual([
      ["thought", "first second"],
      ["user", "first second"],
    ]);
  });

  it("replaces buffered state with completion without publishing a stale frame", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    accumulator.ingest("slot-1", update("item-started", ""), publish);
    accumulator.ingest("slot-1", update("command-output-delta", "part"), publish);
    accumulator.ingest("slot-1", update("item-completed", "final"), publish);
    // One flush, not one publish per message — the completion supersedes the buffered delta in the snapshot.
    expect(scheduled).toHaveLength(1);
    scheduled[0]?.();

    expect(messages).toEqual([update("item-completed", "final")]);
  });

  it("reconciles a completed item when a later terminal outcome corrects it", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    accumulator.ingest(
      "slot-1",
      { ...update("item-completed", "provisional"), status: "completed" },
      publish,
    );
    accumulator.ingest(
      "slot-1",
      { ...update("item-completed", "authoritative"), status: "failed" },
      publish,
    );

    expect(messages).toEqual([{ ...update("item-completed", "authoritative"), status: "failed" }]);
  });

  it("tombstones a completed item when the provider retracts it", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    accumulator.ingest("slot-1", update("item-completed", "refused"), publish);
    accumulator.ingest("slot-1", { ...update("item-retracted", ""), status: "retracted" }, publish);

    expect(messages).toEqual([{ ...update("item-retracted", ""), status: "retracted" }]);
  });

  it("keeps equal turn and item ids distinct across threads", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    accumulator.ingest(
      "slot-1",
      { ...update("agent-message-delta", "alpha"), threadId: "thread-a" },
      publish,
    );
    accumulator.ingest(
      "slot-1",
      { ...update("agent-message-delta", "beta"), threadId: "thread-b" },
      publish,
    );
    for (const flush of scheduled) flush();

    expect(messages.map((message) => [message.threadId, message.text])).toEqual([
      ["thread-a", "alpha"],
      ["thread-b", "beta"],
    ]);
  });

  it("does not alias missing fields or delimiter-bearing opaque ids", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    const collisions: AgentPaneUpdate[] = [
      { ...update("agent-message-delta", "missing-thread"), threadId: null, turnId: "session" },
      { ...update("agent-message-delta", "missing-turn"), threadId: "thread", turnId: null },
      { ...update("agent-message-delta", "thread-delimiter"), threadId: "a:b", turnId: "c" },
      { ...update("agent-message-delta", "turn-delimiter"), threadId: "a", turnId: "b:c" },
    ];
    for (const collision of collisions) accumulator.ingest("slot-1", collision, publish);
    for (const flush of scheduled) flush();

    expect(messages.map((message) => message.text)).toEqual(
      collisions.map((message) => message.text),
    );
  });

  it("coalesces a non-delta burst to a single publish per frame", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let publishes = 0;
    let messages: AgentPaneUpdate[] = [];
    let changes: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows, changed: AgentPaneUpdate[]): void => {
      publishes += 1;
      messages = value.messages;
      changes = changed;
    };
    // Distinct items so nothing coalesces at the item level: without per-frame batching this would publish 500×.
    for (let index = 0; index < 500; index += 1) {
      accumulator.ingest(
        "slot-1",
        { ...update("item-started", ""), itemId: `item-${index}` },
        publish,
      );
    }

    expect(publishes).toBe(0);
    expect(scheduled).toHaveLength(1);
    scheduled[0]?.();
    expect(publishes).toBe(1);
    expect(messages).toHaveLength(500);
    expect(changes).toHaveLength(500);
  });

  it("does not build an incremental change list for an initial batch", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    let changes: AgentPaneUpdate[] = [];
    accumulator.ingestBatch(
      "slot-1",
      Array.from({ length: 500 }, (_, index) => ({
        ...update("item-completed", ""),
        itemId: `item-${index}`,
      })),
      (value, changed) => {
        messages = value.messages;
        changes = changed;
      },
    );

    expect(scheduled).toHaveLength(1);
    scheduled[0]?.();
    expect(messages).toHaveLength(500);
    expect(changes).toEqual([]);
  });

  it("makes an approval request visible after the next flush", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    accumulator.ingest("slot-1", update("approval-requested", ""), (value) => {
      messages = value.messages;
    });

    expect(messages).toHaveLength(0);
    scheduled[0]?.();
    expect(messages).toEqual([update("approval-requested", "")]);
  });

  it("resets to empty and a flush queued before the reset does not republish", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [update("item-completed", "stale")];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    accumulator.ingest("slot-1", update("item-started", ""), publish);
    accumulator.reset("slot-1", publish);
    expect(messages).toEqual([]);
    scheduled[0]?.();
    expect(messages).toEqual([]);
  });

  it("merges older history pages behind live updates without duplicating ordinals", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    accumulator.ingest("slot-1", wireUpdate(2, 4, 4, "live"), publish);
    scheduled[0]?.();

    accumulator.mergeHistory(
      "slot-1",
      2,
      history(wireUpdate(2, 2, 2, "second"), wireUpdate(2, 3, 3, "third")),
      false,
      publish,
    );
    accumulator.mergeHistory("slot-1", 2, history(wireUpdate(2, 1, 1, "first")), true, publish);

    expect(messages.map((message) => message.text)).toEqual(["first", "second", "third", "live"]);
  });

  it("publishes only the newest and completed snapshots across many history pages", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    const snapshots: AgentPaneUpdate[][] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      snapshots.push(value.messages);
    };

    for (let ordinal = 100; ordinal > 0; ordinal -= 1) {
      accumulator.mergeHistory(
        "slot-1",
        1,
        history(wireUpdate(1, ordinal, ordinal, `message-${ordinal}`)),
        ordinal === 1,
        publish,
      );
    }

    expect(snapshots).toHaveLength(2);
    expect(snapshots[0]?.map((message) => message.text)).toEqual(["message-100"]);
    expect(snapshots[1]).toHaveLength(100);
    expect(snapshots[1]?.[0]?.text).toBe("message-1");
    expect(snapshots[1]?.[99]?.text).toBe("message-100");
  });

  it("does not republish an unchanged completed history baseline", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    const snapshots: AgentPaneUpdate[][] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      snapshots.push(value.messages);
    };

    accumulator.mergeHistory("slot-1", 1, history(wireUpdate(1, 1, 1, "first")), true, publish);
    accumulator.mergeHistory("slot-1", 1, [], true, publish);

    expect(snapshots).toHaveLength(1);
    expect(snapshots[0]?.map((message) => message.text)).toEqual(["first"]);
  });

  // Dropping the slot on a generation change is only half the recovery: without telling the owner to re-fetch,
  // the pane is stranded rendering whatever happens to arrive next.
  it("reports a generation change so the owner can re-fetch", () => {
    const changed: string[] = [];
    const accumulator = new AgentPaneAccumulator(
      (callback) => callback(),
      (slot) => changed.push(slot),
    );
    const publish = (): void => {};

    accumulator.ingest("slot-1", wireDelta(1, 1, 1, "first"), publish);
    expect(changed).toEqual([]);

    accumulator.ingest("slot-1", wireDelta(1, 2, 2, "same generation"), publish);
    expect(changed).toEqual([]);

    accumulator.ingest("slot-1", wireDelta(2, 1, 1, "new generation"), publish);
    expect(changed).toEqual(["slot-1"]);
  });

  it("ignores a stale history page after a new transcript generation arrives", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };

    accumulator.ingest("slot-1", wireUpdate(3, 1, 1, "replacement"), publish);
    accumulator.mergeHistory("slot-1", 2, history(wireUpdate(2, 1, 1, "stale")), true, publish);

    expect(messages.map((message) => message.text)).toEqual(["replacement"]);
  });

  it("keeps the cumulative history revision over its buffered live delta", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };

    accumulator.ingest("slot-1", wireDelta(1, 1, 1, "a"), publish);
    scheduled.shift()?.();
    accumulator.ingest("slot-1", wireDelta(1, 1, 2, "b"), publish);
    accumulator.mergeHistory("slot-1", 1, history(wireDelta(1, 1, 2, "ab")), true, publish);

    expect(messages.map((message) => message.text)).toEqual(["ab"]);
  });

  it("prepends cumulative history to a newer live delta that arrived first", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };

    accumulator.ingest("slot-1", wireDelta(1, 1, 3, "c"), publish);
    accumulator.mergeHistory("slot-1", 1, history(wireDelta(1, 1, 2, "ab")), true, publish);
    accumulator.ingest("slot-1", wireDelta(1, 1, 4, "d"), publish);
    accumulator.mergeHistory("slot-1", 1, history(wireDelta(1, 1, 2, "ab")), true, publish);

    expect(messages.map((message) => message.text)).toEqual(["abcd"]);
  });

  it("reconciles cumulative thought history with a newer live chunk", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };

    accumulator.ingest("slot-1", wireKindDelta("thought-message-delta", 1, 1, 3, "c"), publish);
    accumulator.mergeHistory(
      "slot-1",
      1,
      history(wireKindDelta("thought-message-delta", 1, 1, 2, "ab")),
      true,
      publish,
    );

    expect(messages.map((message) => message.text)).toEqual(["abc"]);
  });

  it("rejects a delayed live delta at the history revision", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };

    accumulator.mergeHistory("slot-1", 1, history(wireDelta(1, 1, 2, "ab")), true, publish);
    accumulator.ingest("slot-1", wireDelta(1, 1, 2, "b"), publish);

    expect(messages.map((message) => message.text)).toEqual(["ab"]);
  });

  it("appends a newer live delta after cumulative history", () => {
    const accumulator = new AgentPaneAccumulator((callback) => callback());
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };

    accumulator.mergeHistory("slot-1", 1, history(wireDelta(1, 1, 2, "ab")), true, publish);
    accumulator.ingest("slot-1", wireDelta(1, 1, 3, "c"), publish);

    expect(messages.map((message) => message.text)).toEqual(["abc"]);
  });

  // A cold load races the pane's own history read against the provider's replay, which arrives as live records
  // in the same generation. Whichever lands first, the whole conversation has to survive.
  it("keeps a provider replay that lands after an empty history read", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    accumulator.mergeHistory("slot-1", 1, [], true, publish);
    const replay = Array.from({ length: 25 }, (_, index) =>
      wireUpdate(1, index + 1, 1, `turn ${index + 1}`),
    );
    accumulator.ingestBatch("slot-1", replay, publish);
    for (const flush of scheduled) {
      flush();
    }

    expect(messages.map((message) => message.text)).toEqual(replay.map((message) => message.text));
  });

  it("keeps a provider replay the history read then reports as well", () => {
    const scheduled: Array<() => void> = [];
    const accumulator = new AgentPaneAccumulator((callback) => scheduled.push(callback));
    let messages: AgentPaneUpdate[] = [];
    const publish = (value: AgentPaneConversationRows): void => {
      messages = value.messages;
    };
    const replay = Array.from({ length: 25 }, (_, index) =>
      wireUpdate(1, index + 1, 1, `turn ${index + 1}`),
    );
    accumulator.ingestBatch("slot-1", replay, publish);
    for (const flush of scheduled) {
      flush();
    }
    accumulator.mergeHistory("slot-1", 1, history(...replay), true, publish);

    expect(messages.map((message) => message.text)).toEqual(replay.map((message) => message.text));
  });
});

function update(type: string, text: string): AgentPaneUpdate {
  return {
    type,
    providerId: "acp",
    turnId: "turn-1",
    itemId: "item-1",
    itemType: "commandExecution",
    text,
  };
}

function wireUpdate(
  generation: number,
  ordinal: number,
  revision: number,
  text: string,
): AgentPaneWireUpdate {
  return {
    ...update("item-completed", text),
    generation,
    ordinal,
    revision,
    textOffset: 0,
    textLength: text.length,
    itemId: `item-${ordinal}`,
  };
}

function wireDelta(
  generation: number,
  ordinal: number,
  revision: number,
  text: string,
): AgentPaneWireUpdate {
  return wireKindDelta("agent-message-delta", generation, ordinal, revision, text);
}

function wireKindDelta(
  type: string,
  generation: number,
  ordinal: number,
  revision: number,
  text: string,
): AgentPaneWireUpdate {
  return {
    ...wireUpdate(generation, ordinal, revision, text),
    type,
    itemId: "item-1",
  };
}

function history(...messages: AgentPaneWireUpdate[]): AgentPaneWireUpdate[] {
  return messages;
}
