using System.Collections.Concurrent;
using System.Text;
using Weavie.Core.Lsp;
using Weavie.Hosting.Messaging;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// Unit tests for <see cref="LspController"/> at the <see cref="ILspServerLauncher"/> seam: a fake launcher
/// returns a scripted server, so the host's multiplex/lifecycle logic is exercised without spawning a process or
/// opening a socket. The recipe's candidate is <c>dotnet</c> (on PATH wherever tests run) so
/// <see cref="ServerResolver"/> resolves a command and the fake launcher is reached.
/// </summary>
public sealed class LspControllerTests {
	private static readonly LanguageServerDescriptor FakeRecipe = new() {
		Id = "fake",
		DisplayName = "Fake",
		LanguageIds = ["fake"],
		FileExtensions = [".fake"],
		Candidates = [new("dotnet", [])],
	};

	private static LanguageServerDescriptor? Resolve(string selector) => selector == "fake" ? FakeRecipe : null;

	private static SessionMessageBus NewBus(FakeHostBridge bridge) =>
		new(
			new SessionAddress("lsp-test", Guid.NewGuid().ToString("n")),
			bridge.Broadcast,
			bridge.Send,
			_ => { });

	private static LspController NewController(
		FakeHostBridge bridge,
		ILspServerLauncher launcher,
		out MessagePeer peer) {
		var bus = NewBus(bridge);
		peer = bus.Peer(WebPeer.Native);
		return new LspController(Path.GetTempPath(), launcher, Resolve, _ => { });
	}

	[Fact]
	public void Start_then_data_round_trips_through_the_server() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = NewController(bridge, launcher, out var peer);

		Assert.True(controller.Start(peer, "fake", "ch1", out _));
		Assert.Single(launcher.Servers);

		controller.Data(peer, "ch1", Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"method":"x"}"""));
		Assert.Equal("""{"jsonrpc":"2.0","id":1,"method":"x"}""", launcher.Servers[0].LastWrittenText());

		launcher.Servers[0].RaiseFrame(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"result":42}"""));
		var data = bridge.LastEvent("lsp", "data");
		Assert.True(data.HasValue);
		Assert.Equal("ch1", data!.Value.GetProperty("channel").GetString());
		Assert.Equal(42, data.Value.GetProperty("payload").GetProperty("result").GetInt32());
	}

	[Fact]
	public async Task Server_exit_posts_lsp_exit_and_reaps() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = NewController(bridge, launcher, out var peer);
		Assert.True(controller.Start(peer, "fake", "ch1", out _));

		launcher.Servers[0].RaiseExited(3);

		var exit = await Wait.ForAsync(() => bridge.LastEvent("lsp", "exit"));
		Assert.Equal("ch1", exit.GetProperty("channel").GetString());
		Assert.Equal(3, exit.GetProperty("code").GetInt32());
		await Wait.UntilAsync(() => launcher.Servers[0].Disposed);
	}

	[Fact]
	public void Duplicate_channel_posts_lsp_exit_and_leaves_the_live_server_alone() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = NewController(bridge, launcher, out var peer);
		Assert.True(controller.Start(peer, "fake", "ch1", out _));

		Assert.False(controller.Start(peer, "fake", "ch1", out string? error));

		Assert.Single(launcher.Servers);
		Assert.False(launcher.Servers[0].Disposed);
		Assert.Contains("already bound", error);
	}

	[Fact]
	public async Task DropOtherEpochs_reaps_only_channels_from_other_page_instances() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = NewController(bridge, launcher, out var peer);
		Assert.True(controller.Start(peer, "fake", "lsp1-oldpage", out _));
		Assert.True(controller.Start(peer, "fake", "lsp2-newpage", out _));

		await controller.DropOtherEpochsAsync(peer, "newpage");

		// The reaped channel routes nothing; the current page's channel still round-trips.
		controller.Data(peer, "lsp1-oldpage", Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":9,"method":"x"}"""));
		controller.Data(peer, "lsp2-newpage", Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":9,"method":"x"}"""));
		Assert.Empty(launcher.Servers[0].WrittenTexts());
		Assert.Equal("""{"jsonrpc":"2.0","id":9,"method":"x"}""", launcher.Servers[1].LastWrittenText());

		// The reap posts lsp.exit after disposing so a still-live sibling page's client learns and reconnects.
		var exit = bridge.LastEvent("lsp", "exit");
		Assert.True(exit.HasValue);
		Assert.Equal("lsp1-oldpage", exit!.Value.GetProperty("channel").GetString());
		Assert.True(launcher.Servers[0].Disposed);
		Assert.False(launcher.Servers[1].Disposed);
	}

	[Fact]
	public void EqualChannelIdsFromDifferentPeersOwnIndependentServersAndReplies() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var bus = NewBus(bridge);
		var first = bus.Peer(new WebPeer("page-a"));
		var second = bus.Peer(new WebPeer("page-b"));
		var controller = new LspController(Path.GetTempPath(), launcher, Resolve, _ => { });
		Assert.True(controller.Start(first, "fake", "same", out _));
		Assert.True(controller.Start(second, "fake", "same", out _));
		bridge.Clear();

		launcher.Servers[0].RaiseFrame(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"result":"a"}"""));
		launcher.Servers[1].RaiseFrame(Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","id":1,"result":"b"}"""));

		Assert.Equal([new WebPeer("page-a"), new WebPeer("page-b")], bridge.Sent.Select(message => message.Peer));
	}

	[Fact]
	public async Task DisconnectReapsOnlyTheDisconnectedPeersChannels() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var bus = NewBus(bridge);
		var first = bus.Peer(new WebPeer("page-a"));
		var second = bus.Peer(new WebPeer("page-b"));
		var controller = new LspController(Path.GetTempPath(), launcher, Resolve, _ => { });
		Assert.True(controller.Start(first, "fake", "a", out _));
		Assert.True(controller.Start(second, "fake", "b", out _));

		await controller.DisconnectAsync(first);
		controller.Data(second, "b", Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","method":"still-live"}"""));

		Assert.True(launcher.Servers[0].Disposed);
		Assert.False(launcher.Servers[1].Disposed);
		Assert.Contains("still-live", launcher.Servers[1].LastWrittenText());
	}

	[Fact]
	public void StartForADisconnectedPeerLaunchesNothing() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var bus = NewBus(bridge);
		var page = new WebPeer("page-a");
		var peer = bus.Peer(page);
		var controller = new LspController(Path.GetTempPath(), launcher, Resolve, _ => { });
		bus.Disconnect(page);

		Assert.False(controller.Start(peer, "fake", "a", out _));

		Assert.Empty(launcher.Servers);
		controller.Data(peer, "a", Encoding.UTF8.GetBytes("""{"jsonrpc":"2.0","method":"dropped"}"""));
	}

	[Fact]
	public async Task EpochCleanupCannotReapAnotherPeersSiblingChannel() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var bus = NewBus(bridge);
		var first = bus.Peer(new WebPeer("page-a"));
		var second = bus.Peer(new WebPeer("page-b"));
		var controller = new LspController(Path.GetTempPath(), launcher, Resolve, _ => { });
		Assert.True(controller.Start(first, "fake", "a-old", out _));
		Assert.True(controller.Start(first, "fake", "a-new", out _));
		Assert.True(controller.Start(second, "fake", "b-old", out _));
		bridge.Clear();

		await controller.DropOtherEpochsAsync(first, "new");

		Assert.True(launcher.Servers[0].Disposed);
		Assert.False(launcher.Servers[1].Disposed);
		Assert.False(launcher.Servers[2].Disposed);
		var (exitPeer, exitJson) = Assert.Single(bridge.Sent);
		Assert.Equal(new WebPeer("page-a"), exitPeer);
		Assert.True(MessageEnvelope.TryParse(exitJson, out var envelope));
		Assert.Equal("a-old", envelope!.Payload.GetProperty("channel").GetString());
	}

	[Fact]
	public void Unknown_recipe_fails_start_without_spawning() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = NewController(bridge, launcher, out var peer);

		Assert.False(controller.Start(peer, "nope", "ch1", out string? error));

		Assert.Empty(launcher.Servers);
		Assert.Contains("recipe", error);
	}

	[Fact]
	public void Server_not_on_path_fails_start_without_spawning() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = new LspController(
			Path.GetTempPath(), launcher,
			_ => new LanguageServerDescriptor {
				Id = "ghost",
				DisplayName = "Ghost",
				LanguageIds = ["ghost"],
				FileExtensions = [".ghost"],
				Candidates = [new("weavie-no-such-language-server-xyz", [])],
			},
			_ => { });
		var bus = new SessionMessageBus(
			new SessionAddress("lsp-test", Guid.NewGuid().ToString("n")),
			bridge.Broadcast,
			bridge.Send,
			_ => { });
		var peer = bus.Peer(WebPeer.Native);

		Assert.False(controller.Start(peer, "ghost", "ch1", out string? error));

		Assert.Empty(launcher.Servers);
		Assert.Equal("Ghost language server not found (tried weavie-no-such-language-server-xyz)", error);
	}

	[Fact]
	public void Start_logs_the_command_it_launches() {
		// The server's supervisor logs from its own thread while the test reads.
		var log = new ConcurrentQueue<string>();
		var bus = NewBus(new FakeHostBridge());
		var controller = new LspController(
			Path.GetTempPath(), new FakeLauncher(), _ => FakeRecipe with { Candidates = [new("dotnet", ["--stdio"])] }, log.Enqueue);

		Assert.True(controller.Start(bus.Peer(WebPeer.Native), "fake", "ch1", out _));

		Assert.Contains($"fake: {ServerResolver.FindOnPath("dotnet")} --stdio", log);
	}

	[Fact]
	public void NotifyWatchedFileChanges_fans_a_didChange_to_every_server() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = NewController(bridge, launcher, out var peer);
		Assert.True(controller.Start(peer, "fake", "ch1", out _));

		controller.NotifyWatchedFileChanges([new WatchedFileChange("file:///x.fake", FileChangeKind.Changed)]);

		Assert.Contains("workspace/didChangeWatchedFiles", launcher.Servers[0].LastWrittenText());
	}

	[Fact]
	public async Task DisposeAsync_reaps_every_channel() {
		var bridge = new FakeHostBridge();
		var launcher = new FakeLauncher();
		var controller = NewController(bridge, launcher, out var peer);
		Assert.True(controller.Start(peer, "fake", "ch1", out _));
		Assert.True(controller.Start(peer, "fake", "ch2", out _));

		await controller.DisposeAsync();

		Assert.Equal(2, launcher.Servers.Count);
		Assert.All(launcher.Servers, s => Assert.True(s.Disposed));
	}

	private sealed class FakeLauncher : ILspServerLauncher {
		public List<FakeServer> Servers { get; } = [];

		public ILspServerProcess Start(ResolvedCommand command, string workspaceRoot, Action<string> log) {
			var server = new FakeServer();
			Servers.Add(server);
			return server;
		}
	}

	private sealed class FakeServer : ILspServerProcess {
		private readonly List<byte[]> _written = [];

		public event Action<byte[]>? FrameReceived;
		public event Action<int>? Exited;

		public bool Disposed { get; private set; }

		public void Start() { }

		public void Write(ReadOnlyMemory<byte> payload) => _written.Add(payload.ToArray());

		public string LastWrittenText() => Encoding.UTF8.GetString(_written[^1]);

		public IReadOnlyList<string> WrittenTexts() => _written.Select(Encoding.UTF8.GetString).ToArray();

		public void RaiseFrame(byte[] frame) => FrameReceived?.Invoke(frame);

		public void RaiseExited(int code) => Exited?.Invoke(code);

		public void Dispose() => Disposed = true;
	}
}
