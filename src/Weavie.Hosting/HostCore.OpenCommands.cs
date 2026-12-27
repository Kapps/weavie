using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Json;

namespace Weavie.Hosting;

// The commands that open a diff, the review or another tab in a session, whoever runs them and whether or not a page
// shows it. The page asks for what a user's run leaves out before the command gets here. See docs/specs/commands.md.
public sealed partial class HostCore {
	private void RegisterOpenCommands(HostSession session) {
		void Handle(string id, Func<JsonElement, CancellationToken, Task<CommandResult>> run) =>
			session.Commands.RegisterHandler(id, (args, ct) => run(JsonElement.Parse(args ?? "{}"), ct));
		void HandleNow(string id, Func<JsonElement, CommandResult> run) => Handle(id, (args, _) => Task.FromResult(run(args)));

		void HandleDiff(string id, Func<JsonElement, CancellationToken, Task<CommandResult>> run) => Handle(id, (args, ct) => {
			session.AskForReview();
			return run(args, ct);
		});

		HandleDiff(CoreCommands.DiffAgainst, (args, ct) => NamedArg(args, "ref") is { } reference
			? ChooseDiffAgainstAsync(session, reference, ct)
			: Task.FromResult(CommandResult.Failure("Pass 'ref': the branch, tag, or commit to diff against.")));
		HandleDiff(CoreCommands.DiffAgainstHead, (_, ct) => ChooseDiffAgainstAsync(session, "HEAD", ct));
		HandleDiff(CoreCommands.DiffAgainstParent, (_, ct) => ChooseDiffAgainstAsync(session, "HEAD^", ct));
		HandleDiff(CoreCommands.DiffAgainstBranchBase, (_, ct) => DiffAgainstBaseAsync(session, ct));
		HandleNow(CoreCommands.ReviewOverview, _ => {
			session.OpenReview(ReviewPlacement.Top, EditorOpenIntent.Navigation);
			return CommandResult.Success();
		});
		HandleNow(CoreCommands.ReviewOpen, args => OpenReview(session, args));
		HandleNow(CoreCommands.OpenAgentPlan, _ => session.OpenNewestAgentPlan()
			? CommandResult.Success()
			: CommandResult.Failure("No completed plan is available yet."));
		HandleNow(CoreCommands.OpenAgentCard, args => OpenCard(session, args));
		HandleNow(CoreCommands.OpenUrl, args => OpenUrl(session, args));
	}

	private static string? NamedArg(JsonElement args, string name) =>
		args.GetStringOrNull(name)?.Trim() is { Length: > 0 } value ? value : null;

	private static CommandResult OpenReview(HostSession session, JsonElement args) {
		if (NamedArg(args, "path") is not { } path) {
			session.OpenReview(null, EditorOpenIntent.Navigation);
			return CommandResult.Success();
		}

		string full = Path.GetFullPath(path, session.WorkspaceRoot);
		if (session.Changes.TurnChangeSummaries().FirstOrDefault(file => PathIdentity.Equals(file.Change.Path, full)) is not { } file) {
			return CommandResult.Failure($"'{path}' isn't in the review.");
		}

		// The embedded Claude sends scalars as strings.
		int line = args.TryGetProperty("line", out var value) && int.TryParse(value.ToString(), out int asked) ? Math.Max(1, asked) : file.Line;
		session.OpenReview(new ReviewPlacement(new ReviewLocation(file.Change.Path, line), 0), EditorOpenIntent.Navigation);
		return CommandResult.Success();
	}

	private static CommandResult OpenCard(HostSession session, JsonElement args) {
		string? kind = NamedArg(args, "kind");
		string? conversationId = NamedArg(args, "conversationId");
		string? id = NamedArg(args, kind == AgentDashboards.ItemType ? "dashboardId" : "blockId");
		var conversation = session.Agent.Output.View(session.Agent.Provider.Id, conversationId);
		// The page's cardTabPath builds the same paths.
		string? path = kind switch {
			"subagent" or "aside" when conversationId is not null && conversation.Rows.Count > 0 => $"{kind}:{conversationId}",
			AgentDashboards.ItemType when id is not null && conversation.Dashboard(id) is not null => AgentDashboards.TabPath(conversationId, id),
			"block" or "walkthrough" when id is not null && conversation.Block(id) is { Finding: null } => $"{kind}:{id}@{conversationId}",
			_ => null,
		};
		if (path is null) {
			return CommandResult.Failure("This session has no such card. Name it by 'kind': subagent or aside with its conversationId, "
				+ "dashboard with its dashboardId, block or walkthrough with its blockId.");
		}

		session.OpenEditorOverlay(path, kind!, SessionCommands.Flag(args, "background") ? EditorOpenIntent.Background : EditorOpenIntent.Navigation);
		return CommandResult.Success();
	}

	private CommandResult OpenUrl(HostSession session, JsonElement args) {
		if (NamedArg(args, "url") is not { } url || !IsHttpUrl(url)) {
			return CommandResult.Failure("Pass 'url': the http(s) address to open.");
		}

		// Connecting asks the user for a key, in the page and in their browser.
		if (!session.View.IsShown && _sources.IdFor(url) is { } service && !_sources.IsConnected(url)) {
			return CommandResult.Failure($"Opening this needs {_credentials.Require(service).DisplayName} connected. "
				+ "Ask the user to connect it, or to switch to this session first.");
		}

		OpenTargetForWeb(session, url);
		return CommandResult.Success();
	}
}
