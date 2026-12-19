using System.Collections.Concurrent;
using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Mcp;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Messaging;
using Weavie.Hosting.Web;
using Xunit;
using static Weavie.Hosting.Tests.DesktopUpdateCoordinatorTests;

namespace Weavie.Hosting.Tests;

public sealed partial class DesktopUpdateDownloadTests {
	[Fact]
	public async Task RestartReviewsEveryLocalWindowAndRequiresConfirmationOfChangedWork() {
		LoginShellEnvironment.MarkImported();
		using var temp = new TempDirectory("desktop-restart-review");
		using var app = new Fixture("Off");
		using var services = app.CreateHostServices();
		await using var first = new RestartWindow(services, temp.CreateDirectory("first"));
		await using var second = new RestartWindow(services, temp.CreateDirectory("second"));
		await first.StartAsync();
		await second.StartAsync();
		first.Session.Status.Observe(new AgentTurnStopped(WillResume: true));
		second.Session.Status.Observe(new AgentPromptSubmitted(null, "private prompt"));
		second.Session.Shells.Primary!.Controller.EnsureStarted();
		var shell = Assert.Single(second.Platform.NoopLauncher.Created);
		var offer = await ReadyRestartOfferAsync(app);
		ConcurrentQueue<DesktopConfirmedRestart> restarts = new();
		app.Updater.RestartRequested += restarts.Enqueue;

		var original = await first.ReviewAsync(offer);
		Assert.Contains(original.Risks, row => row.Workspace == "first" && row.Reason.Contains("pending task", StringComparison.Ordinal));
		Assert.Contains(original.Risks, row => row.Workspace == "second" && row.Reason == "Agent is working");
		Assert.Contains(original.Risks, row => row.Workspace == "second" && row.Reason == "Terminal 1 is open");
		Assert.All(original.Risks, row => Assert.False(string.IsNullOrWhiteSpace(row.Session)));
		Assert.DoesNotContain(original.Risks, row => row.Reason.Contains("private prompt", StringComparison.Ordinal));
		Assert.Contains("expired", (await second.ConfirmAsync(original.Id)).Error, StringComparison.Ordinal);
		Assert.Empty(restarts);

		second.Session.Status.Observe(new AgentNotification("Claude needs your permission to use Bash"));
		shell.HasForegroundJob = true;
		var updated = ReadConfirmation(await first.ConfirmAsync(original.Id));
		var refreshed = Assert.IsType<DesktopRestartReview>(updated.Review);
		Assert.NotEqual(original.Id, refreshed.Id);
		Assert.Contains(refreshed.Risks, row => row.Workspace == "second" && row.Reason == "Agent is waiting for your input");
		Assert.Contains(refreshed.Risks, row => row.Workspace == "second" && row.Reason == "Terminal 1 has a foreground job");
		Assert.Contains("expired", (await first.ConfirmAsync(original.Id)).Error, StringComparison.Ordinal);
		Assert.Empty(restarts);

		Assert.Null(ReadConfirmation(await first.ConfirmAsync(refreshed.Id)).Review);
		await Wait.UntilAsync(() => !restarts.IsEmpty);
		var request = Assert.Single(restarts);
		Assert.Equal(offer, request.Offer);
		Assert.Equal(refreshed.Risks.AsEnumerable(), request.Work.Risks.Select(risk => risk.Row));
		Assert.Equal(offer, app.Updater.Status.ReadyToInstall);
		Assert.Equal(DesktopUpdateMode.Off, app.Updater.Preferences.Mode);
		Assert.Contains("expired", (await first.ConfirmAsync(refreshed.Id)).Error, StringComparison.Ordinal);
		Assert.Single(restarts);
	}

	[Fact]
	public async Task AWindowThatDoesNotAnswerCannotAuthorizeRestart() {
		LoginShellEnvironment.MarkImported();
		using var temp = new TempDirectory("desktop-restart-missing-window");
		using var app = new Fixture("Off");
		using var services = app.CreateHostServices();
		await using var first = new RestartWindow(services, temp.CreateDirectory("first"));
		await using var second = new RestartWindow(services, temp.CreateDirectory("second"));
		await first.StartAsync();
		await second.StartAsync();
		var offer = await ReadyRestartOfferAsync(app);
		var original = await first.ReviewAsync(offer);
		app.Updater.RestartRequested += _ => Assert.Fail("A missing window must prevent the restart.");

		int previousProbes = second.Probes;
		second.Bridge.RequestResponder = null;
		var pending = first.ConfirmAsync(original.Id);
		await Wait.UntilAsync(() => second.Probes > previousProbes);
		Assert.False(pending.IsCompleted);
		second.Bridge.Disconnect(WebPeer.Native);
		var failed = await pending;
		Assert.Contains("“second” window did not respond", failed.Error, StringComparison.Ordinal);
		Assert.Contains("expired", (await first.ConfirmAsync(original.Id)).Error, StringComparison.Ordinal);
		Assert.Equal(offer, app.Updater.Status.ReadyToInstall);

		await second.ConnectAsync();
		Assert.NotEqual(original.Id, (await first.ReviewAsync(offer)).Id);
	}

	private static async Task<DesktopInstallOffer> ReadyRestartOfferAsync(Fixture app) {
		var result = await app.Updater.CheckAsync(CancellationToken.None);
		var pending = app.Updater.DownloadAsync(result.Channel, 106, CancellationToken.None);
		var transfer = await app.Source.NextAsync();
		transfer.Complete();
		return Assert.IsType<DesktopInstallOffer>((await pending).ReadyToInstall);
	}

	private static DesktopRestartConfirmation ReadConfirmation(MessageEnvelope response) {
		Assert.Null(response.Error);
		return Assert.IsType<DesktopRestartConfirmation>(response.Payload.Deserialize(WireJson.Default.DesktopRestartConfirmation));
	}

	private sealed class RestartWindow : IAsyncDisposable {
		private readonly HostCore _core;
		internal FakeHostBridge Bridge { get; } = new();
		internal TestPlatform Platform { get; }
		internal HostSession Session => Assert.IsType<HostSession>(_core.WorkspaceSessionForTest);
		internal int Probes => Bridge.Posted.Count(json => MessageEnvelope.TryParse(json, out var message)
			&& message is { Kind: MessageKind.Request, Feature: "desktopUpdates", Name: "reviewWindow" });

		internal RestartWindow(HostServices services, string path) {
			Platform = new TestPlatform(Bridge) { Transport = HostTransport.Local };
			_core = new HostCore(Platform, services, path, WorkspaceHttpServerOptions.Native(path),
				UnavailableWorkspaceWebSocketBridge.Instance);
		}

		internal async Task StartAsync() {
			await _core.StartAsync();
			await ConnectAsync();
		}

		internal async Task ConnectAsync() {
			Bridge.RequestResponder = message => message is { Feature: "desktopUpdates", Name: "reviewWindow" }
				? new FakeWebResponse(JsonSerializer.SerializeToElement(EmptyPayload.Value, WireJson.Default.EmptyPayload), null)
				: null;
			Assert.Null((await RequestAsync(Bridge, "connection", "hello", new { })).Error);
		}

		internal async Task<DesktopRestartReview> ReviewAsync(DesktopInstallOffer offer) {
			var payload = JsonSerializer.SerializeToElement(offer, WireJson.Default.DesktopInstallOffer);
			var response = await RequestAsync(Bridge, "desktopUpdates", "reviewRestart", payload);
			Assert.Null(response.Error);
			return Assert.IsType<DesktopRestartReview>(response.Payload.Deserialize(WireJson.Default.DesktopRestartReview));
		}

		internal Task<MessageEnvelope> ConfirmAsync(Guid reviewId) =>
			RequestAsync(Bridge, "desktopUpdates", "requestRestart", new { reviewId });

		public ValueTask DisposeAsync() => _core.DisposeAsync();
	}
}
