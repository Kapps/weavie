using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.Workspaces;

namespace Weavie.Hosting.Machines;

/// <summary>A folder that was opened as a workspace on a machine.</summary>
/// <param name="Path">Where the machine's runner serves it, under its own address and ending in a slash.</param>
/// <param name="Folder">Its folder on that machine.</param>
/// <param name="Origin">The folder's git <c>origin</c> without credentials, or null when it has none.</param>
public sealed record MachineWorkspace(string Path, string Folder, string? Origin);

/// <summary>An open workspace on a machine, and the token its bridge takes.</summary>
public sealed record OpenMachineWorkspace(string Path, string Folder, string? Origin, string Token);

/// <summary>Asks a runner to open <paramref name="Folder"/> as a workspace.</summary>
public sealed record OpenFolderRequest(string Folder);

/// <summary>Asks a runner to clone <paramref name="Origin"/> into a new folder of <paramref name="Parent"/> and open it.</summary>
public sealed record CloneRequest(string Origin, string Parent);

/// <summary>Why a runner refused, in words for the person who asked.</summary>
public sealed record MachineError(string Error);

/// <summary>The runner's machine API, shared by <see cref="RunnerClient"/> and the runner that answers it.</summary>
public static class MachineApi {
	/// <summary>Lists the workspaces known on the machine, most recent first.</summary>
	public const string Workspaces = "/workspaces";

	/// <summary>Finds the workspace of a repo (<c>?origin=</c>) opened before, <c>?folder=</c> first when given, starting it; no content when there is none.</summary>
	public const string Find = "/workspaces/find";

	/// <summary>Opens a folder.</summary>
	public const string Open = "/workspaces/open";

	/// <summary>Clones a repo and opens it.</summary>
	public const string Clone = "/workspaces/clone";

	/// <summary>Lists the folders inside one (<c>?path=</c>), marking checkouts of <c>?origin=</c>.</summary>
	public const string Folders = "/folders";
}

/// <summary>Source-generated contracts of the machine API.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(IReadOnlyList<MachineWorkspace>))]
[JsonSerializable(typeof(OpenMachineWorkspace))]
[JsonSerializable(typeof(OpenFolderRequest))]
[JsonSerializable(typeof(CloneRequest))]
[JsonSerializable(typeof(MachineError))]
[JsonSerializable(typeof(WorkspaceFolderListing))]
public sealed partial class MachineJson : JsonSerializerContext;
