import { For, type JSX, Show } from "solid-js";
import type { AgentInputQuestion, AgentPaneUpdate, ClientSession } from "../bridge";
import { Disclosure } from "./AgentDisclosure";
import { InputRequestPrompt, QuestionHeading } from "./AgentQuestionPresentation";
import { inputQuestions } from "./input-questions";

/** A resolved input request reopened: the prompt exactly as asked, every option, and what was answered. */
export function ResolvedInputSummary(props: {
  expanded: boolean;
  session: ClientSession;
  message: AgentPaneUpdate;
  onToggle: (open: boolean) => void;
}): JSX.Element {
  const answersFor = (question: AgentInputQuestion): string[] =>
    props.message.answers?.[question.id] ?? [];
  const others = (question: AgentInputQuestion): string[] =>
    answersFor(question).filter(
      (answer) => !question.options.some((option) => option.value === answer),
    );

  return (
    <Disclosure
      summaryClass=""
      class="agent-request-details"
      label={props.expanded ? "hide prompt" : "show prompt and options"}
      open={props.expanded}
      onToggle={props.onToggle}
    >
      <div class="agent-input-review ui-prose">
        <InputRequestPrompt message={props.message} session={props.session} />
        <For each={inputQuestions(props.message)}>
          {(question) => (
            <div class="agent-input-reviewed-question">
              <div>
                <QuestionHeading
                  question={question}
                  message={props.message}
                  session={props.session}
                />
              </div>
              <Show when={question.options.length > 0}>
                <div class="agent-input-choices">
                  <For each={question.options}>
                    {(option) => (
                      <div
                        class="agent-input-choice"
                        classList={{ chosen: answersFor(question).includes(option.value) }}
                      >
                        <span>{option.label}</span>
                        <Show when={option.description.length > 0}>
                          <span class="agent-input-option-detail">{option.description}</span>
                        </Show>
                      </div>
                    )}
                  </For>
                  <For each={others(question)}>
                    {(answer) => (
                      <div class="agent-input-choice chosen">
                        <span>{answer}</span>
                        <small>typed answer</small>
                      </div>
                    )}
                  </For>
                </div>
              </Show>
              <Show when={question.options.length === 0}>
                <span class="agent-input-reviewed-answer">
                  {answersFor(question).join(", ") || "no answer"}
                </span>
              </Show>
            </div>
          )}
        </For>
      </div>
    </Disclosure>
  );
}
