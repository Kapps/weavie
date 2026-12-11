import { type ChildProcess, spawn } from "node:child_process";
import { existsSync, readFileSync } from "node:fs";
import { mkdir, rm, writeFile } from "node:fs/promises";
import { Agent, get as httpGet, type OutgoingHttpHeaders } from "node:http";
import { delimiter, join } from "node:path";
import { expect, type Page } from "@playwright/test";
import { waitForWorkspace } from "../capture-workspace.mjs";
import {
  type FakeInference,
  type FakeStep,
  writeFakeClaudeWrapper,
  writeFakeScript,
  writeTestProgramWrapper,
} from "./fake-claude";
import { createGitWorkspace, createPrWorkspace } from "./git-workspace";
import { makeTempDir } from "./temp-root";
import { fakeAcpProgram, headlessProgram, programExists } from "./test-programs";

export function headlessBuilt(): boolean {
  return programExists(headlessProgram);
}

export interface WeavieHost {
  readonly url: string;
  readonly token: string;
  readonly workspace: string;
  /** The isolated HOME the host runs under (WEAVIE_ROOT lives at `<home>/.weavie`). */
  readonly home: string;
  /** Everything the host has written to stdout so far (status lines). */
  log(): string;
  /** The fake claude's markers (its MCP/hook activity), or "" when no script ran. */
  fakeLog(): string;
  stop(): Promise<void>;
}

export interface HeadlessHost extends WeavieHost {
  /** Restart the actual host process while retaining its isolated HOME and workspace. */
  restart(): Promise<void>;
}

/** Restarts the host as a new process and signs the page back in to it. */
export async function restartAndReconnect(page: Page, weavie: HeadlessHost): Promise<void> {
  await page.goto("about:blank");
  await weavie.restart();
  const connect = await page.request.post(weavie.url, {
    form: { token: weavie.token },
    maxRedirects: 0,
  });
  expect(connect.status()).toBe(302);
  await page.goto(weavie.url);
}

export interface WorkspaceSeed {
  run(workspace: string, host: Pick<FakeScaffold, "home" | "env">): Promise<void>;
}

export interface LaunchOptions {
  workspaceSeed: WorkspaceSeed | null;
  fakeScript: FakeStep[] | null;
  inference: FakeInference;
  automaticInference: boolean;
  // Seeds settings.toml with gettingStarted.completed so the first-run setup doesn't open over the journey.
  setupCompleted: boolean;
  /** The seeded `editor.markdownView`. */
  markdownView: "preview" | "source";
  /** The seeded `agent.progressDisplay`. */
  progressDisplay: "all" | "folded";
  /** The seeded `agent.foldWorkflowStages`. */
  foldWorkflowStages: boolean;
  /** The seeded `editor.reviewScreensAhead`. */
  reviewScreensAhead: number;
  /** Remote agents the host starts registered with, as a native app that has added a runner. */
  remoteAgents?: { name: string; url: string; token: string }[];
  // When true, the workspace is a PR scenario (base + head branches off a local "origin") and the host's PR
  // provider is stubbed (WEAVIE_FAKE_PRS) with the canned PR pointing at the head branch — the Open-PR journey.
  pr?: boolean;
  // A canned Notion doc; when set, the host's source connector is stubbed (WEAVIE_FAKE_NOTION) so a
  // notion.so/notion.site open-target fetches + renders it deterministically (see the fixtures option).
  notionDoc?: {
    title: string;
    markdown: string;
    editedTime?: string;
    truncated?: boolean;
    rejectEdits?: boolean;
    holdFetchAt?: number;
    holdEdit?: boolean;
  };
}

// Removes a directory a now-dead host tree used. Windows releases a dead process's file handles asynchronously,
// so an immediate rm can race them with EBUSY; the bounded retry covers that.
export function removeHostTree(path: string): Promise<void> {
  return rm(path, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
}

// POSIX hosts dispose their owned children on SIGINT; Windows uses taskkill /T.
// Completion requires the root to exit and its inherited output pipes to close before deleting its files.
export function killProcessTree(proc: ChildProcess): Promise<void> {
  const pid = proc.pid;
  if (pid === undefined) {
    return Promise.resolve();
  }
  if (process.platform === "win32") {
    if (proc.exitCode !== null || proc.signalCode !== null) {
      return Promise.reject(
        new Error(`process tree root ${pid} exited before Windows tree shutdown`),
      );
    }
    return new Promise((resolve, reject) => {
      let settled = false;
      const settle = (action: () => void): void => {
        if (!settled) {
          settled = true;
          action();
        }
      };
      // `close` (the root's stdio pipes all shut) is the only reliable proof the tree is gone — taskkill's
      // own exit code is not: `/T` returns non-zero (e.g. 255) merely because a descendant self-exited before
      // it got there, while the root is dying and `close` is a beat behind.
      proc.once("close", () => settle(resolve));
      const taskkill = spawn("taskkill", ["/pid", String(pid), "/T", "/F"], { stdio: "ignore" });
      taskkill.once("exit", (code) => {
        // The kill attempt is done; `close` follows within a beat if the tree died. Bound the wait so a
        // genuinely surviving tree fails teardown loudly instead of hanging it forever.
        setTimeout(() => {
          settle(() =>
            reject(new Error(`process tree ${pid} survived taskkill (exit ${code ?? -1})`)),
          );
        }, 5000).unref();
      });
      taskkill.once("error", (error) => settle(() => reject(error)));
    });
  }
  const exited = proc.exitCode !== null || proc.signalCode !== null;
  if (exited && proc.stdout?.closed !== false && proc.stderr?.closed !== false) {
    return Promise.resolve();
  }
  return new Promise((resolve, reject) => {
    const onClose = (): void => {
      proc.off("error", onError);
      resolve();
    };
    const onError = (error: Error): void => {
      proc.off("close", onClose);
      reject(error);
    };
    proc.once("close", onClose);
    proc.once("error", onError);
    if (!exited) proc.kill("SIGINT");
  });
}

// A drained GET over a caller-owned keep-alive agent: draining returns the socket to the pool so the next
// poll reuses it instead of opening a fresh loopback connection that leaks into Windows TIME_WAIT (#206).
export function getOverAgent(
  url: string,
  agent: Agent,
  headers: OutgoingHttpHeaders,
): Promise<{ status: number; body: string }> {
  return new Promise((resolve, reject) => {
    const req = httpGet(url, { agent, headers }, (res) => {
      let body = "";
      res.setEncoding("utf8");
      res.on("data", (chunk) => {
        body += chunk;
      });
      res.on("end", () => resolve({ status: res.statusCode ?? 0, body }));
      res.on("error", reject);
    });
    req.on("error", reject);
  });
}

// Polls the host URL until it answers (any HTTP status), so callers connect only once the listener accepts.
export async function waitForHttp(
  url: string,
  getLog: () => string,
  timeoutMs: number,
): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  const agent = new Agent({ keepAlive: true, maxSockets: 1 });
  try {
    for (;;) {
      try {
        await getOverAgent(url, agent, {});
        return;
      } catch {
        if (Date.now() > deadline) {
          throw new Error(`host never answered ${url}:\n${getLog()}`);
        }
        await new Promise((resolve) => setTimeout(resolve, 100));
      }
    }
  } finally {
    agent.destroy();
  }
}

// Shared per-test scaffolding both transports need: an isolated HOME, a throwaway git workspace, both agent
// runtimes stubbed at their process seams, and the optional fake-Claude script + its readable log.
export interface FakeScaffold {
  home: string;
  workspace: string;
  env: NodeJS.ProcessEnv;
  fakeLog: () => string;
  cleanup: () => Promise<void>;
}

export async function prepareFake(options: LaunchOptions): Promise<FakeScaffold> {
  // One directory owns the test's HOME, workspace, and PR origin, so a single removal cleans all of them.
  const root = await makeTempDir("weavie-e2e-");
  const home = join(root, "home");
  await mkdir(home);
  const pr = options.pr ? await createPrWorkspace(root) : null;
  const workspace = pr?.dir ?? (await createGitWorkspace(root));
  const wrapper = await writeFakeClaudeWrapper(home);
  const fakeBin = join(home, "bin");
  await mkdir(fakeBin);
  const fakeLspName = process.platform === "win32" ? "csharp-ls.cmd" : "csharp-ls";
  await writeTestProgramWrapper(fakeBin, fakeLspName, fakeAcpProgram, ["lsp"]);
  if (process.platform !== "win32") {
    const profile = `export PATH=${JSON.stringify(fakeBin)}:$PATH\n`;
    await Promise.all(
      [".bash_profile", ".zprofile", ".zshrc"].map((name) => writeFile(join(home, name), profile)),
    );
  }
  const fakeLogPath = join(home, "fake-claude.log");
  const weavieRoot = join(home, ".weavie");
  await mkdir(join(weavieRoot, "acp"), { recursive: true });
  // Most journeys drive Monaco on the seeded README.md, so they pin source; preview specs opt back in.
  // Most journeys assert on a turn's own rows, so they show every one; the work-line specs opt back in.
  await writeFile(
    join(weavieRoot, "settings.toml"),
    `[agent]\nprogressDisplay = "${options.progressDisplay}"\nfoldWorkflowStages = ${options.foldWorkflowStages}\n[editor]\nmarkdownView = "${options.markdownView}"\nreviewScreensAhead = ${options.reviewScreensAhead}\n${options.setupCompleted ? "[gettingStarted]\ncompleted = true\n" : ""}`,
  );
  if (options.remoteAgents) {
    await writeFile(
      join(weavieRoot, "remote-agents.json"),
      JSON.stringify({ version: 1, agents: options.remoteAgents }),
    );
  }
  // Journeys find sessions by their rail chips, so the host starts with the session panel unpinned.
  await writeFile(
    join(weavieRoot, "rail-state.json"),
    JSON.stringify({ version: 2, panelPinned: false }),
  );
  await writeFile(
    join(weavieRoot, "acp", "custom.json"),
    JSON.stringify({
      version: 1,
      agents: [
        {
          id: "fake-acp",
          name: "Fake ACP",
          command: fakeAcpProgram.command,
          args: [...fakeAcpProgram.args],
          env: {},
        },
      ],
    }),
  );
  const env: NodeJS.ProcessEnv = {
    HOME: home,
    PATH: `${fakeBin}${delimiter}${process.env.PATH ?? ""}`,
    // Isolate Weavie's and Claude's on-disk config away from the developer's real home. $HOME alone doesn't do
    // this on Windows (the user-profile known folder ignores it), so pin the two roots explicitly: WEAVIE_ROOT
    // for ~/.weavie (settings, worktrees) and CLAUDE_CONFIG_DIR for ~/.claude (the IDE lock). Without it a run
    // reads real settings (e.g. agent.allowAllPermissions) and writes real config — non-deterministic and polluting.
    WEAVIE_ROOT: weavieRoot,
    CLAUDE_CONFIG_DIR: join(home, ".claude"),
    // The fake ACP agent reads its startup model here. Use its own catalog inside the fixture.
    CODEX_CONFIG: "{}",
    WEAVIE_CLAUDE_PATH: wrapper,
    WEAVIE_CLAUDE_RESUMESESSION: "false",
    WEAVIE_FAKE_CLAUDE_INFERENCE: options.inference,
    // The host stops its agents with SIGKILL, which strands a .NET fake's runtime IPC files in the system temp.
    DOTNET_EnableDiagnostics: "0",
  };
  if (options.automaticInference) {
    env.WEAVIE_INFERENCE_ENABLED = "true";
    env.WEAVIE_INFERENCE_ALLOWAUTOMATIC = "true";
  }
  if (options.fakeScript) {
    env.WEAVIE_FAKE_CLAUDE_SCRIPT = await writeFakeScript(home, options.fakeScript);
    env.WEAVIE_FAKE_CLAUDE_LOG = fakeLogPath;
  }
  if (pr) {
    const prsPath = join(home, "fake-prs.json");
    await writeFile(
      prsPath,
      JSON.stringify({
        prs: pr.prs,
        threads: pr.threads,
        viewer: pr.viewer,
        viewerAvatarUrl: pr.viewerAvatarUrl,
        attachments: pr.attachments,
      }),
    );
    env.WEAVIE_FAKE_PRS = prsPath;
  }
  if (options.notionDoc) {
    const notionPath = join(home, "fake-notion.json");
    await writeFile(notionPath, JSON.stringify(options.notionDoc));
    env.WEAVIE_FAKE_NOTION = notionPath;
  }
  const scaffold: FakeScaffold = {
    home,
    workspace,
    env,
    fakeLog: () => (existsSync(fakeLogPath) ? readFileSync(fakeLogPath, "utf8") : ""),
    cleanup: () => removeHostTree(root),
  };
  try {
    if (options.workspaceSeed !== null) await options.workspaceSeed.run(workspace, scaffold);
    return scaffold;
  } catch (error) {
    await scaffold.cleanup();
    throw error;
  }
}

// Boots a real Weavie.Headless over the scaffold (browser → WSS → Weavie.Headless). Returns once the host
// reports — and actually accepts on — the port it bound.
export async function launchHeadless(options: LaunchOptions): Promise<HeadlessHost> {
  const fake = await prepareFake(options);
  const env: NodeJS.ProcessEnv = {
    ...process.env,
    ...fake.env,
    // Port 0: the OS assigns a free port at bind, so parallel workers can never race each other for one.
    WEAVIE_SERVE_PORT: "0",
    WEAVIE_SERVE_WORKSPACE: fake.workspace,
  };

  let log = "";
  const start = async () => {
    const proc = spawn(headlessProgram.command, headlessProgram.args, {
      env,
      stdio: ["ignore", "pipe", "pipe"],
    });
    proc.stdout?.on("data", (chunk: Buffer) => {
      log += chunk.toString("utf8");
    });
    proc.stderr?.on("data", (chunk: Buffer) => {
      log += chunk.toString("utf8");
    });
    try {
      const { pageUrl, token } = await waitForWorkspace(proc, 40_000);
      return { proc, token, url: pageUrl };
    } catch (error) {
      await killProcessTree(proc);
      throw error;
    }
  };
  let running = await start();

  return {
    get url() {
      return running.url;
    },
    get token() {
      return running.token;
    },
    workspace: fake.workspace,
    home: fake.home,
    log: () => log,
    fakeLog: fake.fakeLog,
    async restart() {
      await killProcessTree(running.proc);
      running = await start();
    },
    async stop() {
      await killProcessTree(running.proc);
      await fake.cleanup();
    },
  };
}
