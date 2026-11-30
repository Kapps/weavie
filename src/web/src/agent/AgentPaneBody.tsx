import { createEffect, createMemo, type JSX, on, onCleanup } from "solid-js";
import { setContext } from "../commands/context";

import { AgentComposer } from "./AgentComposer";
import { AgentStrip } from "./AgentStrip";
import { AgentSubagents } from "./AgentSubagents";
import { AgentTranscriptViewport } from "./AgentTranscriptViewport";
import { agentBackground, backgroundRunning } from "./agent-background-store";
import { agentControlState } from "./agent-controls-store";
import { FindingMentions } from "./finding-mentions";
import type { AgentPaneModel } from "./pane-store";

export function AgentPaneBody(props: {
  compact: boolean;
  inputProtocol: number;
  model: AgentPaneModel;
  providerName: string;
}): JSX.Element {
  createEffect(() =>
    setContext("agentRewindable", agentControlState(props.model.session).rewindable),
  );
  onCleanup(() => setContext("agentRewindable", false));
  createEffect(() =>
    setContext(
      "agentBackgroundActive",
      agentBackground(props.model.session).some(backgroundRunning),
    ),
  );
  onCleanup(() => setContext("agentBackgroundActive", false));
  createEffect(() => setContext("agentStripActive", props.model.cards().length > 0));
  onCleanup(() => setContext("agentStripActive", false));
  createEffect(() =>
    setContext("agentFindingsAvailable", props.model.findingNavigation.rows().length > 0),
  );
  createEffect(() =>
    setContext("agentFindingExpandable", props.model.findingNavigation.expandable()),
  );
  onCleanup(() => {
    setContext("agentFindingsAvailable", false);
    setContext("agentFindingExpandable", false);
  });
  let jumpToLatest = (): boolean => false;
  // Each transcript generation gets its own viewport, so /clear and Rewind carry no reading state across.
  const viewport = createMemo(
    on(props.model.generation, () => (
      <FindingMentions.Provider value={true}>
        <AgentTranscriptViewport
          compact={props.compact}
          model={props.model}
          onJumpToLatest={(jump) => {
            jumpToLatest = jump;
          }}
          providerName={props.providerName}
        />
      </FindingMentions.Provider>
    )),
  );
  return (
    <>
      {viewport()}
      <AgentSubagents model={props.model} />
      <AgentStrip session={props.model.session} cards={props.model.cards()} />
      <AgentComposer
        compact={props.compact}
        history={props.model.history()}
        inputProtocol={props.inputProtocol}
        interruptible={props.model.interruptible()}
        latestPlan={props.model.latestPlan()}
        pendingApprovalId={props.model.keyboardApprovalId()}
        pendingKind={props.model.pendingRequestKind()}
        pendingLegacyImageCount={props.model.pendingLegacyImageCount()}
        session={props.model.session}
        turnActive={props.model.turnActive()}
        turnStartedAt={props.model.turnStartedAt()}
        onSubmitted={() => jumpToLatest()}
      />
    </>
  );
}
