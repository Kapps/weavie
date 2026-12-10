using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Sessions;

/// <summary>Who deleted a session.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DeletedBy>))]
public enum DeletedBy {
	/// <summary>The user, from the Delete Session dialog.</summary>
	User,

	/// <summary>The agent of the session named by <see cref="DeletedSession.BySession"/>.</summary>
	Agent,

	/// <summary>Weavie, because the session's folder was gone.</summary>
	Vanished,
}

/// <summary>One deleted session: what it was, and who deleted it and why.</summary>
public sealed record DeletedSession {
	/// <summary>The session id; a new session on the same folder gets the same id.</summary>
	public required string Id { get; init; }

	/// <summary>The session's label, usually its branch.</summary>
	public required string Label { get; init; }

	/// <summary>The repository root.</summary>
	public required string Repo { get; init; }

	/// <summary>The folder the session ran in.</summary>
	public required string Worktree { get; init; }

	/// <summary>The branch checked out there, or <see langword="null"/> when it had none.</summary>
	public required string? Branch { get; init; }

	/// <summary>The agent provider the session ran.</summary>
	public required string ProviderId { get; init; }

	/// <summary>The provider's id for the session's main conversation, which a new session on the same folder can resume.</summary>
	public required string? ConversationId { get; init; }

	/// <summary>The session's pull request URL, when it had one.</summary>
	public required string? PullRequest { get; init; }

	/// <summary>That pull request's state when the session was deleted: open, merged or closed.</summary>
	public required string? PullRequestState { get; init; }

	/// <summary>When it was deleted.</summary>
	public required DateTimeOffset DeletedAt { get; init; }

	/// <summary>Who deleted it.</summary>
	public required DeletedBy By { get; init; }

	/// <summary>The label of the session whose agent deleted it, for <see cref="DeletedBy.Agent"/>.</summary>
	public required string? BySession { get; init; }

	/// <summary>Why, as the deleting agent stated it or Weavie observed it; <see langword="null"/> for the user's own delete.</summary>
	public required string? Reason { get; init; }
}

/// <summary>Every session deleted from a workspace, oldest first, at <c>~/.weavie/workspaces/&lt;id&gt;/deleted-sessions.json</c>.</summary>
public sealed partial class DeletedSessionLog : JsonDocumentStore {
	private readonly List<DeletedSession> _deleted = [];

	/// <summary>Creates the log over <paramref name="path"/>, loading what it holds now.</summary>
	public DeletedSessionLog(IFileSystem fileSystem, string path) : base(fileSystem, path) {
		Load();
	}

	/// <summary>Records one deletion.</summary>
	public void Record(DeletedSession deleted) {
		ArgumentNullException.ThrowIfNull(deleted);
		lock (Gate) {
			_deleted.Add(deleted);
			PersistLocked();
		}
	}

	/// <summary>Every deletion, newest first.</summary>
	public IReadOnlyList<DeletedSession> All() {
		lock (Gate) {
			return [.. Enumerable.Reverse(_deleted)];
		}
	}

	/// <summary>The latest deletion of session <paramref name="id"/>, or <see langword="null"/>.</summary>
	public DeletedSession? Latest(string id) => All().FirstOrDefault(deleted => deleted.Id == id);

	/// <inheritdoc/>
	protected override void Restore(string? text) {
		_deleted.Clear();
		if (text is not null) {
			_deleted.AddRange(JsonSerializer.Deserialize(text, DeletedJson.Default.ListDeletedSession)
				?? throw new JsonException("The deleted-session log is not a list."));
		}
	}

	/// <inheritdoc/>
	protected override string Render() => JsonSerializer.Serialize(_deleted, DeletedJson.Default.ListDeletedSession);

	[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
	[JsonSerializable(typeof(List<DeletedSession>))]
	internal sealed partial class DeletedJson : JsonSerializerContext;
}
