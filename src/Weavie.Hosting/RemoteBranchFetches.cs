using Weavie.Core.Git;

namespace Weavie.Hosting;

/// <summary>
/// One repo's fetches of its remote branches. Sessions asking for the same branch share one fetch: a second one
/// writing the same remote-tracking ref would fail on its lock.
/// </summary>
internal sealed class RemoteBranchFetches {
	private readonly Lock _gate = new();
	private readonly Dictionary<RemoteBranch, Task> _running = [];

	/// <summary>Fetches <paramref name="branch"/>, joining a fetch of it already under way; a cancelled wait leaves the fetch running.</summary>
	public Task FetchAsync(string repositoryDirectory, RemoteBranch branch, CancellationToken ct) {
		lock (_gate) {
			if (!_running.TryGetValue(branch, out var fetch)) {
				fetch = Task.Run(() => RunAsync(repositoryDirectory, branch), CancellationToken.None);
				_running.Add(branch, fetch);
			}

			return fetch.WaitAsync(ct);
		}
	}

	private async Task RunAsync(string repositoryDirectory, RemoteBranch branch) {
		try {
			await GitService.WithinFetchTimeoutAsync(
				branch.Remote,
				bounded => new GitService().FetchBranchAsync(repositoryDirectory, branch.Remote, branch.Branch, bounded),
				CancellationToken.None).ConfigureAwait(false);
		} finally {
			lock (_gate) _running.Remove(branch);
		}
	}
}
