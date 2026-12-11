namespace Weavie.Core.Sessions;

/// <summary>What the caller of a session delete agreed to, so the host refuses a delete that would do more.</summary>
public enum SessionDeleteConsent {
	/// <summary>A clean worktree is removed; a delete that would lose work is refused.</summary>
	Clean,

	/// <summary>Uncommitted changes and commits no branch keeps may go with the worktree.</summary>
	LoseWork,

	/// <summary>Only the session goes; a delete that would remove its folder is refused.</summary>
	KeepFolder,
}

/// <summary>A session delete: which session, what it may cost, and why.</summary>
/// <param name="Id">The session to delete; a blank id names the invoking session.</param>
/// <param name="Consent">What the delete may cost.</param>
/// <param name="StopBackgroundWork">Whether running background work may be stopped.</param>
/// <param name="Reason">Why, required from an agent and recorded with the deletion.</param>
public sealed record SessionDeleteRequest(string? Id, SessionDeleteConsent Consent, bool StopBackgroundWork, string? Reason);
