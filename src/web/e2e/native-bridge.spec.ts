import { existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { expect } from "@playwright/test";
import type { HomeHello, HostHello } from "../src/messaging/host-connection";
import { test } from "./harness/network-fixtures";
import { MOCK_AGENT_DEFAULTS, MOCK_DEVICE_SETTINGS, MockHost, mockSession } from "./mock-host";

const distDir = join(dirname(fileURLToPath(import.meta.url)), "..", "dist");

test.beforeAll(() => {
  if (!existsSync(join(distDir, "index.html"))) {
    throw new Error(`built app not found at ${distDir}; run \`pnpm run build\` first`);
  }
});

test.describe("native in-process bridge contract", () => {
  let host: MockHost;

  test.beforeEach(async () => {
    host = await MockHost.start({ distDir });
  });

  test.afterEach(async () => {
    await host.close();
  });

  test("round-trips the same host and exact-session envelopes as WebSocket", async ({ page }) => {
    const session = {
      ...mockSession("cx", "acp", "acp"),
      address: { slot: "cx", incarnation: "cx-incarnation" },
    };
    host.setSessions([session]);
    host.setAgentHistory(session.address, {
      generation: 0,
      batchSize: 64,
      messages: [
        {
          type: "item-completed",
          providerId: "acp",
          itemId: "answer",
          itemType: "agentMessage",
          status: "completed",
          text: "restored-from-history",
        },
      ],
    });
    const settings = { agentDefaults: MOCK_AGENT_DEFAULTS, deviceSettings: MOCK_DEVICE_SETTINGS };
    await page.addInitScript(
      (defaults: Pick<HostHello, "agentDefaults"> & Pick<HomeHello, "deviceSettings">) => {
        window.__WEAVIE_ADDRESS__ = "./";
        interface Address {
          slot: string;
          incarnation: string;
        }
        interface Envelope {
          scope: "host" | "session";
          session: Address | null;
          kind: "event" | "request" | "response" | "cancel";
          requestId: string | null;
          feature: string;
          name: string;
          payload: unknown;
          error: string | null;
        }

        const address = { slot: "cx", incarnation: "cx-incarnation" };
        const sent: string[] = [];
        (window as unknown as { __weavieSent: string[] }).__weavieSent = sent;
        const push = (message: Envelope): void => {
          const raw = JSON.stringify(message);
          window.__weavieReceive?.(raw);
        };
        const event = (
          scope: "host" | "session",
          session: Address | null,
          feature: string,
          name: string,
          payload: unknown,
        ): Envelope => ({
          scope,
          session,
          kind: "event",
          requestId: null,
          feature,
          name,
          payload,
          error: null,
        });
        const respond = (request: Envelope, payload: unknown): void =>
          push({
            ...request,
            kind: "response",
            payload,
            error: null,
          });
        const send = (json: string): void => {
          sent.push(json);
          let message: Envelope;
          try {
            message = JSON.parse(json) as Envelope;
          } catch {
            return;
          }
          if (
            message.kind === "request" &&
            message.scope === "host" &&
            message.feature === "connection" &&
            message.name === "hello"
          ) {
            respond(message, {
              device: { id: "native-device", name: "native-host" },
              hostIncarnation: "native-host",
              buildNumber: "test",
              sessions: [
                {
                  id: "cx",
                  label: "acp",
                  title: "acp",
                  branch: "acp",
                  branchTitle: "acp",
                  address,
                  loaded: true,
                  providerId: "acp",
                  agentSurface: "structured",
                  agentInputProtocol: 2,
                  status: "idle",
                  lastActiveAt: null,
                  unseen: false,
                  reloadRequired: null,
                  external: false,
                  repo: "/workspace",
                  repoLabel: "workspace",
                },
              ],
              layout: {
                root: { type: "pane", id: "p_agent", kind: "terminal:claude" },
                focused: "p_agent",
              },
              home: {
                remoteAgents: [],
                rail: {
                  lastLocation: "local",
                  selected: null,
                  panelPinned: false,
                  panelWidth: 300,
                  parkedCollapsed: true,
                  fullscreenWidth: 1200,
                  peekWidth: 0,
                },
                search: {
                  options: {
                    caseSensitive: false,
                    wholeWord: false,
                    regex: false,
                    excludeGitignored: true,
                    include: "",
                    exclude: "",
                  },
                  recentTerms: [],
                },
                reviewOverview: { collapsed: [] },
                deviceSettings: defaults.deviceSettings,
                workspace: { machine: null, switches: false },
              },
              repos: [],
              knownRepos: [{ repo: "/workspace", label: "workspace" }],
              sourceLinkHosts: [],
              agentDefaults: defaults.agentDefaults,
              commandUsage: { enabled: true, halfLifeMilliseconds: 604800000, entries: [] },
              commandCatalog: { commands: [], keybindings: [] },
            } satisfies HostHello);
          } else if (
            message.kind === "request" &&
            message.scope === "session" &&
            message.feature === "lifecycle" &&
            message.name === "sync"
          ) {
            respond(message, { ok: true });
          }
        };

        (window as unknown as { __weavieHostEvent: typeof event }).__weavieHostEvent = (
          scope,
          session,
          feature,
          name,
          payload,
        ) => push(event(scope, session, feature, name, payload));
        window.__weaviePostMessage = send;
      },
      settings,
    );

    await page.goto(`${host.url}/`, { waitUntil: "domcontentloaded" });

    await expect
      .poll(async () => {
        const sent = await page.evaluate(
          () => (window as unknown as { __weavieSent: string[] }).__weavieSent ?? [],
        );
        return sent.some((raw) => {
          const message = JSON.parse(raw) as {
            scope?: string;
            kind?: string;
            feature?: string;
            name?: string;
          };
          return (
            message.scope === "host" &&
            message.kind === "request" &&
            message.feature === "connection" &&
            message.name === "hello"
          );
        });
      })
      .toBe(true);
    await expect(page.locator(".agent-markdown")).toContainText("restored-from-history");

    const pushHostNotification = (message: string, key?: string): Promise<void> =>
      page.evaluate(
        ({ message, key }) => {
          const push = (
            window as unknown as {
              __weavieHostEvent: (
                scope: "host",
                session: null,
                feature: string,
                name: string,
                payload: unknown,
              ) => void;
            }
          ).__weavieHostEvent;
          push("host", null, "notifications", "show", { level: "info", message, key });
        },
        { message, key },
      );

    await pushHostNotification("hello-native");
    await expect(page.locator(".toast-msg", { hasText: "hello-native" })).toBeVisible();

    await page.evaluate(() => {
      const push = (
        window as unknown as {
          __weavieHostEvent: (
            scope: "host",
            session: null,
            feature: string,
            name: string,
            payload: unknown,
          ) => void;
        }
      ).__weavieHostEvent;
      for (let index = 0; index < 100; index += 1) {
        push("host", null, "notifications", "show", {
          level: "info",
          message: `ordered-${index}`,
          key: "ordered-native",
        });
      }
    });
    await expect(page.locator(".toast-msg", { hasText: "ordered-99" })).toBeVisible();
  });
});
