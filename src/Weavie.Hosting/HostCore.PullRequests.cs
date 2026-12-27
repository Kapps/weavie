using System.Diagnostics;
using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Editor;
using Weavie.Core.Git;
using Weavie.Core.Review;
using Weavie.Core.Sessions;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

public sealed partial class HostCore {
	private async Task<PullRequestWire[]> ListPullRequestsAsync(
		HostSession session,
		string query,
		CancellationToken ct) {
		if (await ResolveOriginRepoAsync(session, ct).ConfigureAwait(false) is not { } repo) {
			throw new InvalidOperationException(NoGitHubOrigin(session));
		}

		var pullRequests = string.IsNullOrWhiteSpace(query)
			? await _pullRequests.ListOpenAsync(repo, ct).ConfigureAwait(false)
			: await _pullRequests.SearchAsync(repo, query, ct).ConfigureAwait(false);
		return [.. pullRequests.Select(ToWire)];
	}

	private async Task<PullRequestWire?> GetPullRequestAsync(
		HostSession session,
		PullRequestReference request,
		CancellationToken ct) {
		if (request.Number <= 0) {
			return null;
		}

		var (_, repo) = await PullRequestRepoAsync(session, request, ct).ConfigureAwait(false);
		return await _pullRequests.GetAsync(repo, request.Number, ct).ConfigureAwait(false) is { } pullRequest
			? ToWire(pullRequest)
			: null;
	}

	private async Task<CommandResult> OpenPullRequestAsync(
		HostSession source,
		PullRequestReference request,
		CancellationToken ct) {
		if (request.Number <= 0) {
			return CommandResult.Failure("A pull request number is required.");
		}

		long started = Stopwatch.GetTimestamp();
		void Step(string step) =>
			Console.WriteLine($"[pr-open] #{request.Number} {step} +{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}ms");

		(string Root, RepoRef Origin) home;
		try {
			home = await PullRequestRepoAsync(source, request, ct).ConfigureAwait(false);
		} catch (InvalidOperationException ex) {
			return CommandResult.Failure(ex.Message);
		}

		var (root, repo) = home;
		PullRequestSummary? pullRequest;
		try {
			pullRequest = await _pullRequests
				.GetAsync(repo, request.Number, ct)
				.ConfigureAwait(false);
		} catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException) {
			return CommandResult.Failure($"Couldn't open PR #{request.Number}: {ex.Message}");
		}

		if (pullRequest is null || string.IsNullOrWhiteSpace(pullRequest.HeadRef)) {
			return CommandResult.Failure(
				$"PR #{request.Number} wasn't found in {repo.Owner}/{repo.Name}.");
		}

		Step("found on GitHub");
		string headRef = pullRequest.HeadRef;
		if (!GitService.IsValidBranchName(headRef)) {
			return CommandResult.Failure(
				$"PR #{request.Number} has an unexpected branch name ('{headRef}').");
		}

		bool opensNewSession;
		string? leftBehind;
		try {
			leftBehind = await PreparePullRequestBranchAsync(root, pullRequest, ct).ConfigureAwait(false);
			opensNewSession = await SlotOnBranchAsync(root, headRef, ct).ConfigureAwait(false) is null;
		} catch (GitException ex) {
			return CommandResult.Failure(
				$"Couldn't fetch PR #{request.Number} ('{headRef}'): {ex.Message}");
		}

		Step("branch ready");
		var created = await NewSessionAsync(
			source.Address,
			new NewSessionRequest {
				Branch = headRef,
				Repo = root,
				Existing = true,
				Prompt = opensNewSession && _settings.RequireBool(CoreSettings.PullRequestAutoReviewPrompt)
					? SeedPrompt(request.Number, pullRequest.Title, pullRequest.Url)
					: null,
			},
			SourceDevice,
			ct).ConfigureAwait(false);
		if (!created.Ok) {
			return created;
		}

		// The session the open answered with is the one reviewed, whatever its label says.
		var opened = JsonSerializer.Deserialize(created.DataJson ?? "null", WireJson.Default.SessionActivation);
		if (opened is null || _sessions?.Find(opened.Id)?.Session is not { } target) {
			return CommandResult.Failure(
				$"Opened PR #{request.Number}, but its session failed to load.");
		}

		Step("session created");
		string? reviewError = await ArmPrReviewAsync(
			target,
			request.Number,
			headRef,
			pullRequest.BaseRef,
			ct).ConfigureAwait(false);
		Step("review armed");
		// A session already on the branch may have last looked at an older head.
		target.PullRequestStatus.RequestRefresh();
		return reviewError is null
			? CommandResult.Success(leftBehind, created.DataJson)
			: CommandResult.Failure(reviewError, created.DataJson);
	}

	private async Task<string?> ArmPrReviewAsync(
		HostSession session,
		int number,
		string headRef,
		string baseRef,
		CancellationToken ct) {
		string worktree = session.WorkspaceRoot;
		var git = new GitService();
		var repo = await ResolveOriginRepoAsync(session, ct).ConfigureAwait(false);
		string target = $"origin/{baseRef}";
		string? failure = null;
		try {
			// The local copy of the base branch may not exist yet, so unlike a local diff this waits for its fetch.
			var fetched = await FetchReviewBaseAsync(session, target, new RemoteBranch("origin", baseRef), ct).ConfigureAwait(false);
			// The page activates this PR's session as this request's answer, landing on its overview.
			var listed = await StartReviewAsync(session, async token => {
				if (await git.MergeBaseAsync(worktree, target, headRef, token).ConfigureAwait(false) is { } mergeBase) {
					return new ReviewContext(number, $"PR #{number}", mergeBase, repo, worktree, target, headRef);
				}

				failure = $"Opened PR #{number}, but couldn't compute its diff against its base: "
					+ (fetched.Error ?? "its head shares no history with it");
				return null;
			}, ct).ConfigureAwait(false);
			if (listed.Refusal is { } refusal) NotifyResult(session, () => refusal);
			return failure;
		} catch (Exception ex) when (ex is GitException or IOException or UnauthorizedAccessException) {
			return $"Opened PR #{number}, but couldn't compute its diff: {ex.Message}";
		}
	}

	private static string NoGitHubOrigin(HostSession session) =>
		$"The 'origin' of '{session.Repo.Label}' isn't a recognized GitHub repository.";

	/// <summary>
	/// Where <paramref name="request"/> is opened, with its origin: the source session's repo, or for a URL of
	/// another repository, the workspace's repo with that origin.
	/// </summary>
	private async Task<(string Root, RepoRef Origin)> PullRequestRepoAsync(
		HostSession source,
		PullRequestReference request,
		CancellationToken ct) {
		bool named = !string.IsNullOrEmpty(request.Owner) && !string.IsNullOrEmpty(request.Repo);
		var own = await ResolveOriginRepoAsync(source, ct).ConfigureAwait(false);
		if (own is not null && (!named || Names(request, own))) {
			return (source.Repo.Root, own);
		}

		if (!named) {
			throw new InvalidOperationException(NoGitHubOrigin(source));
		}

		foreach (string root in RepoRoots().Where(Directory.Exists)) {
			if (await ResolveRemoteRepoAsync(root, "origin", ct).ConfigureAwait(false) is { } origin && Names(request, origin)) {
				return (root, origin);
			}
		}

		throw new InvalidOperationException(
			$"PR #{request.Number} is in {request.Owner}/{request.Repo}, which isn't a repository of this workspace.");
	}

	// A remote is the same from every worktree of a repo, so it is asked of the session's own.
	private static Task<RepoRef?> ResolveOriginRepoAsync(HostSession session, CancellationToken ct) =>
		ResolveRemoteRepoAsync(session.WorkspaceRoot, "origin", ct);

	private static async Task<RepoRef?> ResolveRemoteRepoAsync(string folder, string remote, CancellationToken ct) {
		try {
			string? url = await new GitService()
				.GetRemoteUrlAsync(folder, remote, ct)
				.ConfigureAwait(false);
			return RepoRef.FromRemoteUrl(url);
		} catch (GitException) {
			return null;
		}
	}

	private static bool Names(PullRequestReference request, RepoRef repo) =>
		request.Owner.Equals(repo.Owner, StringComparison.OrdinalIgnoreCase)
		&& request.Repo.Equals(repo.Name, StringComparison.OrdinalIgnoreCase);

	private static PullRequestWire ToWire(PullRequestSummary pullRequest) =>
		new(
			pullRequest.Number,
			pullRequest.Title,
			pullRequest.Author,
			pullRequest.HeadRef,
			pullRequest.Url,
			pullRequest.IsDraft);

	private static string SeedPrompt(int number, string title, string url) {
		string header = string.IsNullOrWhiteSpace(title) ? $"PR #{number}" : $"PR #{number}: {title}";
		string link = string.IsNullOrWhiteSpace(url) ? string.Empty : $"\n{url}";
		return $"You're checked out on the branch for {header}.{link}\n\n"
			+ "This is a REVIEW-ONLY session. Look over the changes on this branch and give me your review — "
			+ "what's good, what's risky, what could be improved. Do NOT edit, create, or delete any files, and do "
			+ "NOT run any commands that modify the branch, unless I explicitly ask you to make a change.\n\n"
			+ "Report each finding with the addReviewHint tool so it appears inline at its line; keep your chat "
			+ "reply to an overall summary.";
	}

	internal sealed record PullRequestReference(int Number, string Owner, string Repo);

	internal sealed record PullRequestWire(
		int Number,
		string Title,
		string Author,
		string HeadRef,
		string Url,
		bool Draft);
}
