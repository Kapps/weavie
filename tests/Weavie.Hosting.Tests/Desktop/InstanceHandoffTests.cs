using System.Net.Sockets;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// The handover a second launch performs. Both ends run in this process, so the pipe itself is covered without
/// a window: the failure it prevents is a double-click booting a whole second Weavie.
/// </summary>
public sealed class InstanceHandoffTests {
	private const string App = "app";
	private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

	[Fact]
	public void PipeNameIsPerRootAndAppAndShortEnoughForAUnixSocket() {
		string first = InstanceProtocol.PipeName("/home/a/.weavie", App);

		Assert.NotEqual(first, InstanceProtocol.PipeName("/home/b/.weavie", App));
		Assert.NotEqual(first, InstanceProtocol.PipeName("/home/a/.weavie", "other"));
		Assert.Equal(first, InstanceProtocol.PipeName("/home/a/.weavie", App));
		// macOS caps sun_path at 104 bytes and prefixes a long TMPDIR, so the name itself must stay small.
		Assert.True(first.Length <= 32, first);
	}

	[Fact]
	public async Task ARunningInstanceTakesThePathsAndTheCallerExits() {
		using var root = NewRoot();
		var received = new TaskCompletionSource<IReadOnlyList<string>>(
			TaskCreationOptions.RunContinuationsAsynchronously);
		await using var server = Server(root, request => {
			received.TrySetResult(request.Paths);
			return new HandoffReply(true, string.Empty);
		});
		Assert.True(server.TryStart());

		var reply = await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None);

		Assert.True(reply is { Accepted: true });
		Assert.Equal(["/tmp/a.ts"], await received.Task.WaitAsync(Timeout));
	}

	[Fact]
	public async Task ADeclinedHandoverNamesTheWorkspaceTheCallerShouldBoot() {
		using var root = NewRoot();
		await using var server = Server(root, _ => new HandoffReply(false, "/repo"));
		Assert.True(server.TryStart());

		var reply = await InstanceClient.OfferAsync(root.Path, App, ["/repo/a.ts"], CancellationToken.None);

		Assert.Equal(new HandoffReply(false, "/repo"), reply);
	}

	[Fact]
	public async Task ASecondHandoverReusesTheBoundInstance() {
		// HookBridgeServer's hard-won invariant: disconnect between connections, never dispose, or the second
		// connect races an unlinked socket file.
		using var root = NewRoot();
		int handled = 0;
		await using var server = Server(root, _ => {
			Interlocked.Increment(ref handled);
			return new HandoffReply(true, string.Empty);
		});
		Assert.True(server.TryStart());

		Assert.True((await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None))?.Accepted);
		Assert.True((await InstanceClient.OfferAsync(root.Path, App, ["/tmp/b.ts"], CancellationToken.None))?.Accepted);
		Assert.Equal(2, handled);
	}

	[Fact]
	public async Task WithNoRunningInstanceTheCallerBootsItsOwn() {
		using var root = NewRoot();

		var reply = await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None);

		Assert.Null(reply);
	}

	[Fact]
	public async Task OnlyOneInstanceServesARoot() {
		// A second bind of the same name takes the endpoint over on Unix, so the first window would go deaf and
		// every later double-click would cold-boot another app.
		using var root = NewRoot();
		await using var owner = Server(root, _ => new HandoffReply(true, "owner"));
		await using var second = Server(root, _ => new HandoffReply(true, "second"));

		Assert.True(owner.TryStart());
		Assert.False(second.TryStart());
		Assert.True(second.HeldElsewhere);
		Assert.Equal("owner", (await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None))?.Root);
	}

	[Fact]
	public async Task TryStartDoesNotReturnUntilTheListenerPoolIsBound() {
		using var root = NewRoot();
		using var entered = new ManualResetEventSlim();
		using var release = new ManualResetEventSlim();
		int opened = 0;
		await using var server = new InstanceServer(
			root.Path,
			App,
			(_, _) => Task.FromResult(new HandoffReply(true, "owner")),
			_ => { },
			pipeName => {
				if (Interlocked.Increment(ref opened) == 1) {
					entered.Set();
					release.Wait();
				}
				return InstanceServer.OpenListener(pipeName);
			});

		var starting = Task.Run(server.TryStart);
		try {
			Assert.True(entered.Wait(Timeout));
			Assert.False(starting.IsCompleted);
		} finally {
			release.Set();
		}

		Assert.True(await starting.WaitAsync(Timeout));
		Assert.Equal(4, opened);
		Assert.Equal(
			"owner",
			(await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None))?.Root);
	}

	[Fact]
	public async Task APartialListenerBindFailureAlwaysReleasesTheRoot() {
		await AssertFailedStartReleasesRoot(new IOException("bind failed"), false);
		await AssertFailedStartReleasesRoot(
			new SocketException((int)SocketError.AddressAlreadyInUse),
			false);
		await AssertFailedStartReleasesRoot(new InvalidOperationException("unexpected"), true);
	}

	[Fact]
	public async Task TheActivationTokenTravelsWithTheHandover() {
		// The launch that received the click owns the compositor's token; the running window needs it to raise.
		using var root = NewRoot();
		Environment.SetEnvironmentVariable("XDG_ACTIVATION_TOKEN", "token-123");
		try {
			var seen = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
			await using var server = Server(root, request => {
				seen.TrySetResult(request.ActivationToken);
				return new HandoffReply(true, string.Empty);
			});
			Assert.True(server.TryStart());

			await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None);

			Assert.Equal("token-123", await seen.Task.WaitAsync(Timeout));
		} finally {
			Environment.SetEnvironmentVariable("XDG_ACTIVATION_TOKEN", null);
		}
	}

	[Fact]
	public async Task AThrowingHandlerHangsUp() {
		// Declining would say the app is quitting, and waiting out the deadline would keep the launch from saying anything.
		using var root = NewRoot();
		await using var server = Server(root, _ => throw new InvalidOperationException("boom"));
		Assert.True(server.TryStart());

		Assert.Null(await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None));
	}

	private static TempDirectory NewRoot() => new("weavie-instance");

	private static InstanceServer Server(TempDirectory root, Func<HandoffRequest, HandoffReply> handle) =>
		new(root.Path, App, (request, _) => Task.FromResult(handle(request)), _ => { });

	private static async Task AssertFailedStartReleasesRoot(Exception failure, bool throws) {
		using var root = NewRoot();
		int opened = 0;
		await using var failed = new InstanceServer(
			root.Path,
			App,
			(_, _) => Task.FromResult(new HandoffReply(true, "failed")),
			_ => { },
			pipeName => Interlocked.Increment(ref opened) == 2
				? throw failure
				: InstanceServer.OpenListener(pipeName));
		if (throws) {
			Assert.Same(
				failure,
				Assert.Throws(failure.GetType(), () => {
					failed.TryStart();
				}));
		} else {
			Assert.False(failed.TryStart());
			Assert.False(failed.HeldElsewhere);
		}

		await using var replacement = Server(root, _ => new HandoffReply(true, "replacement"));
		Assert.True(replacement.TryStart());
		Assert.Equal(
			"replacement",
			(await InstanceClient.OfferAsync(root.Path, App, ["/tmp/a.ts"], CancellationToken.None))?.Root);
	}
}
