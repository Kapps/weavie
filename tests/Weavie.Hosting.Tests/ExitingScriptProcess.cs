using System.Globalization;
using Weavie.Scripts;

namespace Weavie.Hosting.Tests;

/// <summary>Ends each run at once with the code its script names: <c>exit 2</c> exits 2. Never starts a process.</summary>
internal sealed class ExitingScriptProcess : IScriptProcess {
	public static ExitingScriptProcess Instance { get; } = new();

	public Task<ScriptExit> RunAsync(ScriptLaunch launch, ScriptOutputTail output, CancellationToken ct) =>
		Task.FromResult(new ScriptExit(int.Parse(launch.Script.Split(' ')[1], CultureInfo.InvariantCulture), null));
}
