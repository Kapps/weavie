using System.Text.Json;
using System.Text.Json.Serialization;
using Weavie.Core.FileSystem;

namespace Weavie.Core.Sessions;

/// <summary>One deleted session, and who deleted it and why.</summary>
/// <param name="Id">The session id; a new session on the same folder gets the same one.</param>
/// <param name="Repo">The repository root.</param>
/// <param name="Branch">The branch checked out in its folder, if any.</param>
/// <param name="ProviderId">The agent provider it ran.</param>
/// <param name="ConversationId">The provider's id for its main conversation, which a resume reopens.</param>
/// <param name="PullRequest">Its pull request's URL and state when deleted, if it had one.</param>
/// <param name="DeletedAt">When it was deleted.</param>
/// <param name="By">Who deleted it: the user, the agent of a named session, or Weavie.</param>
/// <param name="Reason">Why, as the deleting agent said or Weavie saw; none for the user's own delete.</param>
public sealed record DeletedSession(
	string Id, string Repo, string? Branch, string ProviderId, string? ConversationId, string? PullRequest, DateTimeOffset DeletedAt, string By, string? Reason);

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
