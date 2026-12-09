import { expect, it } from "vitest";
import {
  AbstractMessageReader,
  AbstractMessageWriter,
  type DataCallback,
  type Disposable,
} from "vscode-jsonrpc";

import { requireWithVscode } from "../test/require-with-vscode";
import * as vscodeMock from "../test/vscode-mock";

// The client touches far more of the vscode API than the converters do; whatever the mock lacks is an inert stub.
const inert: unknown = new Proxy(class {}, {
  get: (target, key) =>
    key === "prototype" ? target.prototype : key === "then" ? undefined : inert,
  apply: () => inert,
  construct: () => inert as object,
});
const message = (): Promise<undefined> => Promise.resolve(undefined);
const window = new Proxy(
  { showErrorMessage: message, showWarningMessage: message, showInformationMessage: message },
  { get: (target: Record<string | symbol, unknown>, key) => (key in target ? target[key] : inert) },
);
const vscodeApi = new Proxy({ ...vscodeMock, window } as Record<string | symbol, unknown>, {
  get: (target, key) => (key in target ? target[key] : inert),
});

const loadClient = (): typeof import("vscode-languageclient/lib/common/client") =>
  requireWithVscode(vscodeApi, (require) => require("vscode-languageclient/lib/common/client"));

class SilentReader extends AbstractMessageReader {
  listen(_callback: DataCallback): Disposable {
    return { dispose: () => {} };
  }

  close(): void {
    this.fireClose();
  }
}

class SilentWriter extends AbstractMessageWriter {
  write(): Promise<void> {
    return Promise.resolve();
  }

  end(): void {}
}

it("patched vscode-languageclient rejects start() when its connection closes during initialize", async () => {
  const { BaseLanguageClient, CloseAction, ErrorAction } = loadClient();
  const reader = new SilentReader();
  class Client extends BaseLanguageClient {
    protected createMessageTransports() {
      return Promise.resolve({ reader, writer: new SilentWriter() });
    }

    // As in WeavieLanguageClient: upstream's stop throws while a failed start is still Starting.
    override stop(): Promise<void> {
      return Promise.resolve();
    }
  }
  const identity = (value: string): string => value;
  const client = new Client("test", "test", {
    commandIdConverters: { code2Protocol: identity, protocol2Code: identity },
    initializationFailedHandler: () => false,
    errorHandler: {
      error: () => ({ action: ErrorAction.Continue, handled: true }),
      closed: () => ({ action: CloseAction.DoNotRestart, handled: true }),
    },
  });

  const started = client.start();
  await new Promise((resolve) => setTimeout(resolve, 0));
  reader.close();

  await expect(started).rejects.toThrow("connection got disposed");
});
