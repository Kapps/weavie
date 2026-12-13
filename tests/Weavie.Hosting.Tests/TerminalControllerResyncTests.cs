using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Terminal;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class TerminalControllerResyncTests {
	[Fact]
	public void BeforeFirstStart_DoesNothing() {
		using var h = new Harness("claude", withScrollback: false);

		h.Controller.ResyncPane();

		Assert.Empty(h.Bridge.Posted);
		Assert.Null(h.Launcher.Terminal);
	}

	[Fact]
	public void PaneWithoutScrollback_NudgesThePtySizeToRepaint() {
		using var h = new Harness("claude", withScrollback: false);
		h.Controller.OnReady(80, 24);

		h.Controller.ResyncPane();

		Assert.Equal([(80, 23), (80, 24)], h.Launcher.Terminal!.Resizes);
		Assert.Empty(h.Bridge.PostedEventsNamed("reset"));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void PaneWithScrollback_RepaintsWhenAskedAfterItsReplay_AtTheSizeItLeftThePty(bool visible) {
		using var h = new Harness("shell", withScrollback: true);
		h.Controller.OnReady(80, 24);
		h.Bridge.Clear();
		h.Launcher.Terminal!.EmitOutput("prompt"u8.ToArray());

		h.Controller.ResyncPane();
		// Only the visible pane sizes the PTY; a hidden one stays at the size its replay ended at.
		if (visible) h.Controller.Resize(120, 40);
		h.Controller.Repaint();

		Assert.Equal("80x24:prompt", DecodeSegments(Assert.Single(h.Bridge.PostedEventsNamed("snapshot"))));
		(int, int)[] resizes = visible ? [(120, 40), (120, 39), (120, 40)] : [(80, 23), (80, 24)];
		Assert.Equal(resizes, h.Launcher.Terminal.Resizes);
	}

	[Fact]
	public void RepeatedSyncsDeliverSnapshotsWithoutWaitingForAReply() {
		using var h = new Harness("shell", withScrollback: true);
		h.Controller.OnReady(80, 24);
		h.Bridge.Clear();
		var terminal = h.Launcher.Terminal!;
		terminal.EmitOutput("one"u8.ToArray());
		h.Controller.ResyncPane();
		terminal.EmitOutput("two"u8.ToArray());
		h.Controller.ResyncPane();
		terminal.EmitOutput("three"u8.ToArray());

		Assert.Equal(
			["80x24:one", "80x24:onetwo"],
			h.Bridge.PostedEventsNamed("snapshot").Select(DecodeSegments));
		Assert.Equal(["one", "two", "three"], h.Bridge.PostedEventsNamed("output").Select(DecodeData));
		Assert.Empty(h.Bridge.PostedEventsNamed("reset"));
		Assert.Same(terminal, h.Launcher.Terminal);
	}

	internal static string DecodeSegments(System.Text.Json.JsonElement message) =>
		string.Join('|', message.GetProperty("segments").EnumerateArray().Select(segment =>
			$"{segment.GetProperty("columns").GetInt32()}x{segment.GetProperty("rows").GetInt32()}:{DecodeData(segment)}"));

	private static string DecodeData(System.Text.Json.JsonElement message) =>
		System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(message.GetProperty("dataB64").GetString()!));

	[Fact]
	public void Restart_DeliversTheStoppedChildsLastOutputBeforeTheReset() {
		using var h = new Harness("shell", withScrollback: false, outputCoalesceMs: 60_000);
		h.Controller.OnReady(80, 24);
		h.Launcher.Terminal!.OutputOnDispose = "bye"u8.ToArray();

		h.Controller.Restart();

		var posted = h.Bridge.Posted.ToList();
		int output = posted.FindIndex(message => message.Contains(Convert.ToBase64String("bye"u8), StringComparison.Ordinal));
		int reset = posted.FindIndex(message => message.Contains("\"reset\"", StringComparison.Ordinal));
		Assert.InRange(output, 0, reset - 1);
	}

	[Fact]
	public void Launch_ForwardsHangUpOnStopToTheTerminal() {
		using var h = new Harness("shell", withScrollback: false);

		h.Controller.OnReady(80, 24);

		Assert.True(h.Launcher.Terminal!.HangUpOnStop);
	}

	/// <summary>A real controller over a resize-recording PTY launcher; temp files torn down on dispose.</summary>
	private sealed class Harness : IDisposable {
		private readonly SettingsStore _settings;
		private readonly TempDirectory _root = new("weavie-resync");

		public Harness(string session, bool withScrollback) : this(session, withScrollback, 0L) { }

		public Harness(string session, bool withScrollback, long outputCoalesceMs) {
			_settings = CoreSettings.CreateStore(_root.Combine("settings.toml"), enableWatcher: false);
			// Zero posts output inline (no batching), so each emitted chunk is its own frame for synchronous assertions.
			_settings.Set("terminal.outputCoalesceMs", JsonSerializer.SerializeToElement(outputCoalesceMs));
			Launcher = new RecordingPtyLauncher();
			Controller = new TerminalController(
				Bridge.SessionFeature($"terminal.{session}"),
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
		public RecordingPtyLauncher Launcher { get; }
		public TerminalController Controller { get; }

		public void Dispose() {
			Controller.Dispose();
			_settings.Dispose();
			_root.Dispose();
		}
	}

	/// <summary>An <see cref="IPtyLauncher"/> whose terminal records every <c>Resize</c> it receives.</summary>
	private sealed class RecordingPtyLauncher : IPtyLauncher {
		/// <summary>The most recently created terminal, or null before the first launch.</summary>
		public RecordingTerminal? Terminal { get; private set; }

		public ITerminal CreateTerminal() => Terminal = new RecordingTerminal();

		public PtyLaunch Resolve(AgentLaunch launch) => new() {
			Command = launch.Command,
			Arguments = launch.Arguments,
			RemoveEnvironment = launch.RemoveEnvironment,
			Environment = launch.Environment,
			HangUpOnStop = true,
		};
	}

	/// <summary>An <see cref="ITerminal"/> that never spawns a child and records the sizes it is resized to.</summary>
	private sealed class RecordingTerminal : ITerminal {
		public event Action<byte[]>? Output;
		public event Action<int>? Exited;

		public bool IsRunning { get; private set; }

		public bool HasForegroundJob => false;

		/// <summary>Every (columns, rows) passed to <see cref="Resize"/>, in order.</summary>
		public List<(int Columns, int Rows)> Resizes { get; } = [];

		/// <summary>Whether the launch asked for a hang-up on stop.</summary>
		public bool HangUpOnStop { get; private set; }

		/// <summary>What the child writes as it stops, if anything.</summary>
		public byte[]? OutputOnDispose { get; set; }

		public void Start(TerminalStartInfo startInfo) {
			IsRunning = true;
			HangUpOnStop = startInfo.HangUpOnStop;
			_ = Exited;
		}

		/// <summary>Raises <see cref="Output"/> as if the child emitted <paramref name="data"/>.</summary>
		public void EmitOutput(byte[] data) => Output?.Invoke(data);

		public bool Write(byte[] data) => false;

		public void Resize(int columns, int rows) => Resizes.Add((columns, rows));

		public void Dispose() {
			IsRunning = false;
			if (OutputOnDispose is { } output) {
				Output?.Invoke(output);
			}
		}
	}
}
