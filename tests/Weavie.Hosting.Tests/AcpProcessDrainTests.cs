using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Weavie.AgentClientProtocol;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AcpProcessDrainTests {
	[Fact]
	public async Task AcpConnection_DeliversFinalResponseBeforeExitFault() {
		var definition = Definition("echo-and-exit");
		await using var connection = new AcpJsonRpcConnection(definition, Directory.GetCurrentDirectory(), _ => { });
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var faulted = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
		connection.ProcessStarted += _ => started.TrySetResult();
		connection.ProtocolFaulted += (_, error) => faulted.TrySetResult(error);
		connection.Start();
		await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

		var response = await connection.RequestAsync(
			"final",
			[],
			CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));

		Assert.Equal("final", response.GetProperty("value").GetString());
		await faulted.Task.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task AcpConnection_DrainsTheLastDiagnosticAfterAPosixAgentClosesStdout() {
		if (OperatingSystem.IsWindows()) return;
		var definition = Definition("/bin/sh", ["-c", "read -r request; printf 'final diagnostic' >&2; exec 1>&-; read -r never"]);
		var lines = new ConcurrentQueue<string>();
		await using var connection = new AcpJsonRpcConnection(definition, Directory.GetCurrentDirectory(), lines.Enqueue);
		var atFault = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
		connection.ProtocolFaulted += (_, _) => atFault.TrySetResult([.. lines]);
		connection.Start();

		var request = connection.RequestAsync("final", [], CancellationToken.None);
		string[] delivered = await atFault.Task.WaitAsync(TimeSpan.FromSeconds(10));

		Assert.Contains("[acp:drain] final diagnostic", delivered);
		var failure = await Assert.ThrowsAsync<IOException>(() => request);
		Assert.Contains("exited with code", failure.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AcpConnection_RestartWhileStderrIsDrainingKeepsTheReplacementLive() {
		var draining = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var release = new ManualResetEventSlim();
		await using var connection = new AcpJsonRpcConnection(Definition("echo-and-exit"), Directory.GetCurrentDirectory(), line => {
			if (line == "[acp:drain] final stderr" && draining.TrySetResult()) release.Wait();
		});
		var started = Channel.CreateUnbounded<AcpProcessGeneration>();
		var faulted = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
		connection.ProcessStarted += generation => started.Writer.TryWrite(generation);
		connection.ProtocolFaulted += (generation, _) => faulted.TrySetResult(generation);

		connection.Start();
		var first = await ReadGenerationAsync(started.Reader);
		try {
			await connection.RequestAsync("final", [], first.Generation, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
			await draining.Task.WaitAsync(TimeSpan.FromSeconds(10));
			connection.Restart();
		} finally {
			release.Set();
		}
		var second = await ReadGenerationAsync(started.Reader);
		var result = await connection.RequestAsync("final", [], second.Generation, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
		Assert.Equal("final", result.GetProperty("value").GetString());
		Assert.Equal(second.Generation, await faulted.Task.WaitAsync(TimeSpan.FromSeconds(10)));
	}

	[Fact]
	public async Task AcpConnection_TerminallyRejectsAMalformedErrorEnvelope() {
		var definition = Definition("malformed-error");
		await using var connection = new AcpJsonRpcConnection(definition, Directory.GetCurrentDirectory(), _ => { });
		var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var faulted = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
		connection.ProcessStarted += _ => started.TrySetResult();
		connection.ProtocolFaulted += (_, error) => faulted.TrySetResult(error);
		connection.Start();
		await started.Task.WaitAsync(TimeSpan.FromSeconds(10));

		var request = connection.RequestAsync("invalid", [], CancellationToken.None);
		var fault = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(10));
		await Assert.ThrowsAsync<AcpProtocolException>(() => request);

		Assert.Contains("integer code", fault.Message, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AcpConnection_SurfacesAnExecutableLaunchFailure() {
		using var temp = new TempDirectory("weavie-invalid-acp");
		string executable = temp.WriteFile("agent", "not an executable");
		var definition = Definition(executable, []);
		await using var connection = new AcpJsonRpcConnection(
			definition,
			Directory.GetCurrentDirectory(),
			_ => { });
		var faulted = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
		connection.ProtocolFaulted += (_, error) => faulted.TrySetResult(error);

		connection.Start();

		var fault = await faulted.Task.WaitAsync(TimeSpan.FromSeconds(10));
		Assert.Contains("could not start", fault.Message, StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task AcpConnection_RestartAndDisposeTerminateBlockedStdinWrites() {
		string marker = Path.Combine(Path.GetTempPath(), $"weavie-acp-stdin-{Guid.NewGuid():N}");
		var definition = Definition(FakeExecutable(), ["stdin-stall", marker]);
		await using var connection = new AcpJsonRpcConnection(
			definition,
			Directory.GetCurrentDirectory(),
			_ => { });
		var started = Channel.CreateUnbounded<AcpProcessGeneration>();
		connection.ProcessStarted += generation => started.Writer.TryWrite(generation);
		connection.Start();
		await ReadGenerationAsync(started.Reader);
		string payload = new('x', 16 * 1024 * 1024);

		var first = Task.Run(() => connection.RequestAsync("stall", new JsonObject { ["payload"] = payload }, CancellationToken.None));
		await Wait.UntilAsync(() => File.Exists(marker));
		await Task.Run(connection.Restart).WaitAsync(TimeSpan.FromSeconds(10));
		await ReadGenerationAsync(started.Reader);
		await Assert.ThrowsAnyAsync<Exception>(() => first.WaitAsync(TimeSpan.FromSeconds(10)));

		File.Delete(marker);
		var second = Task.Run(() => connection.RequestAsync("stall", new JsonObject { ["payload"] = payload }, CancellationToken.None));
		await Wait.UntilAsync(() => File.Exists(marker));
		await connection.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
		await Assert.ThrowsAnyAsync<Exception>(() => second.WaitAsync(TimeSpan.FromSeconds(10)));
		File.Delete(marker);
	}

	[Fact]
	public async Task AcpConnection_RejectsOperationsOwnedByAReplacedGeneration() {
		var definition = Definition(FakeExecutable(), []);
		await using var connection = new AcpJsonRpcConnection(
			definition,
			Directory.GetCurrentDirectory(),
			_ => { });
		var started = Channel.CreateUnbounded<AcpProcessGeneration>();
		connection.ProcessStarted += generation => started.Writer.TryWrite(generation);
		connection.Start();
		var first = await ReadGenerationAsync(started.Reader);
		connection.Restart();
		var second = await ReadGenerationAsync(started.Reader);

		await Assert.ThrowsAsync<InvalidOperationException>(() => connection.RequestAsync(
			"initialize",
			new JsonObject { ["protocolVersion"] = 1, ["clientCapabilities"] = new JsonObject { ["plan"] = new JsonObject() } },
			first.Generation,
			CancellationToken.None));
		await Assert.ThrowsAsync<InvalidOperationException>(() => connection.NotifyAsync(
			"session/cancel",
			new JsonObject { ["sessionId"] = "old" },
			first.Generation));
		var initialized = await connection.RequestAsync(
			"initialize",
			new JsonObject { ["protocolVersion"] = 1, ["clientCapabilities"] = new JsonObject { ["plan"] = new JsonObject() } },
			second.Generation,
			CancellationToken.None);
		Assert.Equal(1, initialized.GetProperty("protocolVersion").GetInt32());
	}

	[Fact]
	public async Task AcpConnection_RestartResolvesTheCurrentLaunchDefinition() {
		var definition = Definition(FakeExecutable(), []);
		await using var connection = new AcpJsonRpcConnection(
			() => definition,
			Directory.GetCurrentDirectory(),
			_ => { });
		var started = Channel.CreateUnbounded<AcpProcessGeneration>();
		connection.ProcessStarted += generation => started.Writer.TryWrite(generation);
		connection.Start();
		var first = await ReadGenerationAsync(started.Reader);
		var firstInitialization = await InitializeAsync(connection, first.Generation);
		Assert.True(firstInitialization.TryGetProperty("agentCapabilities", out _));

		definition = definition with {
			Environment = new Dictionary<string, string>(StringComparer.Ordinal) {
				["WEAVIE_FAKE_ACP_MODE"] = "minimal-capabilities",
			},
		};
		connection.Restart();
		var second = await ReadGenerationAsync(started.Reader);
		var secondInitialization = await InitializeAsync(connection, second.Generation);

		Assert.False(secondInitialization.TryGetProperty("agentCapabilities", out _));
	}

	[Fact]
	public async Task AcpConnection_PublishesStartedBeforeAnImmediateProtocolFault() {
		var definition = new AcpAgentDefinition {
			Id = "immediate-malformed",
			Name = "Immediate malformed ACP",
			Command = FakeExecutable(),
			Arguments = [],
			Environment = new Dictionary<string, string>(StringComparer.Ordinal) {
				["WEAVIE_FAKE_ACP_MODE"] = "immediate-malformed",
			},
		};
		await using var connection = new AcpJsonRpcConnection(
			definition,
			Directory.GetCurrentDirectory(),
			_ => { });
		var order = new System.Collections.Concurrent.ConcurrentQueue<string>();
		var faulted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		connection.ProcessStarted += _ => order.Enqueue("started");
		connection.ProtocolFaulted += (_, _) => {
			order.Enqueue("faulted");
			faulted.TrySetResult();
		};

		connection.Start();
		await faulted.Task.WaitAsync(TimeSpan.FromSeconds(10));

		Assert.Equal(["started", "faulted"], order);
	}

	[Theory]
	[InlineData("read -r request; exit 3")]
	[InlineData("read -r never")]
	public async Task AcpConnection_EndsWhatTheAgentStartedWhenItExitsOrStops(string rest) {
		if (OperatingSystem.IsWindows()) return;
		var child = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
		var definition = Definition("/bin/sh", ["-c", $"sleep 300 </dev/null >/dev/null 2>&1 & printf 'child %s\\n' $! >&2; {rest}"]);
		var connection = new AcpJsonRpcConnection(definition, Directory.GetCurrentDirectory(), line => {
			if (line.StartsWith("[acp:drain] child ", StringComparison.Ordinal)) child.TrySetResult(int.Parse(line["[acp:drain] child ".Length..]));
		});
		connection.Start();
		int pid = await child.Task.WaitAsync(TimeSpan.FromSeconds(10));

		_ = connection.RequestAsync("final", [], CancellationToken.None);
		if (rest.Contains("never", StringComparison.Ordinal)) await connection.DisposeAsync();
		await Wait.UntilAsync(() => Exited(pid));
		await connection.DisposeAsync();
	}

	private static bool Exited(int pid) {
		try {
			using var process = System.Diagnostics.Process.GetProcessById(pid);
			return process.HasExited;
		} catch (ArgumentException) {
			return true;
		}
	}

	private static AcpAgentDefinition Definition(string argument) => Definition(FakeExecutable(), [argument]);

	private static async Task<AcpProcessGeneration> ReadGenerationAsync(
		ChannelReader<AcpProcessGeneration> reader) {
		using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
		return await reader.ReadAsync(timeout.Token);
	}

	private static Task<System.Text.Json.JsonElement> InitializeAsync(
		AcpJsonRpcConnection connection,
		long generation) => connection.RequestAsync(
		"initialize",
		new JsonObject { ["protocolVersion"] = 1, ["clientCapabilities"] = new JsonObject { ["plan"] = new JsonObject() } },
		generation,
		CancellationToken.None);

	private static AcpAgentDefinition Definition(string executable, IReadOnlyList<string> arguments) => new() {
		Id = "drain",
		Name = "Drain fake",
		Command = executable,
		Arguments = arguments,
		Environment = new Dictionary<string, string>(StringComparer.Ordinal),
	};

	private static string FakeExecutable() => AcpAgentSessionFixture.ExecutablePath(
		"tools",
		"Weavie.FakeAcp",
		"weavie-fake-acp");
}
