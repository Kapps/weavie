using Weavie.Core.Commands;

namespace Weavie.Core.Sessions;

/// <summary>An encoded image included in the first input for a newly-created session.</summary>
public sealed record NewSessionAttachment {
	/// <summary>The client-generated attachment id, unique within the request.</summary>
	public required string Id { get; init; }

	/// <summary>The image MIME type.</summary>
	public required string Mime { get; init; }

	/// <summary>The encoded image bytes as base64.</summary>
	public required string DataB64 { get; init; }
}

/// <summary>Arguments for creating or attaching a session.</summary>
public sealed record NewSessionRequest {
	/// <summary>The required branch (and worktree) name.</summary>
	public string? Branch { get; init; }

	/// <summary>The folder of the repository (or of one of its worktrees) the session is created in; <c>null</c> means the invoking session's repository.</summary>
	public string? Repo { get; init; }

	/// <summary>The base to branch from: <c>"main"</c> (the repository's default branch) or <c>"source"</c> (the invoking session's HEAD); <c>null</c> means main. Ignored when <see cref="Existing"/> is set.</summary>
	public string? Base { get; init; }

	/// <summary>Optional text in the new session's first agent input, or the prompt of the <see cref="Workflow"/> run.</summary>
	public string? Prompt { get; init; }

	/// <summary>Images submitted atomically with <see cref="Prompt"/>.</summary>
	public IReadOnlyList<NewSessionAttachment> Attachments { get; set; } = [];

	/// <summary>A workflow id the new session starts running; its first stage is the session's first input.</summary>
	public string? Workflow { get; init; }

	/// <summary>The <see cref="Workflow"/>'s inputs, an object keyed by input name; <c>null</c> for none.</summary>
	public System.Text.Json.JsonElement? Inputs { get; init; }

	/// <summary>What to save for the <see cref="Workflow"/>'s roles as it starts: role to <c>{ model, options }</c> of the new session's provider; <c>null</c> for none.</summary>
	public System.Text.Json.JsonElement? Roles { get; init; }

	/// <summary>The provider for this new session; <c>null</c> means the host's default provider setting.</summary>
	public string? AgentProviderId { get; init; }

	/// <summary>The role the new session starts on; <c>null</c> means the default role.</summary>
	public string? Role { get; init; }

	/// <summary>A model of the provider the new session starts on with no role; exclusive with <see cref="Role"/>.</summary>
	public string? Model { get; init; }

	/// <summary>
	/// When true, <see cref="Branch"/> names an <em>existing</em> branch to check out into a new worktree
	/// (no new branch, no base); if a session already exists for it, the host switches to that instead.
	/// </summary>
	public bool Existing { get; init; }

	/// <summary>With <see cref="Existing"/>: the new session reopens the conversation of the session last deleted from its folder.</summary>
	public bool Resume { get; init; }

	/// <summary>
	/// When true, the session opens on the repository's own folder, not a worktree, and <see cref="Branch"/> is
	/// ignored; a session already on that folder is switched to.
	/// </summary>
	public bool Folder { get; init; }
}

/// <summary>Arguments for forking the invoking session into a new worktree off its HEAD.</summary>
public sealed record ForkSessionRequest {
	/// <summary>The required new branch (and worktree) name.</summary>
	public string? Branch { get; init; }

	/// <summary>The handoff brief seeded as the fork's first prompt (the forking Claude's own summary).</summary>
	public string? Handoff { get; init; }
}

/// <summary>
/// The host-side operations behind Weavie's session commands — create/fork/close spawn or tear down a
/// session's native window backend, so they're implemented per host and invoked through this seam.
/// </summary>
public interface ISessionHost {
	/// <summary>Creates a new session on its own worktree + branch, optionally seeding its first agent input.</summary>
	Task<CommandResult> NewSessionAsync(NewSessionRequest request, CancellationToken ct = default);

	/// <summary>Forks the invoking session into a new worktree off its HEAD, carrying a handoff brief.</summary>
	Task<CommandResult> ForkSessionAsync(ForkSessionRequest request, CancellationToken ct = default);

	/// <summary>
	/// Recreates an explicitly named session with a fresh conversation using the selected provider. Running
	/// background work refuses it, listing that work, unless <paramref name="stopBackgroundWork"/>.
	/// </summary>
	Task<CommandResult> RecreateSessionAsync(
		string? sessionId, string? agentProviderId, bool stopBackgroundWork, CommandInvocationContext context, CancellationToken ct = default);

	/// <summary>
	/// Replaces a loaded session's backend, resuming its conversation. Running background work refuses it, listing that
	/// work, unless <paramref name="stopBackgroundWork"/>.
	/// </summary>
	Task<CommandResult> ReloadSessionAsync(
		string? sessionId, bool stopBackgroundWork, CommandInvocationContext context, CancellationToken ct = default);

	/// <summary>Cancels the running operation <paramref name="operationId"/>.</summary>
	Task<CommandResult> CancelOperationAsync(string? operationId);

	/// <summary>Loads a dormant session's backend (by <paramref name="sessionId"/>) in the background, without switching to it.</summary>
	Task<CommandResult> LoadSessionAsync(string? sessionId, bool clearCorruptReview, CancellationToken ct = default);

	/// <summary>Opens the session on the workspace's home folder when there is none, and loads it.</summary>
	Task<CommandResult> OpenHomeSessionAsync(CancellationToken ct = default);

	/// <summary>Stops offering the repo at <paramref name="repo"/> for new sessions.</summary>
	Task<CommandResult> ForgetRepoAsync(string? repo, CancellationToken ct = default);

	/// <summary>
	/// Names the invoking session, or the given <paramref name="sessionId"/>, leaving its branch alone. A blank
	/// <paramref name="name"/> goes back to the branch's name.
	/// </summary>
	Task<CommandResult> RenameSessionAsync(string? sessionId, string? name, CancellationToken ct = default);

	/// <summary>Stops the setup or teardown command running in the worktree of the invoking session, or the given <paramref name="sessionId"/>.</summary>
	Task<CommandResult> StopSetupAsync(string? sessionId);

	/// <summary>Runs the repo's setup command again in the worktree of the invoking session, or the given <paramref name="sessionId"/>.</summary>
	Task<CommandResult> RunSetupAsync(string? sessionId, CancellationToken ct = default);

	/// <summary>
	/// Unloads the invoking session, or the given <paramref name="sessionId"/>, into a dormant chip while keeping its
	/// worktree. Running background work refuses it, listing that work, unless <paramref name="stopBackgroundWork"/>;
	/// live armed scripts refuse it, listing them, unless <paramref name="pauseScripts"/>.
	/// </summary>
	Task<CommandResult> UnloadSessionAsync(
		string? sessionId,
		bool stopBackgroundWork,
		bool pauseScripts,
		CommandInvocationContext context,
		CancellationToken ct = default);

	/// <summary>
	/// Deletes the session <paramref name="request"/> names, or the invoking one: removes its git worktree but keeps
	/// the branch, and records who deleted it and why. The request's consent bounds what it may cost: uncommitted
	/// changes need <see cref="SessionDeleteConsent.LoseWork"/>, and <see cref="SessionDeleteConsent.KeepFolder"/>
	/// refuses a worktree it would remove. A session on its repo's own folder (the home folder) is dropped and its
	/// folder kept. Running background work refuses it, listing that work, unless the request may stop it.
	/// </summary>
	Task<CommandResult> DeleteSessionAsync(
		SessionDeleteRequest request,
		CommandInvocationContext context,
		CancellationToken ct = default);

	/// <summary>
	/// Classifies a session's worktree for the delete confirm without deleting anything: the result's
	/// <see cref="CommandResult.DataJson"/> carries <c>{ state, label }</c> where <c>state</c> is
	/// <c>clean</c>/<c>untracked</c>/<c>modified</c>, so the UI can escalate the confirmation. The interactive
	/// delete classifies first, then deletes with <c>force</c> on confirm.
	/// </summary>
	Task<CommandResult> ClassifyDeleteAsync(string? sessionId, CancellationToken ct = default);
}
