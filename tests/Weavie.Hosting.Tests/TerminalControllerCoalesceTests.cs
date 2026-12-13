using System.Text;
using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Hosting.Messaging;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class TerminalControllerCoalesceTests {
	private const string ClaudeStartupModes = "\x1b[?1049h\x1b[?25l\x1b[?1000h\x1b[?2004h";

	[Fact]
	public void BatchedOutput_IsHeldUntilAReattachFlushesIt_BeforeTheModePreamble() {
		using var h = new Harness("claude", withScrollback: false);
		h.Controller.OnReady(80, 24);
		h.Launcher.LastTerminal!.EmitOutput(Encoding.UTF8.GetBytes(ClaudeStartupModes));
		Assert.Empty(h.Bridge.PostedEventsNamed("output")); // batched, not posted per-chunk
		h.Bridge.Clear();

		h.Controller.OnReady(120, 40); // a reattach: flush the buffer, then the restore preamble

		Assert.Equal(ClaudeStartupModes, DecodeData(Assert.Single(h.Bridge.PostedEventsNamed("output"))));
		Assert.Equal(ClaudeStartupModes, DecodeData(Assert.Single(h.Bridge.PostedEventsNamed("modes"))));
		Assert.Contains("\"output\"", h.Bridge.Posted[0]);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void MountAndReconnectFlushLiveBytesToEveryoneBeforeReplacingOnePeersBuffer(bool mount) {
		using var h = new Harness("shell", withScrollback: true);
		h.Controller.OnReady(80, 24);
		var terminal = h.Launcher.LastTerminal!;
		terminal.EmitOutput("pending"u8.ToArray());
		h.Bridge.Clear();
		var peer = new WebPeer("reattaching");
		var target = h.Bus.Peer(peer).Target.Feature("terminal.shell");
		if (mount) h.Controller.OnReady(target, 120, 40);
		else h.Controller.ResyncPane(target);

		string live = Assert.Single(h.Bridge.Broadcasts);
		var (recipient, snapshot) = Assert.Single(h.Bridge.Sent);
		Assert.Equal(peer, recipient);
		Assert.Equal([live, snapshot], h.Bridge.Posted);
		Assert.Equal("pending", DecodeData(Assert.Single(h.Bridge.PostedEventsNamed("output"))));
		// A mounting pane's size applies before its replay, so the replay ends at it.
		Assert.Equal(
			mount ? "80x24:pending|120x40:" : "80x24:pending",
			TerminalControllerResyncTests.DecodeSegments(Assert.Single(h.Bridge.PostedEventsNamed("snapshot"))));
		// A replayed pane's child repaints only when the pane asks, after its replay.
		(int, int)[] resizes = mount ? [(120, 40)] : [];
		Assert.Equal(resizes, terminal.Resizes);
	}

	[Fact]
	public void AnAgentTurnWithNoChildToTakeIt_FailsInsteadOfVanishing() {
		using var h = new Harness("claude", withScrollback: false);

		var refused = Assert.Throws<InvalidOperationException>(() => h.Controller.WriteAgentTurn(["wake"]));

		Assert.Equal("The agent's terminal is not running, so the turn was not sent.", refused.Message);
	}

	[Fact]
	public void AnAgentTurnTheChildDidNotTake_FailsInsteadOfCountingAsSent() {
		using var h = new Harness("claude", withScrollback: false);
		h.Controller.OnReady(80, 24);
		h.Launcher.LastTerminal!.Dispose();

		Assert.False(h.Controller.TryWrite("x"u8.ToArray()));
		Assert.Throws<InvalidOperationException>(() => h.Controller.WriteAgentTurn(["wake"]));
	}

	private static string DecodeData(JsonElement message) =>
		Encoding.UTF8.GetString(Convert.FromBase64String(message.GetProperty("dataB64").GetString()!));

	/// <summary>A controller with batching left on (a long window), so a test drives each drain boundary itself.</summary>
	private sealed class Harness : IDisposable {
		private const long LongWindowMs = 600_000;
		private readonly SettingsStore _settings;
		private readonly TempDirectory _root = new("weavie-coalesce");

		public Harness(string session, bool withScrollback) {
			_settings = CoreSettings.CreateStore(_root.Combine("settings.toml"), enableWatcher: false);
			_settings.Set("terminal.outputCoalesceMs", JsonSerializer.SerializeToElement(LongWindowMs));
			Launcher = new ScriptablePtyLauncher();
			Bus = new SessionMessageBus(new SessionAddress("tab", "one"), Bridge.Broadcast, Bridge.Send, _ => { });
			Controller = new TerminalController(
				Bus.Feature($"terminal.{session}"),
				session,
				_settings,
				Launcher,
				new TestTerminalProcess(_root.Path, AgentWorkingDirectoryMode.Fixed)) {
				Workspace = _root.Path,
			};
			if (withScrollback) {
				Controller.ScrollbackLogPath = _root.Combine("scrollback.log");
			}
		}

		public FakeHostBridge Bridge { get; } = new();
		public SessionMessageBus Bus { get; }
		public ScriptablePtyLauncher Launcher { get; }
		public TerminalController Controller { get; }

		public void Dispose() {
			Controller.Dispose();
			_settings.Dispose();
			_root.Dispose();
		}
	}
}
