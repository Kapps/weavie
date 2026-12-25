using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.Agents;
using Weavie.Core.FileSystem;
using Weavie.Workflows;

namespace Weavie.Core.Workflows;

/// <summary>What fills a role in one provider's sessions: provider-native ids, never inferred.</summary>
/// <param name="Provider">The provider that runs the role's steps.</param>
/// <param name="Model">The provider's model id.</param>
/// <param name="Options">The provider's config option values by option id.</param>
public sealed record WorkflowRoleAgent(string Provider, string Model, IReadOnlyDictionary<string, string> Options) {
	/// <summary>This agent as the engine's agent named <paramref name="role"/>.</summary>
	public WorkflowAgent For(string role) => new() { Name = role, Provider = Provider, Model = Model, Options = Options };
}

/// <summary>One saved role.</summary>
/// <param name="Role">The role name.</param>
/// <param name="Provider">The session provider it is for.</param>
/// <param name="Agent">What fills it there.</param>
public sealed record WorkflowRoleAssignment(string Role, string Provider, WorkflowRoleAgent Agent);

/// <summary>
/// The user's workflow roles: per session provider, the agent that fills each role, and the role new sessions start on.
/// An unusable file is never reset, so a role the user chose is never silently lost. See docs/specs/workflow-roles/design.md.
/// </summary>
public sealed partial class WorkflowRoleStore : StrictJsonDocumentStore<WorkflowRoleStore.State> {
	private const int Version = 1;
	private readonly Dictionary<string, long> _revisions = new(StringComparer.Ordinal);

	private long _reads;

	// Another process's save counts as a change to every provider: only the file as a whole is known to differ.
	private long Revision(string provider) => _reads + _revisions.GetValueOrDefault(provider);

	private void Save(string provider, State next) {
		Commit(next);
		_revisions[provider] = _revisions.GetValueOrDefault(provider) + 1;
	}

	/// <summary>The provider's saved roles and start settings from one committed state.</summary>
	public AgentRoleSnapshot Snapshot(string provider) {
		using (Shared()) return new(Revision(provider), Current.Providers.GetValueOrDefault(provider) ?? [],
			Current.Defaults.GetValueOrDefault(provider), Current.Starts.GetValueOrDefault(provider) ?? AgentStartSettings.Empty);
	}

	private void CheckRevision(string provider, long revision) {
		if (Revision(provider) != revision) throw new WorkflowException("Roles or defaults changed. Review the updated settings and try again.");
	}

	/// <summary>Creates and loads the store at <paramref name="path"/>.</summary>
	/// <param name="fileSystem">The filesystem the roles persist through.</param>
	/// <param name="path">The backing file.</param>
	public WorkflowRoleStore(IFileSystem fileSystem, string path) : base(fileSystem, path) {
		Load();
	}

	/// <summary>Open the store and move provider defaults into it before any sessions use them.</summary>
	public WorkflowRoleStore(IFileSystem fileSystem, string path, string controlsPath) : this(fileSystem, path) {
		ArgumentNullException.ThrowIfNull(fileSystem);
		if (!fileSystem.FileExists(controlsPath)) return;
		try {
			var document = JsonSerializer.Deserialize(fileSystem.ReadAllText(controlsPath), WorkflowRoleJson.Default.ControlDocument);
			if (document is not { Version: 1 }) throw new JsonException("Unrecognised ACP control defaults.");
			using (SharedChange()) {
				var next = Clone();
				foreach (var (provider, values) in document.Providers) {
					if (values is null) throw new JsonException($"Missing control defaults for {provider}.");
					var start = next.Starts.GetValueOrDefault(provider) ?? AgentStartSettings.Empty;
					var controls = new Dictionary<string, AgentControlDefault>(start.Controls, StringComparer.Ordinal);
					foreach (var (id, value) in values) controls.TryAdd(id, new(value, false));
					var merged = start with { Controls = controls };
					Validate(provider, next.Defaults.GetValueOrDefault(provider), merged);
					next.Starts[provider] = merged;
				}
				Commit(next);
			}
			fileSystem.DeleteFile(controlsPath);
		} catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or WorkflowException) {
			OnUnusable(null, new IOException($"Could not move provider defaults from '{controlsPath}'. {ex.Message}", ex));
		}
	}

	/// <inheritdoc/>
	protected override string Subject => "Workflow roles";

	/// <summary>What fills <paramref name="role"/> in <paramref name="providerId"/> sessions, or <see langword="null"/>.</summary>
	public WorkflowRoleAgent? Find(string providerId, string role) {
		using (Shared()) return Current.Providers.TryGetValue(providerId, out var roles) && roles.TryGetValue(role, out var agent) ? agent : null;
	}

	/// <summary>Every saved role, by provider then role.</summary>
	public IReadOnlyList<WorkflowRoleAssignment> All() {
		using (Shared()) {
			return [.. Current.Providers.OrderBy(p => p.Key, StringComparer.Ordinal)
				.SelectMany(p => p.Value.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => new WorkflowRoleAssignment(r.Key, p.Key, r.Value)))];
		}
	}

	/// <summary>
	/// Saves each of <paramref name="agents"/> as its role in <paramref name="providerId"/> sessions, all or none; throws
	/// <see cref="WorkflowException"/> for an entry the file couldn't be read back with.
	/// </summary>
	public void Set(string providerId, IReadOnlyDictionary<string, WorkflowRoleAgent> agents) => Set(providerId, agents, null);

	/// <summary>Saves a session preset only against the roles the user reviewed.</summary>
	public AgentModelSetup SaveRole(string providerId, string role, bool replace, long revision, AgentDefaultChoice choice) {
		ArgumentNullException.ThrowIfNull(choice);
		var setup = choice.Setup ?? throw new WorkflowException("This agent offers no model to save as a role.");
		var agent = new WorkflowRoleAgent(providerId, setup.Model, setup.Options);
		Set(providerId, new Dictionary<string, WorkflowRoleAgent> { [role] = agent }, next => {
			CheckRevision(providerId, revision);
			if (!replace && next.Providers.GetValueOrDefault(providerId)?.ContainsKey(role) == true) {
				throw new WorkflowException($"A role named \"{role}\" already exists.");
			}
			if (next.Defaults.GetValueOrDefault(providerId) == role) next.Starts[providerId] = new(null, choice.Controls);
		});
		return setup;
	}

	private void Set(string providerId, IReadOnlyDictionary<string, WorkflowRoleAgent> agents, Action<State>? prepare) {
		ArgumentNullException.ThrowIfNull(agents);
		if (Problem(providerId, agents) is { } problem) throw new WorkflowException(problem);
		using (SharedChange()) {
			var next = Clone();
			prepare?.Invoke(next);
			if (!next.Providers.TryGetValue(providerId, out var roles)) next.Providers.Add(providerId, roles = new(StringComparer.Ordinal));
			foreach (var (role, agent) in agents) roles[role] = agent;
			Save(providerId, next);
		}
		Changed?.Invoke();
	}

	/// <summary>Atomically replaces the model selection and its independent permission defaults.</summary>
	public void SetStart(string providerId, long revision, string? role, AgentStartSettings settings) {
		ArgumentNullException.ThrowIfNull(settings);
		using (SharedChange()) {
			CheckRevision(providerId, revision);
			var next = Clone();
			if (role is null) next.Defaults.Remove(providerId);
			else {
				if (!next.Providers.TryGetValue(providerId, out var roles) || !roles.ContainsKey(role)) {
					throw new WorkflowException($"No role \"{role}\" is saved for {providerId} sessions.");
				}
				next.Defaults[providerId] = role;
			}
			Validate(providerId, role, settings);
			next.Starts[providerId] = settings;
			Save(providerId, next);
		}
		Changed?.Invoke();
	}

	/// <summary>Raised after a role or a default was saved or removed, outside the store's lock.</summary>
	public event Action? Changed;

	/// <summary>
	/// Removes <paramref name="role"/> from <paramref name="providerId"/> sessions; false when none was saved. Throws
	/// <see cref="WorkflowException"/> for a name no role can have.
	/// </summary>
	public bool Clear(string providerId, string role) {
		if (!WorkflowSchema.IsRoleName(role)) throw new WorkflowException(NotARoleName(role));
		using (SharedChange()) {
			var next = Clone();
			if (!next.Providers.TryGetValue(providerId, out var roles) || !roles.Remove(role)) return false;
			if (roles.Count == 0) next.Providers.Remove(providerId);
			if (next.Defaults.GetValueOrDefault(providerId) == role) next.Defaults.Remove(providerId);
			Save(providerId, next);
		}
		Changed?.Invoke();
		return true;
	}

	/// <inheritdoc/>
	protected override State Empty() => new(new(StringComparer.Ordinal), new(StringComparer.Ordinal), new(StringComparer.Ordinal));

	/// <inheritdoc/>
	protected override State Read(string text) {
		_reads++;
		var document = JsonSerializer.Deserialize(text, WorkflowRoleJson.Default.Document) ?? throw new JsonException("The workflow role document is empty.");
		if (document.Version != Version) throw new JsonException($"The workflow role document is version {document.Version}; this build reads version {Version}.");
		var state = Empty();
		foreach (var (provider, roles) in document.Providers) {
			if (Problem(provider, roles) is { } problem) throw new JsonException(problem);
			state.Providers.Add(provider, new Dictionary<string, WorkflowRoleAgent>(roles, StringComparer.Ordinal));
		}
		foreach (var (provider, role) in document.Defaults ?? []) {
			if (!state.Providers.TryGetValue(provider, out var roles) || !roles.ContainsKey(role)) {
				throw new JsonException($"The default role \"{role}\" of {provider} sessions isn't a saved role.");
			}
			state.Defaults.Add(provider, role);
		}
		foreach (var (provider, start) in document.Starts ?? []) {
			Validate(provider, state.Defaults.GetValueOrDefault(provider), start);
			state.Starts.Add(provider, start);
		}
		return state;
	}

	private static void Validate(string provider, string? role, AgentStartSettings settings) {
		if (provider.Length == 0 || settings is null || (settings.Setup is { } setup && (role is not null || setup.Model.Length == 0 || setup.Summary.Length == 0
			|| setup.Options.Any(Invalid))) || settings.Controls.Any(pair => pair.Key.Length == 0 || string.IsNullOrEmpty(pair.Value?.Value))) {
			throw new JsonException($"Invalid agent defaults for {provider}.");
		}
		static bool Invalid(KeyValuePair<string, string> pair) => string.IsNullOrEmpty(pair.Key) || string.IsNullOrEmpty(pair.Value);
	}

	// The one rule for an entry, so nothing is saved that the file can't be read back with.
	private static string? Problem(string providerId, IReadOnlyDictionary<string, WorkflowRoleAgent> agents) =>
		providerId.Length == 0 ? "A workflow role needs a session provider."
		: agents.FirstOrDefault(entry => !WorkflowSchema.IsRoleName(entry.Key)) is { Key: { } name } ? NotARoleName(name)
		: agents.Values.Any(agent => agent.Provider.Length == 0 || agent.Model.Length == 0)
			? "A workflow role needs an agent provider and model."
		: null;

	private static string NotARoleName(string name) => $"\"{name}\" isn't a role name: use lowercase words joined by hyphens.";

	/// <inheritdoc/>
	protected override string Write(State state) => JsonSerializer.Serialize(
		new Document { Version = Version, Providers = state.Providers, Defaults = state.Defaults, Starts = state.Starts }, WorkflowRoleJson.Default.Document);

	/// <inheritdoc/>
	protected override Exception Failure(string message, Exception cause) => new WorkflowException(message);

	private State Clone() => new(
		Current.Providers.ToDictionary(p => p.Key, p => new Dictionary<string, WorkflowRoleAgent>(p.Value, StringComparer.Ordinal), StringComparer.Ordinal),
		new(Current.Defaults, StringComparer.Ordinal), new(Current.Starts, StringComparer.Ordinal));

	/// <summary>The loaded roles by provider, and each provider's default role.</summary>
	/// <param name="Providers">Per session provider, the agent of each role.</param>
	/// <param name="Defaults">Per session provider, the role its new sessions start on.</param>
	/// <param name="Starts">Independent model settings and access choices.</param>
	public sealed record State(Dictionary<string, Dictionary<string, WorkflowRoleAgent>> Providers, Dictionary<string, string> Defaults, Dictionary<string, AgentStartSettings> Starts);

	private sealed record ControlDocument(int Version, Dictionary<string, Dictionary<string, string>> Providers);

	private sealed class Document {
		public required int Version { get; set; }

		public required Dictionary<string, Dictionary<string, WorkflowRoleAgent>> Providers { get; set; }

		public Dictionary<string, string>? Defaults { get; set; }

		public Dictionary<string, AgentStartSettings>? Starts { get; set; }
	}

	[JsonSourceGenerationOptions(
		WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
	[JsonSerializable(typeof(ControlDocument))]
	[JsonSerializable(typeof(Document))]
	private sealed partial class WorkflowRoleJson : JsonSerializerContext;
}
