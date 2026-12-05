import { beforeEach, expect, test, vi } from "vitest";
import { type SwipeSide, trackSidewaysDrag } from "./sideways-drag";

vi.stubGlobal("window", { innerWidth: 390 });

let log: string[];
let refuse: SwipeSide | null;
const tracker = () =>
  trackSidewaysDrag({
    start(side) {
      log.push(`start ${side}`);
      return side !== refuse;
    },
    move: (travel) => log.push(`move ${travel}`),
    end: (commit) => log.push(commit ? "commit" : "cancel"),
  });
beforeEach(() => {
  log = [];
  refuse = null;
});

test("a drag sets off after the intent distance and commits past the commit distance", () => {
  const drag = tracker();
  drag.down({ x: 200, y: 100 });
  expect(drag.move({ x: 192, y: 100 }, true, true)).toBe(false);
  expect(drag.move({ x: 180, y: 102 }, true, true)).toBe(true);
  drag.up({ x: 150, y: 104 });
  expect(log).toEqual(["start 1", "move 20", "move 50", "commit"]);
});

test("a drag keeps its side: travel back past the start is none, and its release cancels", () => {
  const drag = tracker();
  drag.down({ x: 200, y: 100 });
  drag.move({ x: 230, y: 100 }, true, true);
  drag.move({ x: 150, y: 100 }, true, true);
  drag.up({ x: 150, y: 100 });
  expect(log).toEqual(["start -1", "move 30", "move 0", "move 0", "cancel"]);
});

test("a release starts no drag: only a move does", () => {
  const drag = tracker();
  drag.down({ x: 200, y: 100 });
  drag.up({ x: 300, y: 100 });
  expect(log).toEqual([]);
});

test("a drag that sets off vertically, or toward a refused side, never starts", () => {
  const drag = tracker();
  drag.down({ x: 200, y: 100 });
  expect(drag.move({ x: 190, y: 120 }, true, true)).toBe(false);
  expect(drag.move({ x: 100, y: 120 }, true, true)).toBe(false);
  drag.up({ x: 100, y: 120 });
  refuse = 1;
  drag.down({ x: 200, y: 100 });
  expect(drag.move({ x: 100, y: 100 }, true, true)).toBe(false);
  expect(log).toEqual(["start 1"]);
});

test("a release that ends more vertical than sideways cancels", () => {
  const drag = tracker();
  drag.down({ x: 200, y: 100 });
  drag.move({ x: 180, y: 100 }, true, true);
  drag.up({ x: 140, y: 160 });
  expect(log.at(-1)).toBe("cancel");
});

test("a second finger, a scroll, a new press and a cancel each end a started drag once", () => {
  const drag = tracker();
  for (const end of [
    () => drag.move({ x: 100, y: 100 }, false, true),
    () => drag.move({ x: 100, y: 100 }, true, false),
    () => drag.down(null),
    drag.cancel,
  ]) {
    log = [];
    drag.down({ x: 200, y: 100 });
    drag.move({ x: 150, y: 100 }, true, true);
    end();
    drag.up({ x: 100, y: 100 });
    expect(log).toEqual(["start 1", "move 50", "cancel"]);
  }
});

test("a move the browser scrolls with is waited out before the drag sets off, and ends it from then on", () => {
  const drag = tracker();
  drag.down({ x: 200, y: 100 });
  expect(drag.move({ x: 195, y: 100 }, true, false)).toBe(false);
  expect(drag.move({ x: 150, y: 100 }, true, true)).toBe(true);
  drag.down({ x: 200, y: 100 });
  expect(drag.move({ x: 150, y: 100 }, true, false)).toBe(false);
  expect(drag.move({ x: 100, y: 100 }, true, true)).toBe(false);
  expect(log).toEqual(["start 1", "move 50", "cancel"]);
});

test("a press in the strip the browser navigates history from starts nothing", () => {
  const drag = tracker();
  for (const x of [12, 380]) {
    drag.down({ x, y: 100 });
    drag.move({ x: 195, y: 100 }, true, true);
    drag.up({ x: 195, y: 100 });
  }
  expect(log).toEqual([]);
});
