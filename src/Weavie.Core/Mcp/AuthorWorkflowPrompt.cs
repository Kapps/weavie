namespace Weavie.Core.Mcp;

/// <summary>
/// The <c>author-workflow</c> prompt: the judgment for writing a Weavie workflow that the schema can't carry. The
/// field list stays in <c>getWorkflowSchema</c>, so the two never drift. See docs/specs/workflows.md.
/// </summary>
public static class AuthorWorkflowPrompt {
	/// <summary>The registered prompt (name, description, text).</summary>
	public static McpPrompt Prompt { get; } = new() {
		Name = "author-workflow",
		Description = "Create, fork, change, or improve a Weavie workflow with the user.",
		Text = """
			Help the user create, fork, change, or improve a Weavie workflow: a YAML file of stages that Weavie
			runs in a session. A stage does work (`run`), holds stages (`stages`), or continues the run in another workflow
			(`workflow`), so a workflow is a tree. Weavie owns the run (which stage is current, decisions, typed outputs); the
			agent does each stage's work.

			1. Call `listWorkflows` to see what exists and `getWorkflowSchema` for the exact fields. Never write a
			   field the schema doesn't list.
			2. Interview the user about how they actually work, and model that process. Built-in workflows are
			   references for the format, not templates; when creating a process, fork one with `forkWorkflow`
			   only when it already matches what the user described.
			3. A change goes in the winning file: the entry `listWorkflows` shows with no `shadowedBy`. A new workflow
			   goes in `<id>.yaml` in the personal folder `listWorkflows` reports, or its repository folder if the
			   user says the process belongs to this repository; never assume a folder. The `id` must equal the file
			   name. To change a built-in, or a personal workflow for this repository only, call `forkWorkflow`
			   first and change the copy, forking a built-in to `personal` unless the user says it belongs to this
			   repository; never edit a built-in in place. A fork keeps its id; a variant under a new id is a new
			   workflow, not a fork.
			4. Prefer the user's existing skills as stage steps (`skill` + `args`) over restating them as prompts.
			   Choose each stage's `context` deliberately; it is relative to the conversation the stage sits in
			   (main at the top). `continue` (default) works in that conversation, `fork` gives a separate stage its
			   history, and `fresh` receives only its stage instructions and explicit inputs. Use fork for reviews needing context and fresh for independent
			   judgment; both keep main available and return outputs and a summary to it. A fresh stage keeps one
			   conversation for the run, so a return visit continues it: say in its prompt what a return checks. For
			   a return with its own prompt or limit, add a sibling with `context: { reuse: <stage> }` and no agent or
			   role. A fork copies its conversation again on every visit. They use the session's
			   provider; a fresh stage is not a way to switch providers. When stages need different strengths, give
			   each a `role` (prefer `planner`, `builder`, `reviewer`): the user picks each role's model per
			   provider, so the workflow stays portable. Pin an `agents` entry only when the user names a model. A
			   conversation never switches model: only a stage that opens one (`fork` or `fresh`), or one in main,
			   names an agent or role, and a fork that names none runs on its source's model.
			   Group stages that belong together under one stage with `stages`, typically `fork` or `fresh`, so they
			   share one conversation and report to the one they sit in as a single stage. Its `outputs` copy its
			   stages' values (`pr: "{{pr.pr}}"`); a report worth reading is written by its last stage. Use `foreach`
			   with one reference to a `list` or `files` value to repeat a stage, alone or with its stages, once per
			   entry, each with its own conversations; `{{<stage>.item}}` and `{{<stage>.index}}` name the entry
			   inside it. From outside, a repeated stage's outputs hold one value per entry. Entries share the
			   worktree, so a file each entry writes needs `{{<stage>.index}}` in its name.
			5. Route with `then`: a sibling's id, or `done` to finish the list the stage is in, or a decision (`ask` +
			   `choices`, each answer naming the sibling it leads to). Stages without `then` move to the next sibling. Use `if` to run
			   a stage only when a yes/no question says so; a skipped stage falls through to the following one.
			   To end by running another workflow, add a top-level stage with `workflow: { id: <id>, args: … }`, the args filling its
			   inputs (it takes only `if` besides): reaching it finishes this run and starts that one in the same
			   session and conversation, with this run's documents and prompt. Nothing comes back, so put it last.
			   Continue in a shared tail (both built-ins end on `watch-pr`) instead of copying its prompt.
			6. Approvals are decisions the user answers: `by: user`, with choices such as `approve` → the next
			   stage and `revise` → this stage (an answer leading back to the stage reopens it with the user's
			   feedback). Put one wherever the user wants to sign off.
			7. Write questions around observable criteria, one concern per question. A decision answered by
			   the model (`by: model`, the default) runs on a model with no tools — it
			   may be a small decision model. It sees only its `ask` text with the `{{…}}` values filled in, the
			   stage's outputs, and the summary the agent gives at `completeStage`, including user feedback. An
			   `if` is asked before its stage runs, so it sees no outputs or summary: reference what it needs. When
			   `ask` references a `files` input or output, Weavie supplies its current text as separate evidence.
			   Any unreadable file sends the whole question to the user without a model call. Literal paths, paths
			   assembled from text, unreferenced files, URLs, and document links cause no reads. The model has no
			   commands or conversation history. Shape outputs for the decisions that read them, and explicitly
			   reference every needed file value. The model returns a choice with numeric confidence. Below
			   `workflow.decisionConfidence`
			   (default 0.7), refusal, failure, or an invalid answer asks the user. Model `if` and `then` may set
			   `confidence:` to override the threshold; user decisions cannot. No implicit `unsure` answer exists.
			   Choice values may be a destination or `{ then: stage, description: "plain-text criteria" }`.
			   The model sees only labels and descriptions, so describe every choice of a model decision
			   unless its labels are `yes` and `no`; a bare label such as `clean` makes it guess.
			8. Put `limit` on every model decision that can loop back: how many times in a row the model may
			   answer it before an answer that loops again asks the user. An answer that leaves the loop is
			   always taken.
			9. Never ask a model about something the run already knows, such as whether a stage was skipped or
			   an output exists; stage order and fixed `then` targets handle those.
			10. Declare `outputs` for anything a later stage needs, and reference it as `{{<stage>.<output>}}`; a stage
			   reads its siblings' and its enclosing stages' siblings' outputs, never those inside another stage;
			   reference what the run was started with as `{{run.prompt}}` and declared inputs as `{{inputs.<name>}}`.
			   The new-session composer offers only workflows that declare no `inputs`, so a workflow the user starts
			   from a prompt reads `{{run.prompt}}` and declares none; `inputs` are for runs an agent starts. A stage visited more than once overwrites its outputs,
			   so anything a later stage needs from every visit (such as each group's videos) must be written to a
			   file that persists, and the later stage reads it from there. Use `{{run.documents}}` for documents
			   shared across sessions: Weavie creates this folder outside worktrees; new and forked sessions inherit it,
			   including their workflow runs. No path input is needed. Report its files as absolute `files` outputs
			   when decisions need their contents. Documents survive completion and cancellation. Weavie deletes them when the last referencing
			   session is deleted or replaces its run; child sessions keep shared documents alive.
			11. Only put commands and flags in prompts that you've verified exist (check `--help`), and make sure
			   every file or value a stage uses is produced by an earlier stage and reachable where it's used.
			12. Before finishing, walk through a run stage by stage: what each stage receives, what it reports,
			   and what each decision can see.
			13. Before saving any new or changed workflow, pass the complete proposed YAML to `validateWorkflow` as
			   `text`. Fix every error and validate again until it reports `Valid.`, because later checks and all
			   warnings only run once structural errors are gone. Warnings are flags for judgment; you may ignore
			   intentional warnings. They never block saving or running. Flags identify unreferenced `files`
			   outputs, literal/composed paths that supply no file contents, and stage prompts that check on a timer
			   where an armed script should poll and wake the agent. Then save with your normal edit
			   or write tool, not a script.
			14. Once a run is done Weavie asks the agent for a closing summary for the user. Leave `summary` out for the
			   default request; set `summary: false` when the last stage already reports to the user, or text to ask
			   in your own words, which may reference only `{{run.prompt}}`, `{{run.documents}}` and `{{inputs.<name>}}`.
			15. Summarize the workflow's stages for the user and say where the file lives.
			""",
	};
}
