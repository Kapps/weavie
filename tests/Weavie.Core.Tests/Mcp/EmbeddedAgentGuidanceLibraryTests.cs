using Weavie.Core.Mcp;
using Weavie.Core.Scripts;
using Weavie.Scripts;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Core.Tests.Mcp;

public sealed class EmbeddedAgentGuidanceLibraryTests : IDisposable {
	private static readonly HostRuntimeInfo Runtime = new(HostTransport.Local, Managed: false, "0.1.247");

	private readonly TempDirectory _dir = new();

	public void Dispose() => _dir.Dispose();

	private ScriptLibrary Library => new(DiskScriptLibraryFiles.Instance, _dir.Combine("personal"), _dir.Combine("repository"));

	private void Entry(string scope, string name, string description) =>
		_dir.WriteFile($"{scope}/{name}/SCRIPT.md", $"---\ndescription: {description}\nrun: r\ninterval: once\ntimeLimitSeconds: 5\n---\n");

	[Fact]
	public void BothComposersListEachValidWinningEntry_ByName() {
		Entry("personal", "watch-pr", "Personal watch, shadowed.");
		Entry("repository", "watch-pr", "Watch a PR.");
		Entry("personal", "rollout", "Watch a rollout.");
		_dir.WriteFile("personal/broken/SCRIPT.md", "no header");
		Entry("personal", "hidden", "Shadowed by an invalid entry.");
		_dir.WriteFile("repository/hidden/SCRIPT.md", "no header");
		const string expected =
			"## Script library\nThe entries saved when these instructions were written; `mcp__weavie__listLibraryScripts` lists them now.\n"
			+ "- rollout: Watch a rollout.\n- watch-pr: Watch a PR.\n\n## Host runtime";

		Assert.Contains(expected, EmbeddedAgentGuidance.Compose(Runtime, Library), StringComparison.Ordinal);
		Assert.Contains(expected, EmbeddedAgentGuidance.ComposeForPane(Runtime, Library), StringComparison.Ordinal);
	}

	[Fact]
	public void AnEmptyLibraryHasNoListButKeepsTheGuidance() {
		string text = EmbeddedAgentGuidance.Compose(Runtime, Library);

		Assert.DoesNotContain("## Script library", text, StringComparison.Ordinal);
		Assert.Contains("check\nthe library with `mcp__weavie__listLibraryScripts`", text, StringComparison.Ordinal);
		Assert.Contains("save it to the personal library without asking", text, StringComparison.Ordinal);
		Assert.Contains("repository library only when the user asks", text, StringComparison.Ordinal);
	}

	[Fact]
	public void TheListIsReadWhenComposed() {
		var library = Library;
		Assert.DoesNotContain("- later:", EmbeddedAgentGuidance.Compose(Runtime, library), StringComparison.Ordinal);

		Entry("personal", "later", "Saved later.");

		Assert.Contains("- later: Saved later.", EmbeddedAgentGuidance.Compose(Runtime, library), StringComparison.Ordinal);
	}

	[Fact]
	public void AnUnreadableLibraryFolderIsNamedInPlaceOfTheList() {
		var library = new ScriptLibrary(new UnreadableFiles(), "/home/me/.weavie/scripts", "/repo/.weavie/scripts");

		string text = EmbeddedAgentGuidance.Compose(Runtime, library);

		Assert.Contains("## Script library\nThe personal script library folder /home/me/.weavie/scripts couldn't be read: Access denied.\n\n## Host runtime",
			text, StringComparison.Ordinal);
	}

	private sealed class UnreadableFiles : IScriptLibraryFiles {
		public IReadOnlyList<ScriptLibraryItem> List(string folder) => throw new UnauthorizedAccessException("Access denied.");

		public string ReadText(string path) => throw new UnauthorizedAccessException("Access denied.");

		public void CopyFile(string source, string destination) => throw new UnauthorizedAccessException("Access denied.");

		public bool FolderExists(string folder) => false;

		public void DeleteFolder(string folder) => throw new UnauthorizedAccessException("Access denied.");
	}
}
