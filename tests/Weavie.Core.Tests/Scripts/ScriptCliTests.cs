using System.Collections.Immutable;
using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.Mcp;
using Weavie.Core.Processes;
using Weavie.Core.Scripts;
using Weavie.Scripts;
using Xunit;

namespace Weavie.Core.Tests.Scripts;

/// <summary>Runs the built <c>weavie</c> CLI from this assembly's <c>script-bin</c>, located as a host locates it.</summary>
[Collection("Settings")]
public sealed class ScriptCliTests : IAsyncLifetime {
	private const string Token = "abcdef0123456789abcdef0123456789";
	private readonly TempDirectory _dir = new("weavie-cli-tests");
	private SettingsStore _settings = null!;
	private McpServer _server = null!;

	public Task InitializeAsync() {
		_settings = CoreSettings.CreateStore(_dir.Combine("settings.toml"), enableWatcher: false);
		_server = TestMcp.Server(Token, FakeDiffPresenter.AlwaysKeep(), [_dir.Path], _settings);
		_server.Start();
		return Task.CompletedTask;
	}

	public async Task DisposeAsync() {
		await _server.DisposeAsync();
		_settings.Dispose();
		_dir.Dispose();
	}

	[Fact]
	public async Task ASucceedingToolPrintsItsTextUnmodified_AndExits0() {
		var result = await RunAsync(Token, "", "call", "getSetting", """{"key":"scripts.keptRuns"}""");

		Assert.Equal((0, ""), (result.ExitCode, result.StandardError));
		using var setting = JsonDocument.Parse(result.StandardOutput);
		Assert.Equal("scripts.keptRuns", setting.RootElement.GetProperty("key").GetString());
	}

	[Fact]
	public async Task ArgumentsCanComeFromStdin() {
		var result = await RunAsync(Token, """{"key":"scripts.keptRuns"}""", "call", "getSetting", "-");

		Assert.Equal(0, result.ExitCode);
		Assert.Contains("scripts.keptRuns", result.StandardOutput, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AToolErrorExits1_WithItsTextOnStderr() {
		var result = await RunAsync(Token, "", "run", "weavie.nope");

		Assert.Equal((1, ""), (result.ExitCode, result.StandardOutput));
		Assert.Contains("weavie.nope", result.StandardError, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("call")]
	[InlineData("frob", "x")]
	[InlineData("call", "getSetting", "{not json")]
	[InlineData("call", "getSetting", "[1]")]
	public async Task AUsageErrorOrInvalidJsonExits2(params string[] args) =>
		Assert.Equal(2, (await RunAsync(Token, "", args)).ExitCode);

	[Fact]
	public async Task ARefusedCredentialOrAnUnreachableRegistryExits3() {
		var refused = await RunAsync("0000", "", "call", "listSettings");
		var unreachable = await RunAsync(Token, "http://127.0.0.1:1/mcp", "", ["call", "listSettings"]);

		Assert.Equal((3, 3), (refused.ExitCode, unreachable.ExitCode));
		Assert.Contains("401", refused.StandardError, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AJsonRpcErrorExits4() {
		var result = await RunAsync(Token, "", "call", "noSuchTool");

		Assert.Equal(4, result.ExitCode);
		Assert.Contains("Unknown tool: noSuchTool", result.StandardError, StringComparison.Ordinal);
	}

	private Task<CliResult> RunAsync(string token, string stdin, params string[] args) =>
		RunAsync(token, $"http://127.0.0.1:{_server.Port}/mcp", stdin, args);

	private static async Task<CliResult> RunAsync(string token, string url, string stdin, string[] args) {
		var result = await ProcessCapture.RunAsync(new ProcessCaptureRequest {
			FileName = Path.Combine(ScriptCliBinary.DirectoryIn(AppContext.BaseDirectory), ScriptCliBinary.Name),
			Arguments = args,
			Environment = ImmutableDictionary<string, string>.Empty.Add("WEAVIE_MCP_URL", url).Add("WEAVIE_MCP_TOKEN", token),
			StandardInput = stdin,
		}, CancellationToken.None);
		Assert.Null(result.StartFailure);
		return new(result.ExitCode, result.StdOut, result.StdErr.Trim());
	}

	private sealed record CliResult(int ExitCode, string StandardOutput, string StandardError);
}
