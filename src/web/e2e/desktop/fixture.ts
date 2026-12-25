import { type ChildProcess, execFile, execFileSync, spawn } from "node:child_process";
import { once } from "node:events";
import { createWriteStream } from "node:fs";
import { cp, readFile, writeFile } from "node:fs/promises";
import { join, resolve } from "node:path";
import { finished } from "node:stream/promises";
import { promisify } from "node:util";
import { test as base, expect } from "@playwright/test";
import { makeTempDir, removeTempDir } from "../harness/temp-root";
import { killProcessTree, prepareFake } from "../harness/weavie-host";

type Desktop = {
  workspace: string;
  pid: number;
  exited: Promise<never>;
  /** Starts the app again with these paths, as a file manager does; rejects unless that launch exits cleanly. */
  launch: (...paths: string[]) => Promise<unknown>;
};
type DesktopApp = { bundle: string; exe: string; assets: string; documents: Map<string, string> };
const mac = process.platform === "darwin";
export const test = base.extend<
  {
    desktopDocument: "app" | "bridge";
    desktop: (driver: (workspace: string) => string) => Promise<Desktop>;
  },
  { desktopApp: DesktopApp }
>({
  // The published app is about 300 MB on Windows, so each worker copies it once, outside every test's budget.
  // Flake 2026-12-13: https://github.com/Kapps/weavie/actions/runs/49056015841
  desktopApp: [
    async ({ browserName: _browserName }, use) => {
      const platforms: Record<string, string> = { darwin: "Mac", win32: "Win", linux: "Linux" };
      const platform = platforms[process.platform];
      if (!platform) throw new Error(`Unsupported desktop platform: ${process.platform}`);
      const project = resolve(import.meta.dirname, `../../../Weavie.${platform}`);
      // The app under test is the published one CI ships: the .app bundle on macOS (its project pins the RID),
      // the publish output for this machine's RID elsewhere.
      const rid = mac
        ? []
        : [
            `-p:RuntimeIdentifier=${process.platform === "win32" ? "win" : "linux"}-${process.arch}`,
          ];
      const query = [
        "-p:Configuration=Release",
        ...rid,
        "-getProperty:TargetDir,PublishDir,AssemblyName",
      ];
      const result = execFileSync("dotnet", ["msbuild", project, ...query], { encoding: "utf8" });
      const properties = JSON.parse(result).Properties;
      const name = properties.AssemblyName;
      const source = mac
        ? join(properties.TargetDir, `${name}.app`)
        : resolve(project, properties.PublishDir.replaceAll("\\", "/"));
      const root = await makeTempDir("weavie-desktop-app-");
      try {
        const bundle = join(root, mac ? `${name}.app` : "app");
        await cp(source, bundle, { recursive: true, verbatimSymlinks: true });
        const assets = mac
          ? join(bundle, "Contents", "Resources", "wwwroot")
          : join(bundle, "wwwroot");
        const documents = new Map<string, string>();
        for (const file of ["index.html", "welcome.html"])
          documents.set(file, await readFile(join(assets, file), "utf8"));
        const exe = mac
          ? join(bundle, "Contents", "MacOS", name)
          : join(bundle, name + (process.platform === "win32" ? ".exe" : ""));
        await use({ bundle, exe, assets, documents });
      } finally {
        await removeTempDir(root);
      }
    },
    // 5 min: that run's starved runner took up to 86 s to copy and delete the app, and ran up to 2x slower at its start.
    { scope: "worker", timeout: 300_000 },
  ],
  desktopDocument: ["app", { option: true }],
  desktop: async ({ desktopApp, desktopDocument }, use, info) => {
    const fake = await prepareFake({
      fakeScript: null,
      workspaceSeed: null,
      inference: "disabled",
      automaticInference: false,
      setupCompleted: true,
      markdownView: "source",
      progressDisplay: "all",
      foldWorkflowStages: true,
      reviewScreensAhead: 2,
    });
    const logPath = info.outputPath("desktop.log");
    const log = createWriteStream(logPath);
    let proc: ChildProcess | null = null;
    let launch: Promise<Desktop> | null = null;
    try {
      const start = async (driver: (workspace: string) => string) => {
        const script = `<script>${driver(fake.workspace).replace(/<\/script/gi, "<\\/script")}</script>`;
        for (const [name, document] of desktopApp.documents) {
          const html =
            desktopDocument === "app"
              ? document
              : "<!doctype html><body><h1>Native bridge navigation test</h1></body>";
          await writeFile(
            join(desktopApp.assets, name),
            html.replace("</body>", `${script}</body>`),
          );
        }
        const signing = ["--force", "--sign", "-", "--preserve-metadata=entitlements"];
        if (mac) execFileSync("codesign", [...signing, desktopApp.bundle]);
        const recents = { version: 1, recents: [`${fake.workspace}.missing`, fake.workspace] };
        await writeFile(join(fake.home, ".weavie", "recents.json"), JSON.stringify(recents));
        const options = {
          cwd: fake.workspace,
          env: { ...process.env, ...fake.env, WEAVIE_WORKSPACE: `${fake.workspace}.missing` },
        };
        proc = spawn(desktopApp.exe, [], { ...options, stdio: ["ignore", "pipe", "pipe"] });
        for (const stream of [proc.stdout, proc.stderr]) stream?.pipe(log, { end: false });
        const exited = once(proc, "exit").then(([code, signal]): never => {
          throw new Error(`Desktop exited (${code ?? signal}); see desktop.log`);
        });
        void exited.catch(() => {});
        if (proc.pid === undefined) throw new Error("Desktop process failed to start");
        // Its temp folder differs from the running app's, as it does between a shell and the file manager.
        const env = { ...options.env, TMPDIR: fake.home };
        const launch = (...paths: string[]) =>
          promisify(execFile)(desktopApp.exe, paths, { ...options, env, timeout: 20_000 });
        return { workspace: fake.workspace, pid: proc.pid, exited, launch };
      };
      await use((driver) => {
        if (launch) throw new Error("A desktop fixture owns one application process");
        launch = start(driver);
        return launch;
      });
    } finally {
      try {
        await Promise.allSettled(launch ? [launch] : []);
        if (proc) {
          // An update test's app has quit by itself.
          if (proc.exitCode !== 0) await killProcessTree(proc);
          if (process.platform !== "win32")
            expect(proc.exitCode, `Desktop exited via ${proc.signalCode ?? "exit code"}`).toBe(0);
        }
      } finally {
        log.end();
        try {
          await finished(log);
          await info.attach("desktop.log", { path: logPath });
        } finally {
          await fake.cleanup();
        }
      }
    }
  },
});
