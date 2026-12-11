// Monaco glue for the test matcher: queries the registered document-symbol providers for a model and slices
// header text from it, then delegates to the pure matcher in test-match.ts (which unit-tests without monaco).

import { StandaloneServices } from "@codingame/monaco-vscode-api";
import { ILanguageFeaturesService } from "@codingame/monaco-vscode-api/vscode/vs/editor/common/services/languageFeatures.service";
import type * as monaco from "monaco-editor";
import type { CancellationToken } from "vscode-jsonrpc";
import { collectTests, type SymbolNode, type TestHit } from "./test-match";
import type { TestRule } from "./test-profile";

export type { SymbolNode, SymbolRange, TestHit } from "./test-match";
export { collectTests, innermostHitAt, smallestTests } from "./test-match";

/** Queries the registered document-symbol providers for `model` and returns the raw hierarchical symbols. */
export async function getDocumentSymbols(
  model: monaco.editor.ITextModel,
  token: CancellationToken,
): Promise<SymbolNode[]> {
  const service = StandaloneServices.get(ILanguageFeaturesService);
  for (const provider of service.documentSymbolProvider.ordered(model)) {
    // A provider that fails means no lens on this file; the language client already logged why.
    const symbols = await Promise.resolve(provider.provideDocumentSymbols(model, token)).catch(
      () => null,
    );
    if (symbols != null && symbols.length > 0) {
      return symbols as unknown as SymbolNode[];
    }
  }
  return [];
}

/** Calls `listener` whenever a document-symbol provider is registered or removed; returns the unsubscribe. */
export function onDocumentSymbolProvidersChanged(listener: () => void): () => void {
  const subscription =
    StandaloneServices.get(ILanguageFeaturesService).documentSymbolProvider.onDidChange(listener);
  return () => subscription.dispose();
}

/** Discovers the test hits in `model` under `rule`, slicing header text from the model for `header` matching. */
export async function documentTestHits(
  model: monaco.editor.ITextModel,
  rule: TestRule,
  token: CancellationToken,
): Promise<TestHit[]> {
  const symbols = await getDocumentSymbols(model, token);
  return collectTests(symbols, rule, (node) =>
    model.getValueInRange({
      startLineNumber: node.range.startLineNumber,
      startColumn: node.range.startColumn,
      endLineNumber: node.selectionRange.startLineNumber,
      endColumn: node.selectionRange.startColumn,
    }),
  );
}
