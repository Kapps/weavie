using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.Inference;
using Weavie.Hosting.Inference;
using Weavie.Hosting.Inference.Claude;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class AgentCliInferenceTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-cli-inference-tests");
	private readonly SettingsStore _settings;

	public AgentCliInferenceTests() {
		_settings = CoreSettings.CreateStore(_dir.Combine("settings.toml"), enableWatcher: false);
	}

	[Fact]
	public async Task Claude_NamesNoModelOrEffortForASessionThatSetNone_AndPassesTheOnesItSet() {
		SetPath("claude.path", _dir.Combine("claude"));
		var runner = new RecordingRunner((_, _) => Task.FromResult(new AgentCliProcessResult(
			0, "{\"is_error\":false,\"structured_output\":{\"branch\":\"bug/webm\"}}")));
		var provider = Provider(runner);

		var blank = Assert.IsType<InferenceProviderSuccess>(
			await provider.QueryInferenceAsync(Request(InferenceModelCategory.Session), CancellationToken.None));

		Assert.Equal(string.Empty, blank.ModelId);
		Assert.DoesNotContain("--model", runner.Request!.Arguments);
		Assert.DoesNotContain("--effort", runner.Request.Arguments);

		await provider.QueryInferenceAsync(
			Request(InferenceModelCategory.Session) with { Profile = Profile("opus", "high", InferenceFastMode.Inherit) },
			CancellationToken.None);

		Assert.Equal("opus", ValueAfter(runner.Request!.Arguments, "--model"));
		Assert.Equal("high", ValueAfter(runner.Request.Arguments, "--effort"));
	}

	[Theory]
	[InlineData(InferenceModelCategory.Utility, "haiku", "low")]
	[InlineData(InferenceModelCategory.Reasoning, "sonnet", "medium")]
	public async Task Claude_UsesSelectedProfileWithToolsAndPersistenceDisabled(
		InferenceModelCategory category,
		string model,
		string effort) {
		SetPath("claude.path", _dir.Combine("claude"));
		var runner = new RecordingRunner((_, _) => Task.FromResult(new AgentCliProcessResult(
			0,
			"{\"is_error\":false,\"session_id\":\"session-1\","
				+ "\"structured_output\":{\"branch\":\"bug/webm\"}}")));
		var provider = Provider(runner);

		var result = Assert.IsType<InferenceProviderSuccess>(
			await provider.QueryInferenceAsync(Request(category), CancellationToken.None));

		Assert.Equal("{\"branch\":\"bug/webm\"}", result.OutputJson);
		Assert.Equal("session-1", result.RequestId);
		Assert.Equal(model, result.ModelId);
		Assert.Equal(model, ValueAfter(runner.Request!.Arguments, "--model"));
		Assert.Equal(effort, ValueAfter(runner.Request.Arguments, "--effort"));
		Assert.Contains("--safe-mode", runner.Request.Arguments);
		Assert.Equal(string.Empty, ValueAfter(runner.Request.Arguments, "--tools"));
		Assert.Contains("--strict-mcp-config", runner.Request.Arguments);
		Assert.Contains("--no-session-persistence", runner.Request.Arguments);
		Assert.DoesNotContain("--bare", runner.Request.Arguments);
		Assert.DoesNotContain("--fallback-model", runner.Request.Arguments);
		Assert.DoesNotContain("--settings", runner.Request.Arguments);
		Assert.Empty(runner.Request.RemoveEnvironment);
		Assert.Contains("fix webm", runner.Request.StandardInput, StringComparison.Ordinal);
		Assert.Equal(_dir.Path, runner.Request.WorkingDirectory);
		Assert.Equal(1, runner.Calls);
	}

	[Theory]
	[InlineData(InferenceFastMode.On, true)]
	[InlineData(InferenceFastMode.Off, false)]
	public async Task Claude_AppliesTheConfiguredModelEffortAndFastMode(
		InferenceFastMode fastMode,
		bool expectedFastMode) {
		SetPath("claude.path", _dir.Combine("claude"));
		var runner = new RecordingRunner((_, _) => Task.FromResult(new AgentCliProcessResult(
			0,
			"{\"is_error\":false,\"structured_output\":{\"branch\":\"bug/webm\"}}")));
		var provider = Provider(runner);
		var request = Request(InferenceModelCategory.Utility) with {
			Profile = Profile("opus", "low", fastMode),
		};

		var result = Assert.IsType<InferenceProviderSuccess>(
			await provider.QueryInferenceAsync(request, CancellationToken.None));

		Assert.Equal("opus", result.ModelId);
		Assert.Equal("opus", ValueAfter(runner.Request!.Arguments, "--model"));
		Assert.Equal("low", ValueAfter(runner.Request.Arguments, "--effort"));
		using var settings = JsonDocument.Parse(ValueAfter(runner.Request.Arguments, "--settings"));
		Assert.Equal(expectedFastMode, settings.RootElement.GetProperty("fastMode").GetBoolean());
	}

	[Fact]
	public async Task Claude_RejectsAnEnvelopeWithoutStructuredOutput() {
		SetPath("claude.path", _dir.Combine("claude"));
		var runner = new RecordingRunner((_, _) => Task.FromResult(
			new AgentCliProcessResult(0, "{\"is_error\":false,\"result\":\"{\\\"branch\\\":\\\"wrong\\\"}\"}")));
		var provider = Provider(runner);

		var result = Assert.IsType<InferenceProviderFailure>(
			await provider.QueryInferenceAsync(Request(InferenceModelCategory.Utility), CancellationToken.None));

		Assert.Equal(InferenceFailureKind.InvalidResponse, result.Kind);
		Assert.Equal(1, runner.Calls);
	}

	[Fact]
	public async Task Claude_MaterializesImagesBeforeThePromptAndDeletesThemAfterward() {
		SetPath("claude.path", _dir.Combine("claude"));
		string? imagePath = null;
		var runner = new RecordingRunner((request, _) => {
			imagePath = request.StandardInput.Split('\n')[0];
			Assert.EndsWith(".png", imagePath, StringComparison.Ordinal);
			Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(imagePath));
			Assert.Contains("{\"prompt\":\"fix webm\"}", request.StandardInput, StringComparison.Ordinal);
			return Task.FromResult(new AgentCliProcessResult(
				0,
				"{\"is_error\":false,\"structured_output\":{\"branch\":\"bug/image\"}}"));
		});
		var provider = Provider(runner);

		var result = await provider.QueryInferenceAsync(
			RequestWithImage(InferenceModelCategory.Utility),
			CancellationToken.None);

		Assert.IsType<InferenceProviderSuccess>(result);
		Assert.NotNull(imagePath);
		Assert.False(Directory.Exists(Path.GetDirectoryName(imagePath)));
		string imageRoot = _dir.Combine("inference-images");
		Assert.True(Directory.Exists(imageRoot));
		if (!OperatingSystem.IsWindows()) {
			Assert.Equal(
				UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
				File.GetUnixFileMode(imageRoot));
		}
	}

	[Fact]
	public async Task CancellationPropagatesAndLeavesTheOwningWorkspaceIntact() {
		SetPath("claude.path", _dir.Combine("claude"));
		var runner = new RecordingRunner((_, ct) => Task.FromCanceled<AgentCliProcessResult>(ct));
		var provider = Provider(runner);
		using var cancellation = new CancellationTokenSource();
		cancellation.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			provider.QueryInferenceAsync(Request(InferenceModelCategory.Utility), cancellation.Token));

		Assert.Equal(_dir.Path, runner.Request!.WorkingDirectory);
		Assert.True(Directory.Exists(_dir.Path));
		Assert.Equal(1, runner.Calls);
	}

	private void SetPath(string key, string value) =>
		_settings.Set(key, JsonSerializer.SerializeToElement(value));

	private ClaudeCliInference Provider(IAgentCliProcessRunner runner) =>
		new(_settings, runner, _dir.Combine("inference-images"));

	private InferenceProviderRequest Request(InferenceModelCategory category) => new() {
		Category = category,
		Profile = Profile(string.Empty, string.Empty, InferenceFastMode.Inherit),
		Workspace = _dir.Path,
		Prompt = "Return one branch name.\n\n{\"prompt\":\"fix webm\"}",
		Images = [],
		OutputSchemaJson = "{\"type\":\"object\",\"properties\":{\"branch\":{\"type\":\"string\"}},"
			+ "\"required\":[\"branch\"],\"additionalProperties\":false}",
		MaxOutputBytes = 4096,
	};

	private static InferenceProviderProfile Profile(
		string model,
		string effort,
		InferenceFastMode fastMode) => new() {
			Model = model,
			Effort = effort,
			FastMode = fastMode,
		};

	private InferenceProviderRequest RequestWithImage(InferenceModelCategory category) {
		var request = Request(category);
		return request with {
			Images = [new InferenceInputImage { Mime = "image/png", Bytes = new byte[] { 1, 2, 3, 4 } }],
		};
	}

	private static string ValueAfter(IReadOnlyList<string> arguments, string flag) {
		int index = arguments.ToList().IndexOf(flag);
		Assert.InRange(index, 0, arguments.Count - 2);
		return arguments[index + 1];
	}

	public void Dispose() {
		_settings.Dispose();
		_dir.Dispose();
	}

	private sealed class RecordingRunner(
		Func<AgentCliProcessRequest, CancellationToken, Task<AgentCliProcessResult>> run) : IAgentCliProcessRunner {
		public int Calls { get; private set; }

		public AgentCliProcessRequest? Request { get; private set; }

		public Task<AgentCliProcessResult> RunAsync(AgentCliProcessRequest request, CancellationToken ct) {
			Calls++;
			Request = request;
			return run(request, ct);
		}
	}
}

public sealed class AgentCliProcessRunnerTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-cli-runner-tests");

	[Fact]
	public async Task CancellationKillsTheOneShotProcessAndPropagates() {
		string script = _dir.WriteFile("hang.js", "process.stdin.resume(); setInterval(() => {}, 1000);");
		var runner = new AgentCliProcessRunner();
		using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runner.RunAsync(new AgentCliProcessRequest {
			Command = TestNode.Command,
			WorkingDirectory = _dir.Path,
			Arguments = [script],
			PathEntries = [],
			Environment = new Dictionary<string, string>(StringComparer.Ordinal),
			RemoveEnvironment = [],
			StandardInput = "input",
			MaxCapturedStdoutBytes = 1024,
			CaptureStdout = true,
		}, cancellation.Token));
	}

	[Fact]
	public async Task AnImmediateExitBeforeReadingStdinStillReturnsTheRealExitCode() {
		// Documented flake: run https://github.com/Kapps/weavie/actions/runs/32336492459/job/96327365504
		// (2026-08-20) — mobile.spec.ts "failed branch inference" got "The Claude inference process failed"
		// instead of "Claude inference exited with code 7" on macOS CI. Root cause: RunAsync wrote to stdin
		// before the child (which exits immediately without reading it) had its pipe drained, racing a
		// broken-pipe IOException that shadowed the real exit code. Fixed by swallowing that write's
		// IOException in AgentCliProcessRunner.RunAsync. A payload past the OS pipe buffer forces the write
		// to block until drained, so an already-exited reader deterministically reproduces the broken pipe.
		var runner = new AgentCliProcessRunner();

		var result = await runner.RunAsync(new AgentCliProcessRequest {
			Command = "/bin/sh",
			WorkingDirectory = _dir.Path,
			Arguments = ["-c", "exit 7"],
			PathEntries = [],
			Environment = new Dictionary<string, string>(StringComparer.Ordinal),
			RemoveEnvironment = [],
			StandardInput = new string('x', 4 * 1024 * 1024),
			MaxCapturedStdoutBytes = 1024,
			CaptureStdout = true,
		}, CancellationToken.None);

		Assert.Equal(7, result.ExitCode);
	}

	public void Dispose() => _dir.Dispose();
}
