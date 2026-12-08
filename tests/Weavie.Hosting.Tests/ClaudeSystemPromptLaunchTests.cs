using System.Text.Json;
using Weavie.Core.Configuration;
using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Weavie.Hosting.Agents.Claude;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>Terminal Claude's instructions file is written again at every launch, so each new claude process reads the current library.</summary>
public sealed class ClaudeSystemPromptLaunchTests : IDisposable {
	private readonly TempDirectory _temp = new("weavie-system-prompt-launch");

	public void Dispose() => _temp.Dispose();

	[Fact]
	public void EachLaunchWritesTheInstructionsFileAndPassesIt() {
		using var settings = CoreSettings.CreateStore(_temp.Combine("settings.toml"), enableWatcher: false);
		settings.Set(CoreSettings.ClaudePath, JsonSerializer.SerializeToElement("claude"));
		int writes = 0;
		var agent = new ClaudeTerminalLifecycle(
			settings,
			_temp.Combine("workspace"),
			new ClaudeSessionStore(new InMemoryFileSystem(), "/weavie/claude-sessions.json"),
			new ClaudeTranscripts(new InMemoryFileSystem(), "/claude/projects"),
			new ClaudeLaunchConfiguration {
				Environment = new Dictionary<string, string>(StringComparer.Ordinal),
				McpConfigPath = string.Empty,
				SettingsFilePath = string.Empty,
				SystemPromptFile = () => $"/prompts/{++writes}.txt",
			});

		var first = agent.ResolveLaunch().Arguments.ToList();
		var second = agent.ResolveLaunch().Arguments.ToList();

		Assert.Equal("/prompts/1.txt", first[first.IndexOf("--append-system-prompt-file") + 1]);
		Assert.Equal("/prompts/2.txt", second[second.IndexOf("--append-system-prompt-file") + 1]);
	}
}
