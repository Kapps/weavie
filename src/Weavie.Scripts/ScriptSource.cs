namespace Weavie.Scripts;

/// <summary>The archived text revision at one point in time, or the reason it could not be captured.</summary>
public sealed record ScriptCapture(string? Version, string? Error);

/// <summary>The workspace entry file named by a direct launcher and the capture made when it was armed.</summary>
public sealed record ScriptSource(string Path, ScriptCapture Armed);

/// <summary>A session's content-addressed archive of workspace entry files. The script engine serializes access.</summary>
public interface IScriptSourceArchive {
	/// <summary>Archives the workspace-relative entry file, returning a visible error if capture fails.</summary>
	ScriptCapture Capture(string path);

	/// <summary>Reads a retained version as text.</summary>
	string Read(string version);

	/// <summary>Removes saved versions no longer referenced by the persisted script records.</summary>
	void Retain(IReadOnlySet<string> versions);
}
