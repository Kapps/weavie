using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.Configuration;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Workspaces;

namespace Weavie.Core.Sessions;

/// <summary>
/// The per-workspace session overlay, persisted atomically to
/// <c>~/.weavie/workspaces/&lt;id&gt;/sessions.json</c> so a reopen (including a worker auto-update restart) comes
/// back with each slot's provider, loaded state, editor state, and ordered shell terminal IDs. Selection is
/// client-owned. Git
/// remains authoritative for the worktree set. The store also carries the last real shell-terminal size so a
/// restored pre-spawn matches the reattaching xterm's width. A malformed file is backed up to
/// <c>sessions.json.bad</c> and reset rather than throwing.
/// </summary>
public sealed partial class SessionStore : JsonDocumentStore {
	private List<SessionDescriptor> _items = [];
	// Last real shell-terminal size (fitted, active-pane term-resize); 0 = never recorded. See ShellSize.
	private int _shellCols;
	private int _shellRows;
	private List<string> _repos = [];
	private bool _homeClosed;

	/// <summary>Creates the store over <paramref name="path"/>, loading it now.</summary>
	/// <param name="fileSystem">The filesystem the overlay persists through.</param>
	/// <param name="path">The backing file.</param>
	public SessionStore(IFileSystem fileSystem, string path) : base(fileSystem, path) {
		Load();
	}

	/// <summary>Why persisted session ownership could not be restored, if any.</summary>
	public string? LoadFailure { get; private set; }

	/// <inheritdoc/>
	protected override void OnUnusable(string? text, Exception cause) {
		LoadFailure = $"Could not read session ownership in {FilePath}: {cause.Message}";
		base.OnUnusable(text, cause);
	}

	/// <inheritdoc/>
	protected override void OnPersistFailed(Exception cause) =>
		throw new IOException($"Could not persist sessions in {FilePath}: {cause.Message}", cause);

	/// <summary>Snapshot of the persisted sessions. Safe to enumerate.</summary>
	public IReadOnlyList<SessionDescriptor> Items {
		get {
			lock (Gate) {
				return [.. _items];
			}
		}
	}

	/// <summary>
	/// The last real shell-terminal size (from a fitted, active pane), or <c>null</c> if none was recorded. A
	/// restored session seeds its shell child with this so the pre-spawn width matches the reattaching xterm —
	/// otherwise the raw scrollback replay, laid out at the placeholder 80×24, stacks garbled at the real width.
	/// </summary>
	public (int Cols, int Rows)? ShellSize {
		get {
			lock (Gate) {
				return _shellCols > 0 && _shellRows > 0 ? (_shellCols, _shellRows) : null;
			}
		}
	}

	/// <summary>The roots of the repos the workspace has had sessions in.</summary>
	public IReadOnlyList<string> Repos {
		get {
			lock (Gate) {
				return [.. _repos];
			}
		}
	}

	/// <summary>
	/// True once the user deleted the session on the home folder, so it is not offered again. Set in memory and
	/// persisted by the next <see cref="Save"/>.
	/// </summary>
	public bool HomeClosed {
		get {
			lock (Gate) {
				return _homeClosed;
			}
		}
		set {
			lock (Gate) {
				_homeClosed = value;
			}
		}
	}

	/// <summary>
	/// Remembers <paramref name="root"/> as a repo the workspace has had a session in, persisted by the next
	/// <see cref="Save"/>. False when it was already remembered.
	/// </summary>
	public bool RememberRepo(string root) {
		ArgumentException.ThrowIfNullOrEmpty(root);
		lock (Gate) {
			if (_repos.Any(known => PathIdentity.Equals(known, root))) {
				return false;
			}

			_repos.Add(root);
			return true;
		}
	}

	/// <summary>Stops remembering <paramref name="root"/>, persisted by the next <see cref="Save"/>. False when it wasn't remembered.</summary>
	public bool ForgetRepo(string root) {
		ArgumentException.ThrowIfNullOrEmpty(root);
		lock (Gate) {
			return _repos.RemoveAll(known => PathIdentity.Equals(known, root)) > 0;
		}
	}

	/// <summary>
	/// Records the shell terminal's latest real size in memory, persisted by the next <see cref="Save"/> or
	/// <see cref="Flush"/> — not written per call, so a window-drag's resize storm doesn't thrash the file.
	/// </summary>
	public void RecordShellSize(int columns, int rows) {
		lock (Gate) {
			_shellCols = columns;
			_shellRows = rows;
		}
	}

	/// <summary>Persists the current overlay (including the latest recorded shell size) without replacing it —
	/// called at the graceful pre-restart / shutdown points so a resize since the last <see cref="Save"/> survives.</summary>
	public void Flush() {
		lock (Gate) {
			PersistLocked();
		}
	}

	/// <summary>Replaces the whole loaded-session overlay and persists it.</summary>
	public void Save(IReadOnlyList<SessionDescriptor> sessions) {
		ArgumentNullException.ThrowIfNull(sessions);
		lock (Gate) {
			var previous = _items;
			_items = [.. sessions];
			try {
				PersistLocked();
			} catch {
				_items = previous;
				throw;
			}
		}
	}

	/// <summary>Strictly reads one session document without repairing or writing to its source.</summary>
	public static SessionStoreSnapshot ReadSnapshot(IFileSystem fileSystem, string path) {
		ArgumentNullException.ThrowIfNull(fileSystem);
		ArgumentException.ThrowIfNullOrEmpty(path);
		if (!fileSystem.FileExists(path)) {
			throw new FileNotFoundException("The session snapshot does not exist.", path);
		}
		return ParseSnapshot(fileSystem.ReadAllText(path));
	}

	/// <summary>The worktrees that workspaces other than <paramref name="own"/> have sessions in.</summary>
	public static HashSet<string> WorktreesOfOthers(IFileSystem fileSystem, WorkspaceId own) {
		ArgumentNullException.ThrowIfNull(fileSystem);
		return new(
			fileSystem.EnumerateDirectory(WeaviePaths.Workspaces)
				.Where(entry => entry.IsDirectory && entry.Name != own.Value)
				.SelectMany(entry => WorktreesIn(fileSystem, WeaviePaths.WorkspaceSessionsFile(new WorkspaceId(entry.Name)))),
			PathIdentity.Comparer);
	}

	// A file that can't be read claims nothing; its own workspace reports it.
	private static IEnumerable<string> WorktreesIn(IFileSystem fileSystem, string path) {
		try {
			return fileSystem.FileExists(path) ? ReadSnapshot(fileSystem, path).Items.Select(item => item.WorktreePath) : [];
		} catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) {
			return [];
		}
	}

	/// <summary>Atomically writes a complete, already-projected session snapshot.</summary>
	public static void WriteSnapshot(IFileSystem fileSystem, string path, SessionStoreSnapshot snapshot) {
		ArgumentNullException.ThrowIfNull(fileSystem);
		ArgumentException.ThrowIfNullOrEmpty(path);
		ArgumentNullException.ThrowIfNull(snapshot);
		fileSystem.WriteAllTextAtomic(path, SerializeSnapshot(snapshot));
	}

	/// <inheritdoc/>
	protected override void Restore(string? text) {
		var snapshot = text is null ? null : ParseSnapshot(text);
		_items = snapshot is null ? [] : [.. snapshot.Items];
		_shellCols = snapshot?.ShellColumns ?? 0;
		_shellRows = snapshot?.ShellRows ?? 0;
		_repos = [.. snapshot?.Repos ?? []];
		_homeClosed = snapshot?.HomeClosed ?? false;
	}

	/// <inheritdoc/>
	protected override string Render() => SerializeSnapshot(new SessionStoreSnapshot {
		Items = _items,
		ShellColumns = _shellCols,
		ShellRows = _shellRows,
		Repos = _repos,
		HomeClosed = _homeClosed,
	});

	private static SessionStoreSnapshot ParseSnapshot(string text) {
		var document = JsonSerializer.Deserialize(text, SessionStoreJson.Default.SessionsDocument)
			?? throw new JsonException("Session document was empty.");
		if (document.Version != 4) {
			throw new JsonException($"Unsupported session document version {document.Version}.");
		}
		var entries = document.Sessions
			?? throw new JsonException("Session document has no sessions array.");
		return new SessionStoreSnapshot {
			Items = [.. entries.Select(ParseEntry)],
			ShellColumns = document.ShellCols,
			ShellRows = document.ShellRows,
			Repos = document.Repos is { } repos && repos.Any(string.IsNullOrWhiteSpace)
				? throw new JsonException("A remembered repo has no path.")
				: document.Repos ?? [],
			HomeClosed = document.HomeClosed,
		};
	}

	private static SessionDescriptor ParseEntry(SessionEntry? entry) {
		if (entry is null
			|| string.IsNullOrWhiteSpace(entry.Id)
			|| string.IsNullOrWhiteSpace(entry.Label)
			|| string.IsNullOrWhiteSpace(entry.WorktreePath)
			|| string.IsNullOrWhiteSpace(entry.AgentProviderId)
			|| entry.Loaded is not { } loaded
			|| entry.EditorSession is not { Open: not null } editorSession
			|| entry.ShellTerminals is null) {
			throw new JsonException("Session entry is missing required version 4 data.");
		}
		string[] shellTerminals = [.. entry.ShellTerminals.Select(id => {
			if (!ShellTerminalId.IsValid(id)) {
				throw new JsonException("A shell terminal id is not a lowercase GUID.");
			}
			return id;
		})];
		if (shellTerminals.Distinct(StringComparer.Ordinal).Count() != shellTerminals.Length) {
			throw new JsonException("A session contains duplicate shell terminal ids.");
		}

		return new SessionDescriptor {
			Id = new SessionId(entry.Id),
			Label = entry.Label,
			Name = entry.Name,
			LastActiveAt = entry.LastActiveAt,
			Unseen = entry.Unseen,
			WorktreePath = entry.WorktreePath,
			WorkflowDocumentsDirectory = entry.WorkflowDocumentsDirectory,
			Device = entry.Device,
			Loaded = loaded,
			AgentProviderId = entry.AgentProviderId,
			AgentControls = entry.AgentControls,
			EditorSession = editorSession,
			ShellTerminals = shellTerminals,
		};
	}

	private static string SerializeSnapshot(SessionStoreSnapshot snapshot) =>
		JsonSerializer.Serialize(new SessionsDocument {
			Version = 4,
			ShellCols = snapshot.ShellColumns,
			ShellRows = snapshot.ShellRows,
			Repos = [.. snapshot.Repos],
			HomeClosed = snapshot.HomeClosed,
			Sessions = [.. snapshot.Items.Select(ToEntry)],
		},
		SessionStoreJson.Default.SessionsDocument);

	private static SessionEntry ToEntry(SessionDescriptor session) => new() {
		Id = session.Id.Value,
		Label = session.Label,
		Name = session.Name,
		LastActiveAt = session.LastActiveAt,
		Unseen = session.Unseen,
		WorktreePath = session.WorktreePath,
		WorkflowDocumentsDirectory = session.WorkflowDocumentsDirectory,
		Device = session.Device,
		Loaded = session.Loaded,
		AgentProviderId = session.AgentProviderId,
		AgentControls = session.AgentControls,
		EditorSession = session.EditorSession,
		ShellTerminals = [.. session.ShellTerminals],
	};

	private sealed class SessionsDocument {
		[JsonPropertyName("version")]
		public int Version { get; set; }

		[JsonPropertyName("shellCols")]
		public int ShellCols { get; set; }

		[JsonPropertyName("shellRows")]
		public int ShellRows { get; set; }

		[JsonPropertyName("repos")]
		public List<string>? Repos { get; set; }

		[JsonPropertyName("homeClosed")]
		public bool HomeClosed { get; set; }

		[JsonPropertyName("sessions")]
		public List<SessionEntry?>? Sessions { get; set; }
	}

	private sealed class SessionEntry {
		[JsonPropertyName("id")]
		public string? Id { get; set; }

		[JsonPropertyName("label")]
		public string? Label { get; set; }

		[JsonPropertyName("name")]
		public string? Name { get; set; }

		[JsonPropertyName("lastActiveAt")]
		public DateTimeOffset? LastActiveAt { get; set; }

		[JsonPropertyName("unseen")]
		public bool Unseen { get; set; }

		[JsonPropertyName("worktreePath")]
		public string? WorktreePath { get; set; }

		[JsonPropertyName("workflowDocumentsDirectory")]
		public string? WorkflowDocumentsDirectory { get; set; }

		[JsonPropertyName("device")]
		public DeviceIdentity? Device { get; set; }

		[JsonPropertyName("loaded")]
		public bool? Loaded { get; set; }

		[JsonPropertyName("agentProviderId")]
		public string? AgentProviderId { get; set; }

		[JsonPropertyName("agentControls")]
		public SessionAgentControlsRecord? AgentControls { get; set; }

		[JsonPropertyName("editorSession")]
		public EditorSession? EditorSession { get; set; }

		[JsonPropertyName("shellTerminals")]
		public List<string?>? ShellTerminals { get; set; }
	}

	[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
	[JsonSerializable(typeof(SessionsDocument))]
	private sealed partial class SessionStoreJson : JsonSerializerContext;
}
