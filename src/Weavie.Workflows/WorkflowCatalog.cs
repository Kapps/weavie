namespace Weavie.Workflows;

/// <summary>Where a workflow file lives; a more specific scope overrides a less specific one with the same id.</summary>
public enum WorkflowScope {
	/// <summary>Shipped with the host.</summary>
	BuiltIn,

	/// <summary>The user's own, for every project.</summary>
	Personal,

	/// <summary>This repository's.</summary>
	Repository,
}

/// <summary>One workflow file the catalog found, valid or not.</summary>
public sealed record WorkflowCatalogEntry {
	/// <summary>The workflow id: the file name without <c>.yaml</c>.</summary>
	public required string Id { get; init; }

	/// <summary>Where the file lives.</summary>
	public required WorkflowScope Scope { get; init; }

	/// <summary>The file's path; built-ins read <c>built-in:&lt;id&gt;.yaml</c>.</summary>
	public required string Path { get; init; }

	/// <summary>The definition, or <see langword="null"/> when the file is broken.</summary>
	public required WorkflowDefinition? Definition { get; init; }

	/// <summary>Why the file is broken; empty when valid.</summary>
	public required IReadOnlyList<WorkflowDiagnostic> Diagnostics { get; init; }

	/// <summary>The scope whose same-id file overrides this one, or <see langword="null"/> when this one wins.</summary>
	public required WorkflowScope? ShadowedBy { get; init; }

	/// <summary>Why the file can't run, as one line; empty when valid.</summary>
	public string Error => string.Join("; ", Diagnostics.Where(d => !d.IsWarning));

	/// <summary>
	/// Whether a start from a prompt alone offers this workflow: it wins its id and declares no inputs. A broken
	/// winner is offered so its <see cref="Error"/> can be shown.
	/// </summary>
	public bool OfferedForPrompt => ShadowedBy is null && Definition is not { Inputs.Count: > 0 };
}

/// <summary>
/// Every workflow visible from one worktree: built-in, personal, and repository files, re-read on each call so
/// an edit shows at once. File inputs resolve against <paramref name="worktree"/>.
/// </summary>
public sealed partial class WorkflowCatalog(string worktree, string personalDirectory, string repositoryDirectory) {
	private const string Extension = ".yaml";
	private const string BuiltInResourcePrefix = "Weavie.Workflows.BuiltIn.";

	/// <summary>Every workflow file visible from the worktree, including shadowed and broken ones.</summary>
	public IReadOnlyList<WorkflowCatalogEntry> List() => new ChainReader(Sources()).Entries();

	// Each file once, the most specific first within an id, ids in order; a shadowed source says which scope shadows it.
	private List<WorkflowSource> Sources() => [.. BuiltIns()
		.Concat(Directory(personalDirectory, WorkflowScope.Personal))
		.Concat(Directory(repositoryDirectory, WorkflowScope.Repository))
		.GroupBy(source => source.Id, StringComparer.Ordinal)
		.OrderBy(group => group.Key, StringComparer.Ordinal)
		.SelectMany(group => {
			var ordered = group.OrderByDescending(source => source.Scope).ToList();
			return ordered.Select((source, i) => i == 0 ? source : source with { ShadowedBy = ordered[0].Scope });
		})];

	/// <summary>
	/// Resolves <paramref name="id"/> once, reads <paramref name="inputs"/> against this worktree with access to the
	/// inherited run documents directory, and fills its roles through <paramref name="roles"/>.
	/// </summary>
	public WorkflowLaunch Prepare(
		string id, System.Text.Json.JsonElement inputs, string? documentsDirectory, WorkflowStartPrompt prompt, IWorkflowRoleResolver roles) {
		ArgumentNullException.ThrowIfNull(prompt);
		return Prepare(id, inputs, documentsDirectory, !prompt.IsEmpty, prompt, roles);
	}

	/// <summary>
	/// Prepares <paramref name="id"/> as a continuation target: as <see cref="Prepare(string, System.Text.Json.JsonElement, string?, WorkflowStartPrompt, IWorkflowRoleResolver)"/>,
	/// for a run that keeps the continuing run's <paramref name="documentsDirectory"/> and saved <paramref name="prompt"/>.
	/// </summary>
	public WorkflowLaunch PrepareContinuation(
		string id, System.Text.Json.JsonElement inputs, string documentsDirectory, WorkflowPrompt prompt, IWorkflowRoleResolver roles) {
		ArgumentNullException.ThrowIfNull(prompt);
		return Prepare(id, inputs, documentsDirectory, prompt.Text.Length > 0 || prompt.Images.Count > 0, WorkflowStartPrompt.None, roles);
	}

	private WorkflowLaunch Prepare(
		string id, System.Text.Json.JsonElement inputs, string? documentsDirectory, bool hasPrompt, WorkflowStartPrompt prompt, IWorkflowRoleResolver roles) {
		ArgumentNullException.ThrowIfNull(roles);
		var (entry, definition) = Startable(id);
		if (definition.UsesPrompt && !hasPrompt) {
			throw new WorkflowException($"Workflow {id} can't start: it uses {{{{run.prompt}}}}, and no prompt was given.");
		}

		var read = WorkflowTransitions.ReadInputs(definition, inputs, new WorkflowFileScope(worktree, documentsDirectory));
		var resolved = roles.Resolve(definition);
		IReadOnlyList<WorkflowAgent> filled = [.. definition.Roles.Select(role => resolved.FirstOrDefault(agent => agent.Name == role)
			?? throw new InvalidOperationException($"The role resolver left role \"{role}\" unfilled."))];
		return new WorkflowLaunch(definition, entry.Path, read, prompt, filled);
	}

	/// <summary>The entry that wins for <paramref name="id"/>, or <see langword="null"/> when no scope has one.</summary>
	public WorkflowCatalogEntry? Winner(string id) => List().FirstOrDefault(e => e.ShadowedBy is null && e.Id == id);

	private WorkflowCatalogEntry Resolve(string id) => Winner(id) ?? throw new WorkflowException(
		$"No workflow \"{id}\" exists; the workflows are: {string.Join(", ", List().Where(e => e.ShadowedBy is null).Select(e => e.Id))}.");

	private (WorkflowCatalogEntry Entry, WorkflowDefinition Definition) Startable(string id) {
		var entry = Resolve(id);
		return (entry, entry.Definition ?? throw new WorkflowException(
			$"Workflow \"{id}\" ({entry.Path}) is invalid: {entry.Error}"));
	}

	/// <summary>The problems in the saved workflow that wins for <paramref name="id"/>; empty when valid.</summary>
	public IReadOnlyList<WorkflowDiagnostic> Validate(string id) => Resolve(id).Diagnostics;

	/// <summary>The problems in proposed workflow <paramref name="text"/>; no file is touched.</summary>
	public IReadOnlyList<WorkflowDiagnostic> ValidateText(string text) {
		var alone = WorkflowReader.ReadProposal(text);
		if (alone.Definition is not { } proposed) return alone.Diagnostics;
		// The proposal stands in for the file it would be, so a continuation back to it is a loop.
		var proposal = new WorkflowSource(proposed.Id, WorkflowScope.Repository, $"proposed:{proposed.Id}", text, null, null);
		List<WorkflowSource> sources = [.. Sources().Select(s => s.Id == proposed.Id && s.ShadowedBy is null ? s with { ShadowedBy = WorkflowScope.Repository } : s), proposal];
		return new ChainReader(sources).Read(proposal).Diagnostics;
	}

	/// <summary>Copies the valid workflow <paramref name="id"/> into the more specific <paramref name="scope"/>; returns the new path.</summary>
	public string Fork(string id, WorkflowScope scope) {
		var (entry, definition) = Startable(id);
		if (scope <= entry.Scope) {
			throw new WorkflowException($"Workflow \"{id}\" is already {entry.Scope}, so a {scope} copy would not override it; edit {entry.Path} instead.");
		}

		string folder = Folder(scope);
		System.IO.Directory.CreateDirectory(folder);
		string path = System.IO.Path.Combine(folder, id + Extension);
		using var writer = new StreamWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write));
		writer.Write(definition.SourceText);
		return path;
	}

	/// <summary>The folder holding <paramref name="scope"/>'s workflow files, which may not exist yet.</summary>
	public string Folder(WorkflowScope scope) => scope switch {
		WorkflowScope.Personal => personalDirectory,
		WorkflowScope.Repository => repositoryDirectory,
		_ => throw new WorkflowException("Built-in workflows have no folder."),
	};

	private static IEnumerable<WorkflowSource> Directory(string directory, WorkflowScope scope) =>
		System.IO.Directory.Exists(directory)
			? System.IO.Directory.EnumerateFiles(directory, "*" + Extension).Select(file => FileSource(file, scope))
			: [];

	private static WorkflowSource FileSource(string file, WorkflowScope scope) {
		string id = System.IO.Path.GetFileNameWithoutExtension(file);
		try {
			return new(id, scope, file, File.ReadAllText(file), null, null);
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			return new(id, scope, file, null, ex.Message, null);
		}
	}

	private static IEnumerable<WorkflowSource> BuiltIns() {
		var assembly = typeof(WorkflowCatalog).Assembly;
		foreach (string name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(BuiltInResourcePrefix, StringComparison.Ordinal))) {
			using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
			string id = name[BuiltInResourcePrefix.Length..^Extension.Length];
			yield return new(id, WorkflowScope.BuiltIn, $"built-in:{id}{Extension}", reader.ReadToEnd(), null, null);
		}
	}
}

/// <summary>Fills a definition's roles for the session that will run it.</summary>
public interface IWorkflowRoleResolver {
	/// <summary>
	/// One agent per role in <see cref="WorkflowDefinition.Roles"/>, each named for its role; throws
	/// <see cref="WorkflowException"/> when that session can't run the definition or a role has no agent.
	/// </summary>
	IReadOnlyList<WorkflowAgent> Resolve(WorkflowDefinition definition);
}

/// <summary>
/// A resolved workflow ready to start: its definition, where it came from, its read inputs, its prompt, and the agent
/// filling each of its roles. Only the catalog prepares one, so no launch has an unfilled role.
/// </summary>
public sealed class WorkflowLaunch {
	internal WorkflowLaunch(
		WorkflowDefinition definition, string sourcePath, Dictionary<string, WorkflowValue> inputs, WorkflowStartPrompt prompt,
		IReadOnlyList<WorkflowAgent> roles) {
		Definition = definition;
		SourcePath = sourcePath;
		Inputs = inputs;
		Prompt = prompt;
		Roles = roles;
	}

	/// <summary>The definition to run.</summary>
	public WorkflowDefinition Definition { get; }

	/// <summary>Where the definition's file lives.</summary>
	public string SourcePath { get; }

	/// <summary>The read inputs.</summary>
	public Dictionary<string, WorkflowValue> Inputs { get; }

	/// <summary>What the run is started with.</summary>
	public WorkflowStartPrompt Prompt { get; }

	/// <summary>The agent filling each role, named for it, in <see cref="WorkflowDefinition.Roles"/> order.</summary>
	public IReadOnlyList<WorkflowAgent> Roles { get; }
}

/// <summary>A workflow request the engine refuses, with a message meant for the agent or user.</summary>
public sealed class WorkflowException(string message) : Exception(message);
