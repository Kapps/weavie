import { For, type JSX, Show } from "solid-js";
import type { AgentInputQuestion, AgentPaneUpdate, ClientSession } from "../bridge";
import { DISCLOSURE_ROW, Disclosure } from "./AgentDisclosure";
import type { AgentTranscriptEntry } from "./AgentPaneTranscriptTypes";
import { InputRequestPrompt, QuestionHeading } from "./AgentQuestionPresentation";
import { inputQuestions, questionTitle, singleChoiceQuestion } from "./input-questions";

/** A resolved input request reopened: the prompt exactly as asked, every option, and what was answered. */
export function ResolvedInputSummary(props: {
  expanded: boolean;
  entry: AgentTranscriptEntry;
  session: ClientSession;
  message: AgentPaneUpdate;
  onToggle: (open: boolean) => void;
}): JSX.Element {
  const answersFor = (question: AgentInputQuestion): string[] =>
    props.message.answers?.[question.id] ?? [];
  const questions = () => inputQuestions(props.message);
  const answer = (question: AgentInputQuestion) =>
    answersFor(question)
      .map((value) => question.options.find((option) => option.value === value)?.label ?? value)
      .join(", ");
  const others = (question: AgentInputQuestion): string[] =>
    answersFor(question).filter(
      (answer) => !question.options.some((option) => option.value === answer),
    );

  const summary = () => {
    if (props.expanded) return "Hide prompt and options";
    const fields = questions();
    const showAnswers =
      props.entry.status === "accepted" &&
      (props.entry.fromStage || singleChoiceQuestion(props.message)) &&
      fields.some((q) => answersFor(q).length);
    if (!showAnswers) {
      const title = fields.length === 1 ? questionTitle(fields[0]!) : `${fields.length} questions`;
      return (
        <>
          {title} · {props.entry.closedReason ?? props.entry.status}
        </>
      );
    }
    return (
      <For each={fields}>
        {(question) => (
          <span>
            {questionTitle(question)}
            <Show when={answer(question)}>
              {(value) => (
                <>
                  {" "}
                  → <strong class="agent-answer-summary">{value()}</strong>
                </>
              )}
            </Show>
          </span>
        )}
      </For>
    );
  };

  return (
    <Disclosure
      summaryClass={`${DISCLOSURE_ROW} ui-row-stack`}
      class="agent-request-details agent-row-disclosure"
      label={
        <>
          <span class="agent-answer-label">{summary()}</span>
          <Show when={props.entry.fromStage}>
            <span class="agent-answer-stage">{props.entry.fromStage}</span>
          </Show>
        </>
      }
      open={props.expanded}
      onToggle={props.onToggle}
    >
      <div class="agent-input-review">
        <InputRequestPrompt message={props.message} session={props.session} />
        <For each={questions()}>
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
                          <small>{option.description}</small>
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
