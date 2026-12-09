import Module, { createRequire } from "node:module";

interface ModuleLoader {
  _load(request: string, parent: unknown, isMain: boolean): unknown;
}

const loader = Module as unknown as ModuleLoader;
const require = createRequire(import.meta.url);

/** Loads CommonJS modules that `require("vscode")`, handing them `vscode` in its place. */
export function requireWithVscode<T>(vscode: unknown, load: (require: NodeJS.Require) => T): T {
  const originalLoad = loader._load;
  loader._load = (request, parent, isMain) =>
    request === "vscode" ? vscode : originalLoad.call(Module, request, parent, isMain);
  try {
    return load(require);
  } finally {
    loader._load = originalLoad;
  }
}
