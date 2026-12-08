namespace Weavie.Workflows;

public sealed partial class WorkflowCatalog {
	// One workflow file's text, or why it couldn't be read.
	private sealed record WorkflowSource(string Id, WorkflowScope Scope, string Path, string? Text, string? Error, WorkflowScope? ShadowedBy);

	// Reads each source once, checking every continuation against the workflow it names, which is read first; a continuation back
	// into the chain being read is a loop.
	private sealed class ChainReader(IReadOnlyList<WorkflowSource> sources) {
		private readonly Dictionary<string, WorkflowCatalogEntry> _read = new(StringComparer.Ordinal);
		private readonly List<WorkflowSource> _chain = [];

		public IReadOnlyList<WorkflowCatalogEntry> Entries() => [.. sources.Select(Entry)];

		public WorkflowTarget Target(string id) {
			if (sources.FirstOrDefault(s => s.ShadowedBy is null && s.Id == id) is not { } source) {
				return new(null, $"no workflow \"{id}\" exists");
			}
			if (_chain.IndexOf(source) is >= 0 and int at) {
				return new(null, $"the continuations loop: {string.Join(" → ", _chain.Skip(at).Select(s => s.Id).Append(id))}");
			}
			var entry = Entry(source);
			return entry.Definition is { } definition ? new(definition, null) : new(null, $"workflow \"{id}\" is invalid: {entry.Error}");
		}

		public WorkflowCatalogEntry Read(WorkflowSource source) => Entry(source);

		private WorkflowCatalogEntry Entry(WorkflowSource source) {
			if (_read.TryGetValue(source.Path, out var entry)) return entry;
			_chain.Add(source);
			var read = source.Text is { } text ? WorkflowReader.Read(text, source.Id, Target) : null;
			_chain.RemoveAt(_chain.Count - 1);
			return _read[source.Path] = new WorkflowCatalogEntry {
				Id = source.Id,
				Scope = source.Scope,
				Path = source.Path,
				Definition = read?.Definition,
				Diagnostics = read?.Diagnostics ?? [WorkflowDiagnostic.Error("", new WorkflowPosition(1, 1), source.Error!)],
				ShadowedBy = source.ShadowedBy,
			};
		}
	}
}
