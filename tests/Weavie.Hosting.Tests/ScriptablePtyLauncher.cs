using Weavie.Core.Agents;
using Weavie.Core.Terminal;

namespace Weavie.Hosting.Tests;

/// <summary>
/// An <see cref="IPtyLauncher"/> that never spawns a real child: it records the resolved claude session args
/// and hands back a <see cref="ScriptableTerminal"/> the test drives directly (emit output, observe resizes).
/// Shared by the terminal-controller test suites.
/// </summary>
internal sealed class ScriptablePtyLauncher : IPtyLauncher {
	/// <summary>The claude session args (<c>--resume</c>/<c>--session-id</c> pair) of the most recent resolve.</summary>
	public IReadOnlyList<string> LastClaudeSessionArguments { get; private set; } = [];

	/// <summary>The terminal handed to the most recent launch, for the test to drive.</summary>
	public ScriptableTerminal? LastTerminal { get; private set; }

	/// <inheritdoc/>
	public ITerminal CreateTerminal() => LastTerminal = new ScriptableTerminal();

	/// <inheritdoc/>
	public PtyLaunch Resolve(AgentLaunch launch) {
		int index = launch.Arguments.ToList().FindIndex(arg => arg is "--resume" or "--session-id");
		LastClaudeSessionArguments = index < 0 ? [] : launch.Arguments.Skip(index).Take(2).ToArray();
		return new PtyLaunch {
			Command = launch.Command,
			Arguments = launch.Arguments,
			RemoveEnvironment = launch.RemoveEnvironment,
			Environment = launch.Environment,
			HangUpOnStop = launch.HangUpOnStop,
		};
	}
}

/// <summary>A fixed terminal process for controller tests that do not exercise provider behavior.</summary>
internal sealed class TestTerminalProcess : ITerminalProcess {
	private static readonly IReadOnlyDictionary<string, string> EmptyEnvironment =
		new Dictionary<string, string>(StringComparer.Ordinal);
	private readonly string _workspace;
	private readonly AgentWorkingDirectoryMode _cwdMode;

	public TestTerminalProcess(string workspace, AgentWorkingDirectoryMode cwdMode) {
		_workspace = workspace;
		_cwdMode = cwdMode;
	}

	public AgentLaunch ResolveLaunch() => new() {
		Command = "noop",
		Arguments = [],
		WorkingDirectory = _workspace,
		RemoveEnvironment = [],
		Environment = EmptyEnvironment,
		ExecutableMode = AgentExecutableMode.Direct,
		WorkingDirectoryMode = _cwdMode,
		OutputCapture = new AgentOutputCapture.Disabled(),
		HangUpOnStop = false,
	};

	public void ObserveTerminalOutput(ReadOnlyMemory<byte> data) { }

	public void ObserveTerminalInput(ReadOnlyMemory<byte> data) { }

	public void ObserveProcessExit(AgentProcessExit exit) { }
}

/// <summary>An <see cref="ITerminal"/> that never spawns a child but lets the test raise its output/exit events.</summary>
internal sealed class ScriptableTerminal : ITerminal {
	private readonly List<(int Columns, int Rows)> _resizes = [];
	private readonly List<byte[]> _writes = [];

	public event Action<byte[]>? Output;
	public event Action<int>? Exited;

	public bool IsRunning { get; private set; }

	public bool HasForegroundJob => false;

	/// <summary>Every <see cref="Resize"/> call in order, so a test can assert the reattach nudge.</summary>
	public IReadOnlyList<(int Columns, int Rows)> Resizes => _resizes;

	/// <summary>The start info of the spawn, so a test can assert the child's initial (pre-spawn) size.</summary>
	public TerminalStartInfo? LastStartInfo { get; private set; }

	/// <summary>Every <see cref="Write"/> call in order, so a test can assert what reached the child's stdin.</summary>
	public IReadOnlyList<byte[]> Writes => _writes;

	public void Start(TerminalStartInfo startInfo) {
		LastStartInfo = startInfo;
		IsRunning = true;
		_ = Exited; // ITerminal requires the event; this fake never exits on its own (CS0067 suppression)
	}

	public bool Write(byte[] data) {
		_writes.Add(data);
		return IsRunning;
	}

	public void Resize(int columns, int rows) => _resizes.Add((columns, rows));

	public void Dispose() => IsRunning = false;

	/// <summary>Raises the <see cref="Output"/> event with <paramref name="data"/>, as a live child would.</summary>
	public void EmitOutput(byte[] data) => Output?.Invoke(data);
}
