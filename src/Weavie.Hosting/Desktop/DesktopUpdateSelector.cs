using System.Text.Json.Serialization;

namespace Weavie.Hosting.Desktop;

/// <summary>The desktop release feed selected on this device.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DesktopUpdateChannel>))]
internal enum DesktopUpdateChannel {
	Stable,
	Latest,
}

/// <summary>Verified builds offered by each feed. Latest has only one offer.</summary>
internal sealed record DesktopUpdateOffers(IReadOnlyList<int> Stable, int? Latest);

/// <summary>A remote worker build and its loaded session membership, including retained observations.</summary>
internal readonly record struct DesktopWorkerBuild(int Build, bool HasLoadedSessions);

/// <summary>The eligible build, newest offer on the selected channel and any Stable worker ceiling.</summary>
internal readonly record struct DesktopUpdateSelection(int? Build, int? NewestBuild, int? WorkerCeiling);

/// <summary>Selects a desktop build from the current offers and worker observations.</summary>
internal static class DesktopUpdateSelector {
	/// <summary>Chooses the highest eligible build above the installed build on the selected channel.</summary>
	internal static DesktopUpdateSelection Select(
		int installedBuild, DesktopUpdateChannel channel, DesktopUpdateOffers offers,
		IReadOnlyList<DesktopWorkerBuild> workers, bool ignoreServerVersions) {
		ArgumentOutOfRangeException.ThrowIfNegative(installedBuild);
		if (installedBuild == 0) {
			return default;
		}

		return channel switch {
			DesktopUpdateChannel.Stable => SelectStable(installedBuild, offers.Stable, ignoreServerVersions ? null : WorkerCeiling(workers)),
			DesktopUpdateChannel.Latest => new DesktopUpdateSelection(
				offers.Latest > installedBuild ? offers.Latest : null, offers.Latest, null),
			_ => throw new ArgumentOutOfRangeException(nameof(channel), channel, "Unknown desktop update channel."),
		};
	}

	private static DesktopUpdateSelection SelectStable(int installedBuild, IReadOnlyList<int> stableBuilds, int? ceiling) {
		int? newest = null;
		int? eligible = null;
		foreach (int build in stableBuilds) {
			if (newest is null || build > newest) {
				newest = build;
			}

			if (build > installedBuild && (ceiling is null || build <= ceiling) && (eligible is null || build > eligible)) {
				eligible = build;
			}
		}

		return new DesktopUpdateSelection(eligible, newest, ceiling);
	}

	private static int? WorkerCeiling(IReadOnlyList<DesktopWorkerBuild> workers) {
		int? ceiling = null;
		foreach (var worker in workers) {
			if (worker.HasLoadedSessions && (ceiling is null || worker.Build > ceiling)) {
				ceiling = worker.Build;
			}
		}

		return ceiling;
	}
}
