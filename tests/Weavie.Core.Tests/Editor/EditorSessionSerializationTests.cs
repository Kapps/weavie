using System.Text.Json;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Xunit;

namespace Weavie.Core.Tests;

public sealed class EditorSessionSerializationTests {
	[Fact]
	public void BuildRestoreJson_ListsExistingFilesWithoutContent() {
		var fs = new InMemoryFileSystem();
		fs.WriteAllText("/root/file.ts", "export const x = 1;\n");
		using var viewState = JsonDocument.Parse("""{"scrollTop":42}""");
		var session = new EditorSession {
			Active = "/root/file.ts",
			Open = [new EditorSessionEntry {
				Path = "/root/file.ts",
				ViewState = viewState.RootElement.Clone(),
			}],
		};

		using var message = JsonDocument.Parse(
			EditorSessionSerialization.BuildRestoreJson(session, 7, fs, _ => { }));
		var restored = message.RootElement.GetProperty("session");
		var entry = Assert.Single(restored.GetProperty("open").EnumerateArray());

		Assert.Equal(7, message.RootElement.GetProperty("revision").GetInt64());
		Assert.Equal("/root/file.ts", restored.GetProperty("active").GetString());
		Assert.Equal(42, entry.GetProperty("viewState").GetProperty("scrollTop").GetInt32());
		Assert.False(entry.TryGetProperty("content", out _));
	}

	[Theory]
	[InlineData("""{"line":150}""")]
	[InlineData("""{"line":150,"column":7}""")]
	[InlineData("""{"fragment":"setup"}""")]
	public void ATabsTarget_SurvivesAPageSnapshotTheDiskAndARestore(string target) {
		var fs = new InMemoryFileSystem();
		fs.WriteAllText("/root/file.md", "x");
		string snapshot = $$"""{"active":null,"open":[{"path":"/root/file.md","viewState":null,"target":{{target}}}]}""";
		Assert.True(EditorSessionSerialization.TryDeserialize(snapshot, out var reported, out _));
		Assert.True(EditorSessionSerialization.TryDeserialize(EditorSessionSerialization.Serialize(reported!), out var loaded, out _));

		using var message = JsonDocument.Parse(EditorSessionSerialization.BuildRestoreJson(loaded!, 7, fs, _ => { }));

		var restored = Assert.Single(message.RootElement.GetProperty("session").GetProperty("open").EnumerateArray()).GetProperty("target");
		using var expected = JsonDocument.Parse(target);
		Assert.True(JsonElement.DeepEquals(expected.RootElement, restored), restored.GetRawText());
	}

	[Fact]
	public void BuildRestoreJson_DropsMissingFilesAndKeepsOnesOutsideTheWorktree() {
		var fs = new InMemoryFileSystem();
		fs.WriteAllText("/root/in.ts", "x");
		fs.WriteAllText("/elsewhere/foreign.ts", "y");
		fs.WriteAllText("/scratch/untitled-1", "z");
		var session = new EditorSession {
			Active = "/elsewhere/foreign.ts",
			Open = [
				new EditorSessionEntry { Path = "/root/in.ts" },
				new EditorSessionEntry { Path = "/root/missing.ts" },
				new EditorSessionEntry { Path = "/elsewhere/foreign.ts" },
				new EditorSessionEntry { Path = "/scratch/untitled-1", Scratch = true },
			],
		};

		using var message = JsonDocument.Parse(
			EditorSessionSerialization.BuildRestoreJson(session, 7, fs, _ => { }));
		var restored = message.RootElement.GetProperty("session");
		var open = restored.GetProperty("open").EnumerateArray()
			.Select(entry => entry.GetProperty("path").GetString()).ToList();

		Assert.Equal(["/root/in.ts", "/elsewhere/foreign.ts", "/scratch/untitled-1"], open);
		Assert.Equal("/elsewhere/foreign.ts", restored.GetProperty("active").GetString());
	}
}
