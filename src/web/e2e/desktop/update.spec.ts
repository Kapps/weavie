import { execFileSync, spawnSync } from "node:child_process";
import { createHash } from "node:crypto";
import { once } from "node:events";
import { existsSync } from "node:fs";
import { mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { basename, dirname, join } from "node:path";
import { expect } from "@playwright/test";
import { makeTempDir, removeTempDir } from "../harness/temp-root";
import { test } from "./fixture";

const windows = process.platform === "win32";
const mac = process.platform === "darwin";
const rid = mac ? "osx-arm64" : windows ? "win-x64" : "linux-x64";
const archiveName = `weavie-${rid}.${mac || windows ? "zip" : "tar.gz"}`;

// Packs the running copy plus one file as a newer build, the way release.yml packs each platform.
async function packNewBuild(bundle: string, scratch: string): Promise<Buffer> {
  const added = join(scratch, "added");
  const archive = join(scratch, archiveName);
  await mkdir(added);
  await writeFile(join(added, "new-build.txt"), "");
  if (mac) {
    execFileSync("ditto", [bundle, join(added, basename(bundle))]);
    execFileSync("ditto", ["-c", "-k", "--sequesterRsrc", added, archive]);
  } else {
    const shipped = (await readFile(join(bundle, "weavie-files.txt"), "utf8")).split("\n");
    const tar = windows ? `${process.env.SystemRoot}\\System32\\tar.exe` : "tar";
    execFileSync(tar, ["-acf", archive, "-C", bundle, ...shipped, "-C", added, "new-build.txt"]);
  }
  return readFile(archive);
}

async function stopEveryCopy(bundle: string): Promise<void> {
  if (windows) {
    const stop = `Get-Process | Where-Object Path -like '${bundle}\\*' | Stop-Process -Force -PassThru | Wait-Process`;
    execFileSync("powershell", ["-NoProfile", "-Command", stop]);
  } else {
    spawnSync("pkill", ["-f", bundle]);
    await expect.poll(() => spawnSync("pgrep", ["-f", bundle]).status).toBe(1);
  }
}

test("Restart to Update replaces the app and starts the new build", async ({
  desktop,
  desktopApp: { bundle },
}) => {
  // Packing and unpacking the 300 MB Windows app dominates.
  test.setTimeout(300_000);
  const scratch = await makeTempDir("weavie-update-");
  const root = mac ? dirname(bundle) : bundle;
  const reports: string[] = [];
  const updated = Promise.withResolvers<void>();
  let packed: Promise<Buffer> | null = null;
  const server = createServer(async (req, res) => {
    const origin = `http://${req.headers.host}`;
    const path = decodeURIComponent(req.url!);
    // The app is up and its files are settled once it first asks.
    const pack = () => (packed ??= packNewBuild(bundle, scratch));
    res.setHeader("Access-Control-Allow-Origin", "*");
    if (path.startsWith("/releases?")) {
      const asset = (id: number, name: string) => ({
        id,
        name,
        browser_download_url: `${origin}/${name}`,
      });
      const assets = [asset(1, archiveName), asset(2, "weavie-attestation.json")];
      res.end(JSON.stringify([{ tag_name: "v0.1.1", draft: false, prerelease: false, assets }]));
    } else if (path === "/weavie-attestation.json") {
      const statement = {
        predicateType: "https://github.com/Kapps/weavie/release-plan/v1",
        subject: [
          {
            name: archiveName,
            digest: {
              sha256: createHash("sha256")
                .update(await pack())
                .digest("hex"),
            },
          },
        ],
        predicate: { build: 1, version: "0.1.1", channel: "stable" },
      };
      const fixtures = join(import.meta.dirname, "../../../../tests/Weavie.Hosting.Tests/Fixtures");
      const signed = JSON.parse(
        await readFile(join(fixtures, "DesktopUpdate/attestation.json"), "utf8"),
      );
      signed.dsseEnvelope.payload = Buffer.from(JSON.stringify(statement)).toString("base64");
      res.end(JSON.stringify(signed));
    } else if (path === `/${archiveName}`) {
      res.end(await pack());
    } else {
      reports.push(path.slice(1));
      if (path === "/updated") updated.resolve();
      if (path.startsWith("/failed")) updated.reject(new Error(path));
      res.end();
    }
  });
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  const origin = `http://127.0.0.1:${(server.address() as { port: number }).port}`;
  process.env.WEAVIE_FAKE_UPDATES = origin;
  try {
    await writeFile(join(root, "mine.txt"), "the user's");
    if (!mac) {
      const shipped = (await readdir(bundle)).filter((name) => name !== "mine.txt");
      await writeFile(
        join(bundle, "weavie-files.txt"),
        [...shipped, "weavie-files.txt"].join("\n"),
      );
    }
    await desktop(
      (workspace) => `
      if (self === top) addEventListener('load', async () => {
        const report = message => fetch(${JSON.stringify(origin)} + '/' + encodeURIComponent(message));
        const until = async test => { let found; while (!(found = test())) await new Promise(resolve => setTimeout(resolve, 20)); return found; };
        const button = (scope, label) => until(() => [...document.querySelectorAll(scope + ' button')].find(b => b.textContent.includes(label)));
        try {
          const status = await until(() => document.querySelector('.desktop-update'));
          if (location.pathname === '/welcome.html') {
            window.__weaviePostMessage(JSON.stringify({
              scope: 'host', session: null, kind: 'event', requestId: null, feature: 'window', name: 'menu', error: null,
              payload: { action: 'open-recent', path: ${JSON.stringify(workspace)} }
            }));
            return;
          }
          const outcome = await until(() => /Weavie (updated to|couldn't install) 0\\.1\\.1\\.1.*/.exec(document.body.textContent)
            ?? (status.title.endsWith('Update ready') ? ['ready'] : null));
          if (outcome[0] !== 'ready') return report(outcome[1] === 'updated to' ? 'updated' : 'failed: ' + outcome[0]);
          status.focus();
          status.click();
          await until(() => document.activeElement.matches('.desktop-update-card'));
          document.activeElement.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
          await until(() => document.activeElement === status && !document.querySelector('.desktop-update-card'));
          await until(() => document.querySelector('.editor[data-ready="true"]') && !document.querySelector('#splash'));
          status.click();
          const restart = await button('.desktop-update-card', 'Restart to Update');
          const middle = element => { const box = element.getBoundingClientRect(); return (box.top + box.bottom) / 2; };
          const level = scope => new Set([...document.querySelectorAll(scope)].map(middle)).size === 1;
          if (!level('.titlebar .tb-ctl .ui-icon > *')) throw new Error('the title bar icons are not level');
          if (!level('.desktop-update-card .confirm-actions button')) throw new Error('the card actions are not in one row');
          restart.click();
          // The workspace's own terminal is open, so the restart names it and waits.
          await until(() => document.querySelector('.confirm-dialog')?.textContent.includes('terminal open'));
          const confirm = await button('.confirm-dialog', 'Restart Now');
          await report('restarting');
          confirm.click();
        } catch (error) { await report('failed: ' + error); }
      });
    `,
    );
    await updated.promise;
    expect(reports).toEqual(["restarting", "updated"]);
    expect(existsSync(join(root, "new-build.txt"))).toBe(true);
    expect(await readFile(join(root, "mine.txt"), "utf8")).toBe("the user's");
    const work = join(root, mac ? `.${basename(bundle)}-update` : ".weavie-update");
    expect(existsSync(work)).toBe(true);
    await expect.poll(() => existsSync(join(work, "old"))).toBe(false);
  } finally {
    delete process.env.WEAVIE_FAKE_UPDATES;
    await stopEveryCopy(bundle);
    server.closeAllConnections();
    server.close();
    await removeTempDir(scratch);
  }
});
