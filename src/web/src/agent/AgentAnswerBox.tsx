import type { JSX } from "solid-js";

/** The typed answer beside a question's options. It grows with its text; Enter submits its form. */
export function AgentAnswerBox(props: {
  placeholder: string;
  required: boolean;
  value: string;
  onInput: (value: string) => void;
}): JSX.Element {
  return (
    <label class="agent-answer-box ui-draft ui-field">
      <textarea
        aria-label="Other answer"
        placeholder={props.placeholder}
        required={props.required}
        rows={1}
        value={props.value}
        onInput={(event) => props.onInput(event.currentTarget.value)}
        // On the element itself: a card between editor lines keeps key events from reaching the document.
        on:keydown={(event) => {
          if (event.key !== "Enter" || event.shiftKey || event.isComposing) return;
          event.preventDefault();
          event.currentTarget.form?.requestSubmit();
        }}
      />
    </label>
  );
}
