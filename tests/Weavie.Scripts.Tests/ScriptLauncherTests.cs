using Xunit;

namespace Weavie.Scripts.Tests;

public sealed class ScriptLauncherTests {
	[Theory]
	[InlineData("python3 -I \"./ops/deploy watch.py\" --once", "ops/deploy watch.py")]
	[InlineData("python3.12 -u scripts/check.py", "scripts/check.py")]
	[InlineData("sh -eu ./ops/watch.sh", "ops/watch.sh")]
	[InlineData("node -- watch.mjs", "watch.mjs")]
	[InlineData("./bin/watch --quiet", "bin/watch")]
	[InlineData("python -c \"print(1)\" data.py", null)]
	[InlineData("python3 -m watch", null)]
	[InlineData("node -e \"some code\" data.js", null)]
	[InlineData("echo scripts/watch.py", null)]
	[InlineData("cat data.txt | sh", null)]
	[InlineData("python3 ../outside.py", null)]
	[InlineData("node linked/../a.mjs", null)]
	[InlineData("node a.mjs && node b.mjs", null)]
	public void FindsOnlyLiteralEntryFiles(string command, string? path) =>
		Assert.Equal(path, ScriptLauncher.EntryPath(command, Environment.CurrentDirectory));

	[Fact]
	public void AcceptsAnAbsoluteEntryFileInsideTheWorktree() {
		string prefix = OperatingSystem.IsWindows() ? "" : "exec ";
		string path = Path.Combine(Environment.CurrentDirectory, "watch file.py");
		Assert.Equal("watch file.py", ScriptLauncher.EntryPath($"""{prefix}python3 -I "{path}" """, Environment.CurrentDirectory));
	}
}
