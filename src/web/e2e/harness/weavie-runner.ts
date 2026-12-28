import { type ChildProcess, spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { mkdir, mkdtemp, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { waitForOutputLines } from "./process-output.mjs";
import { removeTempDir } from "./temp-root";
import { headlessProgram, programExists, runnerProgram } from "./test-programs";
import { killProcessTree, type LaunchOptions, prepareFake, type WeavieHost } from "./weavie-host";

export function runnerBuilt(): boolean {
  return programExists(runnerProgram);
}

export async function launchRunner(options: LaunchOptions): Promise<WeavieHost> {
  const fake = await prepareFake(options);
  // The runner stops its worker with SIGKILL, stranding the worker's hook pipe in the temp path, so the runner
  // gets a temp dir this launch removes. Short and unresolved: macOS caps a Unix socket path at 104 bytes.
  const temp = await mkdtemp(join(tmpdir(), "wv-"));
  const cleanup = async (): Promise<void> => {
    try {
      await fake.cleanup();
    } finally {
      await removeTempDir(temp);
    }
  };
  const tempEnv = process.platform === "win32" ? { TMP: temp, TEMP: temp } : { TMPDIR: temp };
  const runnerToken = randomBytes(16).toString("hex");
  const credentials = join(fake.home, ".weavie", "credentials");
  await mkdir(credentials, { recursive: true });
  await writeFile(join(credentials, "runner.key"), runnerToken);

  let log = "";
  const proc: ChildProcess = spawn(
    runnerProgram.command,
    [
      ...runnerProgram.args,
      "--headless",
      headlessProgram.target,
      "--port",
      "0",
      "--bind",
      "127.0.0.1",
    ],
    { env: { ...process.env, ...fake.env, ...tempEnv }, stdio: ["ignore", "pipe", "pipe"] },
  );
  const collect = (chunk: Buffer) => {
    log += chunk.toString("utf8");
  };
  proc.stdout?.on("data", collect);
  proc.stderr?.on("data", collect);

  let url: string;
  try {
    // Port 0 makes the listener allocation race-free; the ready line reports the chosen port.
    [url] = await waitForOutputLines(proc, [/\[weavie-runner\] address:\s+(http:\/\/\S+)/], 12_000);
  } catch (error) {
    await killProcessTree(proc);
    await cleanup();
    throw error;
  }

  return {
    url,
    token: runnerToken,
    signInToken: runnerToken,
    workspace: fake.workspace,
    home: fake.home,
    log: () => log,
    fakeLog: fake.fakeLog,
    async stop() {
      // The runner owns the worker and its agent/shell/LSP descendants, so teardown must kill the whole tree.
      await killProcessTree(proc);
      await cleanup();
    },
  };
}

/** Opens `folder` on the runner, as a window's folder list does, and returns its page address and bridge token. */
export async function openOnRunner(
  runner: WeavieHost,
  folder: string,
): Promise<{ url: string; token: string }> {
  const response = await fetch(new URL("/workspaces/open", runner.url), {
    method: "POST",
    headers: { Authorization: `Bearer ${runner.token}`, "Content-Type": "application/json" },
    body: JSON.stringify({ folder }),
    // Sized to fit inside Playwright's 30s test timeout: a stalled worker must fail here.
    signal: AbortSignal.timeout(14_000),
  }).catch((error) => {
    throw new Error(`the runner did not open ${folder} (${error}):\n${runner.log()}`);
  });
  if (!response.ok) {
    throw new Error(`the runner could not open ${folder} (${response.status}):\n${runner.log()}`);
  }
  const { path, token } = (await response.json()) as { path: string; token: string };
  return { url: new URL(path, runner.url).href, token };
}

/**
 * Boots Weavie.Runner and opens the scaffold's folder on it, so the browser reaches a worker through the runner. The
 * worker runs locally, so a \@cross test's on-disk assertions still see the same workspace folder.
 */
export async function launchRemote(options: LaunchOptions): Promise<WeavieHost> {
  const runner = await launchRunner(options);
  try {
    return { ...runner, ...(await openOnRunner(runner, runner.workspace)) };
  } catch (error) {
    await runner.stop();
    throw error;
  }
}
