using Weavie.Core.Scripts;
using Weavie.Scripts;

namespace Weavie.Hosting.Tests;

/// <summary>A script library over folders that never exist, for agent sessions whose tests arm nothing from it.</summary>
internal static class TestScriptLibrary {
	private static readonly string Missing = Path.Combine(Path.GetTempPath(), $"weavie-no-scripts-{Guid.NewGuid():N}");

	public static ScriptLibrary Empty { get; } = new(DiskScriptLibraryFiles.Instance, Path.Combine(Missing, "personal"), Path.Combine(Missing, "repository"));
}
