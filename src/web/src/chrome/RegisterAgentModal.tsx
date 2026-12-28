import { createSignal, type JSX } from "solid-js";
import { log } from "../bridge";
import { errorMessage } from "../error-message";
import { ModalShell, modalSubmitKeys, PromptButton } from "./ModalShell";
import type { RunnerAddress } from "./machines";

// Registers a remote agent by its name and its runner's address and token. Esc cancels; Enter saves.
export function RegisterAgentModal(props: {
  add: (runner: RunnerAddress) => Promise<void>;
  /** `name` is the agent that was added, or null when it was cancelled. */
  onClose: (name: string | null) => void;
}): JSX.Element {
  const [name, setName] = createSignal("");
  const [url, setUrl] = createSignal("");
  const [token, setToken] = createSignal("");
  const [busy, setBusy] = createSignal(false);
  const [error, setError] = createSignal<string | null>(null);

  const canSave = (): boolean =>
    name().trim() !== "" && url().trim() !== "" && token().trim() !== "" && !busy();

  const save = async (): Promise<void> => {
    if (busy()) {
      return;
    }
    // The primary button is disabled when fields are blank, but the Enter shortcut bypasses that — so say
    // what's missing rather than no-op silently.
    if (name().trim() === "" || url().trim() === "" || token().trim() === "") {
      setError("Enter a name, runner URL, and token.");
      return;
    }
    setBusy(true);
    setError(null);
    const agent = { name: name().trim(), url: url().trim(), token: token().trim() };
    try {
      await props.add(agent);
      props.onClose(agent.name);
    } catch (err) {
      const message = errorMessage(err);
      setError(message);
      log("error", `register remote agent failed: ${message}`);
    } finally {
      setBusy(false);
    }
  };

  const cancel = (): void => props.onClose(null);
  const onKeyDown = modalSubmitKeys(() => void save(), cancel);
  return (
    <ModalShell
      title="Add remote agent"
      actions={
        <>
          <PromptButton label="Cancel" shortcut="Esc" title="Cancel (Esc)" onClick={cancel} />
          <PromptButton
            label={busy() ? "Connecting…" : "Add"}
            shortcut="Enter"
            title="Save + connect (Enter)"
            onClick={() => void save()}
            disabled={!canSave()}
            primary
          />
        </>
      }
      onDismiss={cancel}
      onKeyDown={onKeyDown}
      stacked
      class="session-prompt"
    >
      <div class="confirm-hint">The runner prints its URL and its token file at startup</div>
      <input
        class="session-prompt-input ui-field ui-field-mono"
        type="text"
        placeholder="name (e.g. devbox)"
        spellcheck={false}
        autocomplete="off"
        value={name()}
        onInput={(e) => setName(e.currentTarget.value)}
        ref={(el) => queueMicrotask(() => el.focus())}
      />
      <input
        class="session-prompt-input ui-field ui-field-mono"
        type="text"
        placeholder="runner URL (http://host:8800)"
        spellcheck={false}
        autocomplete="off"
        value={url()}
        onInput={(e) => setUrl(e.currentTarget.value)}
      />
      <input
        class="session-prompt-input ui-field ui-field-mono"
        type="password"
        placeholder="runner token"
        spellcheck={false}
        autocomplete="off"
        value={token()}
        onInput={(e) => setToken(e.currentTarget.value)}
      />
      {error() !== null ? <div class="session-prompt-error">{error()}</div> : null}
    </ModalShell>
  );
}
