namespace Weavie.Core.Scripts;

/// <summary>Locates the <c>weavie</c> CLI that armed scripts call Weavie through, built into <c>script-bin</c> beside the host.</summary>
public static class ScriptCliBinary {
	/// <summary>The platform-specific executable name.</summary>
	public static string Name => OperatingSystem.IsWindows() ? "weavie.exe" : "weavie";

	/// <summary>The <c>script-bin</c> folder under <paramref name="baseDirectory"/>; throws when the CLI is not in it.</summary>
	public static string DirectoryIn(string baseDirectory) {
		ArgumentException.ThrowIfNullOrEmpty(baseDirectory);
		string directory = Path.Combine(baseDirectory, "script-bin");
		string path = Path.Combine(directory, Name);
		return File.Exists(path)
			? directory
			: throw new FileNotFoundException($"The weavie script CLI is missing: {path}. The build places it (see HookRelay.targets).", path);
	}
}
