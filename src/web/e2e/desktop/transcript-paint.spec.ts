import { expect } from "@playwright/test";
import { test } from "./fixture";
import { paintedBelow, windowEvent, withServer } from "./page";

// WebKit can leave layers behind while layout stays right, so only the painted screen shows it.
test("a change in the transcript's reserved height moves nothing on screen", async ({
  desktop,
}, info) => {
  test.skip(process.platform !== "linux", "Reads the painted screen through X.");
  // Everything on screen after the marker, for each change.
  const shots: Buffer[] = [];
  const done = Promise.withResolvers<void>();
  await withServer(
    async (req, res) => {
      shots.push(await paintedBelow(req.url!.slice(1), info));
      res.end();
      if (shots.length === 6) done.resolve();
    },
    async (origin) => {
      const app = await desktop(
        (workspace) => `
        if (self === top) addEventListener('load', async () => {
          if (location.pathname === '/welcome.html') {
            ${windowEvent("menu", `{action: 'open-recent', key: ${JSON.stringify(workspace)}}`)}
            return;
          }
          const rows = Array.from({ length: 30 }, (_, index) =>
            '<div class="agent-virtual-row agent-row" style="height:90px;border-top:9px solid hsl(' + index * 12 +
            ' 60% 40%)"><div style="top:0;height:30px;background:hsl(' + index * 12 + ' 60% 70%);position:' +
            (index % 2 ? 'relative' : 'sticky') + '"></div></div>');
          document.body.insertAdjacentHTML('beforeend',
            '<div style="position:fixed;inset:0;z-index:2147483647;display:flex;flex-direction:column">' +
            '<div style="height:8px"></div><section class="agent-body-wrap">' +
            // The scrollbar rightly follows the height.
            '<div class="agent-body agent-transcript-scroller" style="scrollbar-width:none">' +
            '<div class="agent-transcript-extent"><div class="agent-transcript">' + rows.join('') +
            '</div></div></div></section></div>');
          const [strip, frame] = document.body.lastElementChild.children;
          const scroller = frame.firstElementChild;
          const extent = scroller.firstElementChild;
          const height = extent.offsetHeight;
          scroller.scrollTop = -700;
          for (let change = 0; change < 6; change++) {
            extent.style.minHeight = height + (change % 2 ? 0 : 106) + 'px';
            const color = change % 2 ? '00ff01' : 'ff0001';
            strip.style.background = '#' + color;
            await fetch(${JSON.stringify(origin)} + '/' + color);
          }
        });
      `,
      );
      await Promise.race([done.promise, app.exited]);
    },
  );
  expect(shots.map((shot) => shot.equals(shots[0]!))).toEqual(Array(6).fill(true));
});
