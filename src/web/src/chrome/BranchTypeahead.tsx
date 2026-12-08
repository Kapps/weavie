import { createSignal, For, type JSX, onCleanup, onMount, Show } from "solid-js";
import { createListNavigation } from "../list-navigation";

/** Existing branches containing the typed text (case-insensitive), minus an exact full match; capped. */
export function branchSuggestions(branches: string[], typed: string): string[] {
  const q = typed.trim().toLowerCase();
  if (q.length === 0) {
    return [];
  }
  return branches.filter((b) => b.toLowerCase().includes(q) && b !== typed.trim()).slice(0, 8);
}

/** One suggestion: the text it puts in the field, and a note where that text is not a branch. */
export interface BranchChoice {
  value: string;
  note: string | null;
}

/**
 * Where the typeahead sits. `prompt` is a dialog's one field: focused when it opens, with its keys taken from
 * the window, and Esc cancels the dialog. `field` is one of a form's fields: it lists while focused, Esc
 * closes only the list, and Enter with nothing highlighted is left to the form.
 */
export type BranchTypeaheadPlacement = { kind: "prompt"; onCancel: () => void } | { kind: "field" };

// A combobox input over the choices its owner computes from the typed text: arrows walk them and Enter takes
// the highlighted one. The value lives in the parent so it can drive its own action buttons; a pick (pointer
// or arrowed Enter) reports viaPick=true so a listed choice can act differently from a typed name.
export function BranchTypeahead(props: {
  idPrefix: string;
  placeholder: string;
  ariaLabel: string;
  choices: BranchChoice[];
  value: string;
  setValue: (value: string) => void;
  placement: BranchTypeaheadPlacement;
  onSubmit: (text: string, shiftKey: boolean, viaPick: boolean) => void;
}): JSX.Element {
  const inPrompt = props.placement.kind === "prompt";
  const [focused, setFocused] = createSignal(false);
  const [closed, setClosed] = createSignal(false);
  const choices = (): BranchChoice[] => (inPrompt || (focused() && !closed()) ? props.choices : []);
  // Starts with nothing highlighted (-1), which is what makes Enter submit the typed text until an arrow
  // picks a choice.
  const nav = createListNavigation({
    count: () => choices().length,
    edges: "wrap",
    initialIndex: -1,
    acceptKeys: ["Enter"],
    onAccept: (index, event) => {
      const picked = choices()[index]?.value;
      props.onSubmit(picked ?? props.value.trim(), event.shiftKey, picked !== undefined);
      nav.setIndex(-1);
    },
    onDismiss: () =>
      props.placement.kind === "prompt" ? props.placement.onCancel() : setClosed(true),
  });
  if (inPrompt) {
    onMount(() => window.addEventListener("keydown", nav.onKeyDown, { capture: true }));
    onCleanup(() => window.removeEventListener("keydown", nav.onKeyDown, { capture: true }));
  }
  // A form's field keeps Enter and Esc for the form unless the list has a use for them.
  const onFieldKeyDown = (event: KeyboardEvent): void => {
    if (event.key === "ArrowDown" && closed()) {
      setClosed(false);
    }
    const listKey = event.key === "Enter" ? nav.index() >= 0 : choices().length > 0;
    if (listKey) {
      nav.onKeyDown(event);
    }
  };

  return (
    <>
      <input
        class="ui-field ui-field-mono"
        classList={{ "session-prompt-input": inPrompt }}
        type="text"
        placeholder={props.placeholder}
        role="combobox"
        aria-label={props.ariaLabel}
        aria-autocomplete="list"
        aria-expanded={choices().length > 0}
        aria-controls={choices().length > 0 ? `${props.idPrefix}-suggestions` : undefined}
        aria-activedescendant={
          nav.index() >= 0 ? `${props.idPrefix}-opt-${nav.index()}` : undefined
        }
        autocapitalize="none"
        spellcheck={false}
        autocomplete="off"
        value={props.value}
        onInput={(event) => {
          props.setValue(event.currentTarget.value);
          nav.setIndex(-1);
          setClosed(false);
        }}
        onFocus={() => setFocused(true)}
        onBlur={() => {
          setFocused(false);
          setClosed(false);
        }}
        onKeyDown={inPrompt ? undefined : onFieldKeyDown}
        ref={(el) => {
          if (inPrompt) {
            queueMicrotask(() => el.focus());
          }
        }}
      />
      <Show when={choices().length > 0}>
        <div
          class="session-prompt-suggestions"
          id={`${props.idPrefix}-suggestions`}
          role="listbox"
          aria-label="Matches"
        >
          <For each={choices()}>
            {(choice, i) => (
              <div
                {...nav.row(i())}
                class="session-prompt-suggestion ui-row"
                role="option"
                tabindex={-1}
                id={`${props.idPrefix}-opt-${i()}`}
                aria-selected={i() === nav.index()}
                classList={{ active: i() === nav.index() }}
                // pointerdown (not click) so picking a suggestion isn't lost to the input's blur, and
                // preventDefault keeps focus in the field.
                onPointerDown={(event) => {
                  event.preventDefault();
                  props.onSubmit(choice.value, false, true);
                }}
              >
                <span>{choice.value}</span>
                <Show when={choice.note}>
                  {(note) => <span class="ui-row-note">{note()}</span>}
                </Show>
              </div>
            )}
          </For>
        </div>
      </Show>
    </>
  );
}
