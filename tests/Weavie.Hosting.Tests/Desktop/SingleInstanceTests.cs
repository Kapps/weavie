using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>What a launch becomes, depending on the process that already has the app.</summary>
public sealed class SingleInstanceTests : IDisposable {
	private const string App = "app";
	private static readonly TimeSpan QuitLimit = TimeSpan.FromSeconds(10);

	private readonly TempDirectory _root = new("weavie-single");

	[Fact]
	public async Task TheFirstLaunchIsTheApp() {
		await using var server = Server(accepts: true);

		Assert.Equal(LaunchRole.App, await EnterAsync(server));
	}

	[Fact]
	public async Task ALaterLaunchHandsItselfOver() {
		await using var running = Server(accepts: true);
		Assert.True(running.TryStart());
		await using var later = Server(accepts: true);

		Assert.Equal(LaunchRole.HandedOver, await EnterAsync(later));
	}

	[Fact]
	public async Task ALaunchDuringQuitWaitsAndTakesOver() {
		var quitting = Server(accepts: false);
		Assert.True(quitting.TryStart());
		await using var later = Server(accepts: true);
		int offers = 0;

		var role = await SingleInstance.EnterAsync(
			later,
			async () => {
				var reply = await OfferAsync();
				if (++offers == 2) {
					await quitting.DisposeAsync();
				}
				return reply;
			},
			QuitLimit,
			CancellationToken.None);

		Assert.Equal(LaunchRole.App, role);
		Assert.Equal(2, offers);
	}

	[Fact]
	public async Task ARunningAppThatNeverAnswersIsReported() {
		await using var stuck = Server(accepts: true);
		Assert.True(stuck.TryStart());
		await using var later = Server(accepts: true);

		Assert.Equal(
			LaunchRole.Unanswered,
			await SingleInstance.EnterAsync(later, () => Task.FromResult<HandoffReply?>(null), QuitLimit, CancellationToken.None));
	}

	[Fact]
	public async Task ARunningAppThatNeverFinishesQuittingIsReported() {
		await using var stuck = Server(accepts: false);
		Assert.True(stuck.TryStart());
		await using var later = Server(accepts: true);

		Assert.Equal(
			LaunchRole.Unanswered,
			await SingleInstance.EnterAsync(later, OfferAsync, TimeSpan.Zero, CancellationToken.None));
	}

	public void Dispose() => _root.Dispose();

	private Task<LaunchRole> EnterAsync(InstanceServer server) => SingleInstance.EnterAsync(server, OfferAsync, QuitLimit, CancellationToken.None);

	private Task<HandoffReply?> OfferAsync() => InstanceClient.OfferAsync(_root.Path, App, [], CancellationToken.None);

	private InstanceServer Server(bool accepts) =>
		new(_root.Path, App, (_, _) => Task.FromResult(new HandoffReply(accepts, string.Empty)), _ => { });
}
