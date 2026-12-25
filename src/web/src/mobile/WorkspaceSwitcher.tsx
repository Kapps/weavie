import { ChevronDown } from "lucide-solid";
import { createSignal, type JSX, Show } from "solid-js";
import { ContextMenu, type ContextMenuState } from "../chrome/ContextMenu";
import { loadOwnWorkspaces } from "../chrome/recent-workspaces";
import { runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { errorMessage } from "../error-message";
import { notify } from "../notify/notify";

/** The workspace's name, which opens the machine's other workspaces and its folders. */
export function WorkspaceSwitcher(props: { titleId: string }): JSX.Element {
  const [menu, setMenu] = createSignal<ContextMenuState | null>(null);

  const open = async (anchor: DOMRect): Promise<void> => {
    try {
      const known = await loadOwnWorkspaces(new AbortController().signal);
      const repeated = (label: string): boolean =>
        known.filter((workspace) => workspace.label === label).length > 1;
      setMenu({
        x: anchor.left,
        y: anchor.bottom + 4,
        runCommand: runCommandWithFeedback,
        entries: [
          ...known.map(({ key, label, folder, current }) => ({
            commandId: CommandIds.openRecentWorkspace,
            args: { key },
            label,
            checked: current,
            ...(repeated(label) ? { detail: folder } : {}),
          })),
          { kind: "separator" },
          { commandId: CommandIds.openFolder, checked: false, hideKeys: true },
        ],
      });
    } catch (error) {
      notify("warn", errorMessage(error));
    }
  };

  return (
    <>
      <h1 id={props.titleId}>
        <button
          type="button"
          class="workspace-switcher ui-button"
          aria-haspopup="menu"
          title="Switch workspace"
          onClick={(event) => void open(event.currentTarget.getBoundingClientRect())}
        >
          <span class="workspace-switcher-name">{window.__WEAVIE_SHELL__?.workspaceLabel}</span>
          <span class="ui-icon" aria-hidden="true">
            <ChevronDown />
          </span>
        </button>
      </h1>
      <Show when={menu()}>
        {(shown) => <ContextMenu menu={shown()} onClose={() => setMenu(null)} />}
      </Show>
    </>
  );
}
