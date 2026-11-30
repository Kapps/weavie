using System.Globalization;
using Weavie.Core.Processes;
using Weavie.Core.Scripts;

namespace Weavie.Hosting.Tests;

/// <summary>Ends each run at once with the code its script names: <c>exit 2</c> exits 2. Never starts a process.</summary>
internal sealed class ExitingScriptProcess : IScriptProcess {
	public static ExitingScriptProcess Instance { get; } = new();

	public Task<ProcessExit> RunAsync(ScriptLaunch launch, IProcessOutputSink output, CancellationToken ct) =>
		Task.FromResult(new ProcessExit(int.Parse(launch.Script.Split(' ')[1], CultureInfo.InvariantCulture), null));
}
