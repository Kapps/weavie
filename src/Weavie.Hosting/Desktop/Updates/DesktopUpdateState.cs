using System.Text.Json.Serialization;

namespace Weavie.Hosting.Desktop.Updates;

/// <summary>What the updater is doing right now.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<UpdateWork>))]
internal enum UpdateWork {
	[JsonStringEnumMemberName("idle")] Idle,
	[JsonStringEnumMemberName("checking")] Checking,
	[JsonStringEnumMemberName("downloading")] Downloading,
	[JsonStringEnumMemberName("preparing")] Preparing,
}

/// <summary>One published build: its public version and internal build number.</summary>
internal sealed record UpdateBuild(string Version, int Build) {
	/// <inheritdoc/>
	public override string ToString() => $"{Version}.{Build}";
}

/// <summary>What a page shows about this device's updates.</summary>
internal sealed record DesktopUpdateState {
	/// <summary>The build now running.</summary>
	public required UpdateBuild Installed { get; init; }

	/// <summary>The <c>updates.mode</c> setting.</summary>
	public required string Mode { get; init; }

	/// <summary>The <c>updates.channel</c> setting.</summary>
	public required string Channel { get; init; }

	/// <summary>Why this copy can't update itself, or null when it can.</summary>
	public required string? Blocked { get; init; }

	/// <summary>The check, download or preparation to restart in progress.</summary>
	public UpdateWork Work { get; init; }

	/// <summary>Whether a check has answered since Weavie started.</summary>
	public bool Checked { get; init; }

	/// <summary>The newest build this device may move to, downloaded or not.</summary>
	public UpdateBuild? Available { get; init; }

	/// <summary>The verified download the next install uses.</summary>
	public UpdateBuild? Ready { get; init; }

	/// <summary>The newest build, while it is too new for the connected servers.</summary>
	public UpdateBuild? Held { get; init; }

	/// <summary>The names of the connected servers with loaded sessions.</summary>
	public IReadOnlyList<string> Servers { get; init; } = [];

	/// <summary>Why the last check or download failed.</summary>
	public string? Failure { get; init; }

	/// <summary>Whether <see cref="Ready"/> installs at the next quit.</summary>
	public bool OnQuit { get; init; }
}

/// <summary>What a page starts with: no state in a process that doesn't update, and the last install's result once.</summary>
internal sealed record DesktopUpdateOpened(DesktopUpdateState? State, UpdateOutcome? Outcome);

/// <summary>A page's request to look for an update, downloading what it finds if <paramref name="Download"/>.</summary>
internal sealed record UpdateCheck(bool Download);

/// <summary>A page's choice whether the next quit installs the downloaded update.</summary>
internal sealed record InstallOnQuitChoice(bool On);

/// <summary>Something restarting this device's Weavie would end: running work, an open question, or a terminal.</summary>
internal sealed record RestartRisk(string Window, string Session, string Reason);

/// <summary>A page's request to restart into <paramref name="Build"/>, having shown the user <paramref name="Accepted"/>.</summary>
internal sealed record RestartRequest(int Build, IReadOnlyList<RestartRisk> Accepted);

/// <summary>What the user still has to confirm before the restart; <paramref name="Restarting"/> once nothing is left.</summary>
internal sealed record RestartReview(bool Restarting, UpdateBuild Target, IReadOnlyList<RestartRisk> Risks);

/// <summary>The build of a connected server with loaded sessions; null once it has none.</summary>
internal sealed record ServerBuild(string Server, string Name, int? Build);

/// <summary>An open window: the work quitting would end in it, how it quits the app, and the servers it has loaded sessions on.</summary>
internal sealed record DesktopWindow(Func<IReadOnlyList<RestartRisk>> Risks, Action Quit) {
	/// <summary>By the page's id for the server.</summary>
	public Dictionary<string, ServerBuild> Servers { get; } = new(StringComparer.Ordinal);
}
