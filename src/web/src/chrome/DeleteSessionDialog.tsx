import { createSignal, For, type JSX, Match, Show, Switch } from "solid-js";
import { type DeleteSessionState, needsAcknowledgement } from "./delete-session-confirm";
import { ModalShell, modalSubmitKeys, PromptButton } from "./ModalShell";

export type { DeleteSessionState };

/**
 * The session-delete confirm. Worktree removal escalates with the checkout's state. Enter confirms when allowed
 * and Esc cancels.
 */
export function DeleteSessionDialog(props: {
  label: string;
  state: DeleteSessionState;
  // Nothing keeps this checkout's commits — detached, or a worktree git no longer reports.
  branchless: boolean;
  // The first few uncommitted paths a delete would discard, plus their total.
  changedFiles: string[];
  changedCount: number;
  // Its pull request's number while that is still open, so a delete before the merge is caught.
  openPullRequest: number | null;
  onConfirm: () => void;
  onCancel: () => void;
}): JSX.Element {
  // untracked: armed by the first click, confirmed by the second. modified: gated on the acknowledgement box.
  const [armed, setArmed] = createSignal(false);
  const [acknowledged, setAcknowledged] = createSignal(false);

  const gated = (): boolean => needsAcknowledgement(props.state, props.branchless);
  const canConfirm = (): boolean => !gated() || acknowledged();

  const confirm = (): void => {
    if (props.state === "untracked" && !armed()) {
      setArmed(true);
      return;
    }
    if (canConfirm()) {
      props.onConfirm();
    }
  };

  const onKeyDown = modalSubmitKeys(confirm, props.onCancel);
  const confirmLabel = (): string => {
    if (props.state === "untracked") {
      return armed() ? "Confirm delete" : "Delete untracked files…";
    }
    return "Delete session";
  };

  return (
    <ModalShell
      title="Delete session"
      onDismiss={props.onCancel}
      onKeyDown={onKeyDown}
      actions={
        <>
          <PromptButton
            label="Cancel"
            shortcut="Esc"
            title="Cancel (Esc)"
            onClick={props.onCancel}
          />
          <PromptButton
            label={confirmLabel()}
            shortcut="Enter"
            title={`${confirmLabel()} (Enter)`}
            onClick={confirm}
            danger
            class="confirm-btn-danger"
            disabled={!canConfirm()}
            ref={(el) => {
              if (!gated()) {
                queueMicrotask(() => el.focus());
              }
            }}
          />
        </>
      }
    >
      <div class="confirm-body">
        <p>
          Delete <strong>{props.label}</strong>?
        </p>
        <p>
          <Switch fallback="Its worktree is removed. The branch and its commits are kept.">
            <Match when={props.state === "kept"}>Its folder and everything in it are kept.</Match>
            <Match when={props.state === "untracked"}>
              Its worktree is removed with its <strong>untracked files</strong>, which can't be
              recovered. The branch is kept.
            </Match>
            <Match when={props.state === "modified"}>
              Its <strong>uncommitted changes</strong> are lost when the worktree is removed. The
              branch keeps only committed work.
            </Match>
            <Match when={props.branchless}>
              Its worktree is removed. It has <strong>no branch</strong>, so the commits made here
              are lost.
            </Match>
          </Switch>
        </p>
        <Show when={props.openPullRequest}>
          {(number) => (
            <div class="confirm-warn">
              Its pull request <strong>#{number()}</strong> is still open.
            </div>
          )}
        </Show>
        <Show when={props.branchless && props.state !== "clean"}>
          <div class="confirm-warn">
            This checkout has <strong>no branch</strong>, so its commits are lost too.
          </div>
        </Show>
        <Show when={props.state !== "clean" && props.changedFiles.length > 0}>
          <ul class="confirm-file-list">
            <For each={props.changedFiles}>{(file) => <li>{file}</li>}</For>
            <Show when={props.changedCount > props.changedFiles.length}>
              <li class="confirm-file-more">
                …and {props.changedCount - props.changedFiles.length} more
              </li>
            </Show>
          </ul>
        </Show>
        <Show when={props.state === "untracked" && armed()}>
          <div class="confirm-warn">
            Click confirm to delete the worktree and its untracked files.
          </div>
        </Show>
        <Show when={gated()}>
          <label class="confirm-check">
            <span class="ui-icon">
              <input
                type="checkbox"
                checked={acknowledged()}
                onChange={(event) => setAcknowledged(event.currentTarget.checked)}
                ref={(el) => {
                  if (gated()) {
                    queueMicrotask(() => el.focus());
                  }
                }}
              />
            </span>
            <span>
              {props.branchless
                ? "I understand the commits made in this checkout will be lost"
                : "I understand all uncommitted changes will be removed"}
            </span>
          </label>
        </Show>
      </div>
    </ModalShell>
  );
}
