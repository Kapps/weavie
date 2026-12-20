using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class DesktopWorkerObservationsTests {
	private const string Worker = "remote:atlas";

	[Fact]
	public void StartupWaitsForOpenConnectionsToReportTheirFirstCatalog() {
		var observations = new DesktopWorkerObservations();
		using var window = observations.OpenWindow();
		int changes = 0;
		observations.Changed += () => changes++;
		Assert.False(observations.Current.AwaitingCatalogs);
		Assert.Empty(observations.Current.Workers);

		Opening(window, Worker);
		Opening(window, "remote:other");
		Assert.True(observations.Current.AwaitingCatalogs);
		Catalog(window, Worker, "one", 104, true);
		Assert.True(observations.Current.AwaitingCatalogs);
		AssertBuilds(observations, 104);
		Dropped(window, "remote:other");

		Assert.False(observations.Current.AwaitingCatalogs);
		Assert.Equal(3, changes);
	}

	[Fact]
	public void DuplicateConnectionsContributeOneWorkerAndUnionLoadedMembership() {
		var observations = new DesktopWorkerObservations();
		using var first = observations.OpenWindow();
		using var second = observations.OpenWindow();
		Connect(first, Worker, "one", 104, true);
		Opening(second, Worker);
		Assert.False(observations.Current.AwaitingCatalogs);
		Catalog(second, Worker, "one", 104, false);
		AssertBuilds(observations, 104);
		Catalog(second, Worker, "one", 104, true);
		Connect(second, "remote:other", "two", 108, true);
		AssertBuilds(observations, 104, 108);

		first.Dispose();
		AssertBuilds(observations, 104, 108);
		second.Dispose();
		AssertBuilds(observations);
	}

	[Fact]
	public void DisconnectRetainsTheCeilingAndReconnectReplacesTheBuild() {
		var observations = new DesktopWorkerObservations();
		using var window = observations.OpenWindow();
		Connect(window, Worker, "one", 104, true);
		Dropped(window, Worker);
		AssertBuilds(observations, 104);
		Assert.False(observations.Current.AwaitingCatalogs);
		Catalog(window, Worker, "one", 104, false);
		AssertBuilds(observations, 104);

		Opening(window, Worker);
		Assert.True(observations.Current.AwaitingCatalogs);
		Catalog(window, Worker, "two", 106, true);
		Assert.False(observations.Current.AwaitingCatalogs);
		AssertBuilds(observations, 106);
		var selection = DesktopUpdateSelector.Select(104, DesktopUpdateChannel.Stable, new DesktopUpdateOffers([106, 110], null),
			observations.Current.Workers, false);
		Assert.Equal(106, selection.Build);
	}

	[Fact]
	public void ConfirmedUnloadClearsRetainedSessionsAcrossWindows() {
		var observations = new DesktopWorkerObservations();
		using var first = observations.OpenWindow();
		using var second = observations.OpenWindow();
		Connect(first, Worker, "one", 108, true);
		Connect(second, Worker, "one", 108, true);
		Dropped(second, Worker);
		AssertBuilds(observations, 108);

		Catalog(first, Worker, "one", 108, false);
		AssertBuilds(observations);
		first.Dispose();
		AssertBuilds(observations);
	}

	[Fact]
	public void ALateHelloAndCatalogFromTheOldWorkerCannotRestoreItsCeiling() {
		var observations = new DesktopWorkerObservations();
		using var first = observations.OpenWindow();
		using var second = observations.OpenWindow();
		Opening(first, Worker);
		Connect(second, Worker, "new", 106, true);
		Catalog(first, Worker, "old", 110, true);
		Catalog(first, Worker, "old", 110, true);
		AssertBuilds(observations, 106);
		second.Dispose();
		AssertBuilds(observations);
	}

	[Fact]
	public void ExplicitRemovalAndFreshLaunchClearDisconnectedObservations() {
		var observations = new DesktopWorkerObservations();
		using var first = observations.OpenWindow();
		using var second = observations.OpenWindow();
		Connect(first, Worker, "one", 104, true);
		Connect(second, Worker, "one", 104, true);
		Dropped(first, Worker);
		Dropped(second, Worker);
		AssertBuilds(observations, 104);
		AssertBuilds(new DesktopWorkerObservations());

		first.ForgetBackend(Worker);
		AssertBuilds(observations);
		Catalog(second, Worker, "one", 104, true);
		AssertBuilds(observations);
	}

	[Fact]
	public void ALoadedDevelopmentWorkerContributesBuildZero() {
		var observations = new DesktopWorkerObservations();
		using var window = observations.OpenWindow();
		Connect(window, Worker, "dev", 0, true);
		AssertBuilds(observations, 0);
		Catalog(window, Worker, "dev", 0, false);
		AssertBuilds(observations);
	}

	private static void Connect(DesktopWorkerObservations.Window window, string id, string incarnation, int build, bool loaded) {
		Opening(window, id);
		Catalog(window, id, incarnation, build, loaded);
	}

	private static void Opening(DesktopWorkerObservations.Window window, string id) => window.Report(new DesktopWorkerReport(id, "opening", null));
	private static void Dropped(DesktopWorkerObservations.Window window, string id) => window.Report(new DesktopWorkerReport(id, "dropped", null));

	private static void Catalog(DesktopWorkerObservations.Window window, string id, string incarnation, int build, bool loaded) =>
		window.Report(new DesktopWorkerReport(id, "catalog", new DesktopWorkerCatalog(incarnation, $"1.2.3.{build}", loaded)));

	private static void AssertBuilds(DesktopWorkerObservations observations, params int[] builds) =>
		Assert.Equal(builds, observations.Current.Workers.Select(worker => worker.Build));
}
