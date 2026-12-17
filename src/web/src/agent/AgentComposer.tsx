import { ArrowUp, Square } from "lucide-solid";
import {
  createEffect,
  createMemo,
  createSignal,
  For,
  type JSX,
  onCleanup,
  onMount,
  Show,
} from "solid-js";
import type { AgentSlashEntry, ClientSession } from "../bridge";
import { setContext } from "../commands/context";
import { keyHint } from "../commands/key-hint";
import { dispatchCommand, registerCommand, runCommandWithFeedback } from "../commands/registry";
import { CommandIds } from "../commands/types";
import { captureCommandUsage, commandUsage, slashUsageId } from "../commands/usage-store";
import { MobileActionLabel } from "../mobile/MobileActionLabel";
import { notify } from "../notify/notify";
import { sendPastedImage, sendPastedImagesFromClipboard } from "../terminal/paste-image";
import { AgentAttachmentStrip } from "./AgentAttachmentStrip";
import { AgentSlashMenu } from "./AgentSlashMenu";
import { agentControlForCommand } from "./agent-control-commands";
import {
  agentControlState,
  changeAgentRole,
  openControlPicker,
  saveAgentSettings,
  setAgentControl,
} from "./agent-controls-store";
import {
  type AgentPlanIdentity,
  planIdentityArgsSupplied,
  planIdentityFromArgs,
} from "./agent-plan";
import { agentQueuedSubmissions, queuedSubmissionLabel } from "./agent-queue-store";
import { PERMISSIONS, ROLE_MENU, SAVE_ROLE } from "./agent-roles";
import { registerComposerPasteTarget } from "./composer-clipboard";
import {
  captureAgentImagePaste,
  composerState,
  removeComposerAttachment,
  setComposerDraft,
  setComposerError,
  submitAgentAside,
  submitAgentTurn,
  uploadAgentImage,
} from "./composer-store";
import { agentImageBlob } from "./pasted-images";
import {
  type HistoryCursor,
  type HistoryRecall,
  IDLE_CURSOR,
  recallNext,
  recallPrevious,
} from "./prompt-history";
import {
  classifyAgentDraft,
  classifyAgentSubmission,
  invocationForAction,
  isAsideCommand,
  rankSlash,
  slashCompletionScope,
  slashQuery,
  weavieCommandInput,
} from "./slash";
import { caretOnFirstVisualLine, caretOnLastVisualLine } from "./textarea-lines";
import type { PendingRequestKind } from "./turn-progress";

export function AgentComposer(props: {
  compact: boolean;
  history: readonly string[];
  inputProtocol: number;
  interruptible: boolean;
  latestPlan: AgentPlanIdentity | null;
  pendingApprovalId: string | null;
  pendingKind: PendingRequestKind | null;
  pendingLegacyImageCount: number;
  session: ClientSession | null;
  turnActive: boolean;
  onSubmitted: () => void;
}): JSX.Element {
  let textareaRef: HTMLTextAreaElement | undefined;
  const composer = createMemo(() => composerState(props.session));
  const queued = createMemo(() => agentQueuedSubmissions(props.session));
  const canInterrupt = createMemo(() => props.session !== null && props.interruptible);

  createEffect(() => setContext("agentApprovalPending", props.pendingKind === "approval"));
  createEffect(() => setContext("agentInputPending", props.pendingKind === "input"));
  createEffect(() =>
    setContext("agentAuthenticationPending", props.pendingKind === "authentication"),
  );
  onCleanup(() => {
    setContext("agentApprovalPending", false);
    setContext("agentInputPending", false);
    setContext("agentAuthenticationPending", false);
  });

  const draftAction = createMemo(() =>
    classifyAgentDraft(agentControlState(props.session), composer().draft),
  );
  const submissionAction = createMemo(() =>
    classifyAgentSubmission(agentControlState(props.session), composer().draft),
  );

  const canSubmit = createMemo(() => {
    const action = submissionAction();
    if (action.kind === "loading") return false;
    const state = composer();
    if (props.inputProtocol < 2) {
      return (
        props.session !== null &&
        (state.draft.trim().length > 0 || props.pendingLegacyImageCount > 0)
      );
    }
    if (props.session === null || state.pendingSubmission !== null) return false;
    if (
      action.kind === "command" &&
      action.entry.kind !== "mcpPrompt" &&
      !isAsideCommand(action.entry.commandId)
    )
      return true;
    return (
      state.attachments.every((attachment) => attachment.status === "ready") &&
      (state.draft.trim().length > 0 || state.attachments.length > 0)
    );
  });

  const [historyCursor, setHistoryCursor] = createSignal<HistoryCursor>(IDLE_CURSOR);
  // Switching sessions abandons any in-progress history browse.
  createEffect(() => {
    props.session;
    setHistoryCursor(IDLE_CURSOR);
  });

  const [slashDismissed, setSlashDismissed] = createSignal(false);
  const slashScope = createMemo(() =>
    slashCompletionScope(agentControlState(props.session).slash, composer().draft),
  );
  const slashText = createMemo(() => slashQuery(slashScope().draft));
  const slashEntries = createMemo(() => {
    const query = slashText();
    const session = props.session;
    return query === null || slashDismissed() || session === null
      ? []
      : rankSlash(slashScope().entries, query, commandUsage(session.connection.id), (entry) =>
          slashUsageId(session, entry),
        );
  });
  // A draft that's no longer a slash command clears any prior dismissal, so the next "/" reopens the menu.
  createEffect(() => {
    if (slashText() === null) {
      setSlashDismissed(false);
    }
  });

  const placeCaretAfterDraftUpdate = (draft: string, caret: number): void => {
    queueMicrotask(() => {
      const element = textareaRef;
      if (element?.value === draft) {
        element.setSelectionRange(caret, caret);
      }
    });
  };

  type SlashChoice = { session: ClientSession; name: string; query: string };
  let choice: SlashChoice | null = null;
  let asideChoice: SlashChoice | null = null;
  createEffect(() => {
    const name = slashScope().draft.trim().split(/\s/)[0]?.slice(1);
    if (choice?.session !== props.session || choice?.name !== name) choice = null;
    const outerName = composer().draft.trim().split(/\s/)[0]?.slice(1);
    if (asideChoice?.session !== props.session || asideChoice?.name !== outerName)
      asideChoice = null;
  });
  const learnedQuery = (entry: AgentSlashEntry) => {
    const selected = isAsideCommand(entry.commandId) ? asideChoice : choice;
    return selected?.session === props.session && selected.name === entry.name
      ? selected.query
      : entry.name;
  };
  const rememberChoice = (session: ClientSession, entry: AgentSlashEntry, query: string) => {
    const selected = { session, name: entry.name, query };
    if (isAsideCommand(entry.commandId)) asideChoice = selected;
    else choice = selected;
  };
  const invocation = (action: ReturnType<typeof classifyAgentDraft>) => {
    const value = invocationForAction(action);
    return value === null || action.kind !== "command"
      ? null
      : { ...value, query: learnedQuery(action.entry) };
  };
  const runSlash = (session: ClientSession, entry: AgentSlashEntry, args: unknown) => {
    const record = captureCommandUsage(
      session.connection.id,
      slashUsageId(session, entry),
      learnedQuery(entry),
    );
    void runCommandWithFeedback(entry.commandId!, args).then((result) => {
      if (result.ok && !result.cancelled) record();
    });
  };

  const acceptSlash = (entry: AgentSlashEntry, execute: boolean): void => {
    const session = props.session;
    if (session === null) {
      return;
    }
    const query = slashText() ?? entry.name;
    if (entry.kind === "weavieCommand") {
      if (entry.inputName === null) {
        setComposerDraft(session, "");
        rememberChoice(session, entry, query);
        runSlash(session, entry, undefined);
      } else {
        const draft = `/${entry.name} `;
        setComposerDraft(session, draft);
        rememberChoice(session, entry, query);
        placeCaretAfterDraftUpdate(draft, draft.length);
      }
    } else {
      const draft = `${slashScope().prefix}/${entry.name}${entry.inputHint === null ? "" : " "}`;
      setComposerDraft(session, draft);
      rememberChoice(session, entry, query);
      if (execute) submit();
      else placeCaretAfterDraftUpdate(draft, draft.length);
    }
    setSlashDismissed(false);
    textareaRef?.focus();
  };

  const applyRecall = (recall: HistoryRecall | null): boolean => {
    const session = props.session;
    if (recall === null || session === null) {
      return false;
    }
    setHistoryCursor(recall.next);
    setComposerDraft(session, recall.text);
    placeCaretAfterDraftUpdate(recall.text, recall.text.length);
    return true;
  };

  // Shell-style history: Up recalls only from the first rendered line, Down only from the last — otherwise
  // the arrow moves the collapsed caret within a multi-line draft as usual.
  const onComposerKeyDown = (event: KeyboardEvent): void => {
    const element = textareaRef;
    if (
      element === undefined ||
      // While the slash menu is open its own handler owns Up/Down; don't also recall history.
      slashEntries().length > 0 ||
      event.shiftKey ||
      event.altKey ||
      event.ctrlKey ||
      event.metaKey ||
      element.selectionStart !== element.selectionEnd
    ) {
      return;
    }
    if (event.key === "ArrowUp" && caretOnFirstVisualLine(element)) {
      if (applyRecall(recallPrevious(props.history, historyCursor(), element.value))) {
        event.preventDefault();
      }
    } else if (event.key === "ArrowDown" && caretOnLastVisualLine(element)) {
      if (applyRecall(recallNext(props.history, historyCursor()))) {
        event.preventDefault();
      }
    }
  };

  onMount(() => {
    onCleanup(
      registerComposerPasteTarget(textareaRef!, () => {
        const session = props.session;
        if (session === null) return null;
        const inputProtocol = props.inputProtocol;
        return {
          session,
          draft: () => composerState(session).draft,
          setDraft: (draft) => setComposerDraft(session, draft),
          pasteImage: (mime, dataB64) => {
            if (inputProtocol >= 2) uploadAgentImage(session, agentImageBlob(mime, dataB64));
            else sendPastedImage(session, mime, dataB64);
          },
        };
      }),
    );
  });

  // A refusal shows its reason in the composer and still consumes Enter, so it never types a newline.
  const submit = (): boolean => {
    const session = props.session;
    if (session === null) {
      return false;
    }
    const action = draftAction();
    if (action.kind === "loading") return true;
    const weavieCommand = action.kind === "command" ? action.entry : null;
    if (weavieCommand?.kind === "weavieCommand") {
      const input = weavieCommandInput(weavieCommand, composer().draft);
      if (isAsideCommand(weavieCommand.commandId)) {
        const inner = submissionAction();
        if (inner.kind === "loading") return true;
        if (inner.kind === "command" && inner.entry.kind === "weavieCommand") {
          setComposerError(session, `/${inner.entry.name} cannot run in a side conversation.`);
          return true;
        }
        if (
          submitAgentAside(
            session,
            weavieCommand.commandId,
            input ?? "",
            invocation(inner),
            learnedQuery(weavieCommand),
          )
        )
          submitted();
        return true;
      }
      if (weavieCommand.inputName !== null && input === null) {
        setComposerError(
          session,
          `${weavieCommand.name} requires ${weavieCommand.inputHint ?? "input"}.`,
        );
        return true;
      }
      const args =
        weavieCommand.inputName === null || input === null
          ? undefined
          : { [weavieCommand.inputName]: input };
      runSlash(session, weavieCommand, args);
      setComposerDraft(session, "");
      setHistoryCursor(IDLE_CURSOR);
      return true;
    }
    if (props.inputProtocol < 2) {
      const state = composerState(session);
      if (state.draft.trim().length === 0 && props.pendingLegacyImageCount === 0) {
        return true;
      }
      session.feature("agent").publish("submit", {
        id: "",
        prompt: state.draft.trim(),
        kind: "prompt",
        commandName: "",
        attachmentIds: [],
      });
      setComposerDraft(session, "");
      submitted();
    } else if (submitAgentTurn(session, invocation(action))) {
      submitted();
    }
    return true;
  };

  const submitted = (): void => {
    setHistoryCursor(IDLE_CURSOR);
    props.onSubmitted();
  };

  const interrupt = (): boolean => {
    const session = props.session;
    if (session === null || !canInterrupt()) {
      return false;
    }
    session.feature("agent").publish("interrupt", {});
    return true;
  };

  // A semantic command targets the matching ACP-owned option without assuming its transport shape.
  const registerSelect = (commandId: string): (() => void) =>
    registerCommand(commandId, (args: unknown) => {
      const session = props.session;
      if (session === null) {
        return false;
      }
      const axis = agentControlForCommand(agentControlState(session), commandId);
      if (axis === undefined) {
        return false;
      }
      const value = (args as { value?: unknown } | undefined)?.value;
      if (typeof value === "string" && value.length > 0) {
        setAgentControl(session, axis.id, value);
      } else {
        openControlPicker(axis.id);
      }
      return true;
    });

  const offSubmit = registerCommand(CommandIds.agentSubmit, submit);
  const offInterrupt = registerCommand(CommandIds.agentInterrupt, interrupt);
  const offOpenPlan = registerCommand(CommandIds.openAgentPlan, (args) => {
    const session = props.session;
    if (session === null) {
      return false;
    }
    const supplied = planIdentityArgsSupplied(args);
    const plan = supplied ? planIdentityFromArgs(args) : props.latestPlan;
    if (plan === null) {
      notify(
        "info",
        supplied ? "That plan is no longer available." : "No completed plan is available yet.",
      );
      return true;
    }
    void session.feature("agent").request("openPlan", plan);
    return true;
  });
  const offTogglePlan = registerCommand(CommandIds.togglePlanMode, () => {
    const session = props.session;
    if (session === null) {
      return false;
    }
    const mode = agentControlForCommand(agentControlState(session), CommandIds.togglePlanMode);
    const plan = mode?.options.find((option) => option.id === "plan");
    const other = mode?.options.find((option) => option.id !== "plan");
    const target = mode?.value === "plan" ? other : plan;
    if (mode === undefined || target === undefined) {
      return false;
    }
    setAgentControl(session, mode.id, target.id);
    return true;
  });
  const offSelectModel = registerSelect(CommandIds.selectModel);
  const offSelectEffort = registerSelect(CommandIds.selectEffort);
  const offSelectApproval = registerSelect(CommandIds.selectApprovalPolicy);
  const offSelectSandbox = registerSelect(CommandIds.selectSandbox);
  const offToggleFast = registerCommand(CommandIds.toggleFastMode, () => {
    const session = props.session;
    if (session === null) {
      return false;
    }
    const fast = agentControlForCommand(agentControlState(session), CommandIds.toggleFastMode);
    const target = fast?.options.find((option) => option.id !== fast.value);
    if (fast === undefined || target === undefined) {
      return false;
    }
    setAgentControl(session, fast.id, target.id);
    return true;
  });
  // The role actions name no axis: the host owns what a role is and what the default becomes.
  const openRolePicker = (session: ClientSession, picker: string): void => {
    if (session !== props.session) throw new Error("Open this session to review its settings.");
    openControlPicker(picker);
  };
  const registerRole = (
    commandId: string,
    run: (session: ClientSession, args: unknown) => void | Promise<void>,
  ) =>
    registerCommand(commandId, (args, { session }) => {
      if (session === null) return false;
      return run(session, args);
    });
  const text = (args: unknown, name: string): string | null => {
    const value = (args as Record<string, unknown> | undefined)?.[name];
    return typeof value === "string" && value.length > 0 ? value : null;
  };
  onCleanup(
    registerRole(CommandIds.selectRole, (session, args) => {
      const role = text(args, "value");
      if (role === null) openRolePicker(session, ROLE_MENU);
      else changeAgentRole(session, "applyRole", { role });
    }),
  );
  onCleanup(
    registerRole(CommandIds.saveRole, (session, args) => {
      const role = text(args, "name");
      if (role === null) openRolePicker(session, SAVE_ROLE);
      else {
        const replace = (args as { replace?: unknown }).replace === true;
        return saveAgentSettings(session, "saveRole", { role, replace });
      }
    }),
  );
  onCleanup(
    registerRole(CommandIds.resetToRole, (session) => changeAgentRole(session, "resetRole", {})),
  );
  onCleanup(
    registerRole(CommandIds.makeDefaultRole, (session) =>
      saveAgentSettings(session, "makeDefault"),
    ),
  );
  onCleanup(
    registerRole(CommandIds.setDefaultPermissions, (session) =>
      openRolePicker(session, PERMISSIONS),
    ),
  );
  onCleanup(
    registerRole(CommandIds.applyDefault, async (session) => {
      await session.feature("agent").request("applySetup", {});
    }),
  );
  onCleanup(offSubmit);
  onCleanup(offInterrupt);
  onCleanup(offOpenPlan);
  onCleanup(offTogglePlan);
  onCleanup(offSelectModel);
  onCleanup(offSelectApproval);
  onCleanup(offSelectSandbox);
  onCleanup(offSelectEffort);
  onCleanup(offToggleFast);

  return (
    <form
      class="agent-compose"
      data-agent-composer
      data-agent-controls-ready={agentControlState(props.session).ready}
      onSubmit={(event) => {
        event.preventDefault();
        void dispatchCommand(CommandIds.agentSubmit);
      }}
    >
      <Show when={queued().length > 0}>
        <div class="agent-compose-queued">
          <span>Queued</span>
          <For each={queued()}>
            {(submission) => (
              <span title={queuedSubmissionLabel(submission)}>
                {queuedSubmissionLabel(submission)}
              </span>
            )}
          </For>
        </div>
      </Show>
      <Show when={composer().attachments.length > 0}>
        <AgentAttachmentStrip
          attachments={composer().attachments}
          onRemove={(id) => {
            if (props.session !== null) {
              removeComposerAttachment(props.session, id);
            }
          }}
        />
      </Show>
      <AgentSlashMenu
        entries={slashEntries()}
        onAccept={acceptSlash}
        onDismiss={() => setSlashDismissed(true)}
      />
      <label class="ui-draft agent-compose-draft">
        <textarea
          ref={textareaRef}
          data-agent-paste-target
          rows={1}
          value={composer().draft}
          placeholder={
            props.turnActive
              ? "Steer the running turn…"
              : props.compact
                ? "Prompt — / for commands"
                : "Write a prompt — / for commands and skills"
          }
          onKeyDown={onComposerKeyDown}
          onInput={(event) => {
            if (props.session !== null) {
              setComposerDraft(props.session, event.currentTarget.value);
              props.session.feature("agent").publish("typing", {});
              // Editing starts a fresh draft, ending any history browse.
              if (historyCursor().cursor !== null) {
                setHistoryCursor(IDLE_CURSOR);
              }
            }
          }}
          onPaste={(event) => {
            if (props.session !== null) {
              if (props.inputProtocol >= 2) {
                captureAgentImagePaste(event, props.session);
              } else {
                sendPastedImagesFromClipboard(event, props.session);
              }
            }
          }}
        />
      </label>
      <div class="agent-compose-actions ui-button-group">
        <Show when={canInterrupt()}>
          <button
            type="button"
            class="ui-button"
            aria-label="Interrupt"
            title={`Interrupt the running turn${keyHint(CommandIds.agentInterrupt)}`}
            onClick={() => void dispatchCommand(CommandIds.agentInterrupt)}
          >
            <MobileActionLabel icon={<Square />}>Interrupt</MobileActionLabel>
          </button>
        </Show>
        <button
          type="submit"
          class="ui-button"
          classList={{ "ui-button-primary": canSubmit() }}
          aria-label={props.turnActive ? "Steer" : "Run"}
          title={`${props.turnActive ? "Steer the running turn" : "Run prompt"}${props.compact ? "" : keyHint(CommandIds.agentSubmit)}`}
          disabled={!canSubmit()}
        >
          <MobileActionLabel icon={<ArrowUp />}>
            {composer().pendingSubmission !== null
              ? "Sending…"
              : props.turnActive
                ? "Steer"
                : "Run"}
          </MobileActionLabel>
        </button>
      </div>
      <Show when={draftAction().kind === "loading"}>
        <div class="agent-compose-queued" role="status">
          Agent commands are loading…
        </div>
      </Show>
      <Show when={composer().error !== null}>
        <div class="agent-compose-error">{composer().error}</div>
      </Show>
    </form>
  );
}
