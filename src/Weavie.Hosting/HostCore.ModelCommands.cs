using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Editor;
using Weavie.Core.FileSystem;
using Weavie.Core.Json;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

// The page's commands that open a diff or a tab, as the session's agent runs them: the host opens it in that session,
// so it works whether or not a page shows the session. A run that needs the page (a prompt, the focused card) goes
// there, and says what to pass instead when no page shows the session. See docs/specs/commands.md.
public sealed partial class HostCore {
	private const string NameACard = "Name the card by 'kind': subagent or aside with its conversationId, dashboard with its "
		+ "dashboardId, block or walkthrough with its blockId.";

	private void RegisterModelCommands(HostSession session) {
		void Handle(string id, Func<JsonElement, CancellationToken, Task<CommandResult>> run) =>
			session.Commands.RegisterModelHandler(id, (args, ct) => run(JsonElement.Parse(args ?? "{}"), ct));
		void HandleNow(string id, Func<JsonElement, CommandResult> run) => Handle(id, (args, _) => Task.FromResult(run(args)));
		Task<CommandResult> InPage(string id, JsonElement args, string unshown, CancellationToken ct) =>
			InvokeWebCommandAsync(session, id, args.GetRawText(), unshown, ct);

		Handle(CoreCommands.DiffAgainst, (args, ct) => NamedArg(args, "ref") is { } reference
			? OpenDiffAsync(session, () => ChooseDiffAgainstAsync(session, reference, ct))
			: InPage(CoreCommands.DiffAgainst, args, "Pass 'ref': the branch, tag, or commit to diff against.", ct));
		Handle(CoreCommands.DiffAgainstHead, (_, ct) => OpenDiffAsync(session, () => ChooseDiffAgainstAsync(session, "HEAD", ct)));
		Handle(CoreCommands.DiffAgainstParent, (_, ct) => OpenDiffAsync(session, () => ChooseDiffAgainstAsync(session, "HEAD^", ct)));
		Handle(CoreCommands.DiffAgainstBranchBase, (_, ct) => OpenDiffAsync(session, () => DiffAgainstBaseAsync(session, ct)));
		HandleNow(CoreCommands.ReviewOverview, _ => {
			session.OpenReview(ReviewPlacement.Top);
			return CommandResult.Success("Opened the session overview.");
		});
		HandleNow(CoreCommands.ReviewOpen, args => OpenReview(session, args));
		HandleNow(CoreCommands.OpenAgentPlan, _ => session.OpenNewestAgentPlan()
			? CommandResult.Success("Opened the newest plan.")
			: CommandResult.Failure("This session has no completed plan."));
		Handle(CoreCommands.OpenAgentCard, (args, ct) => NamedArg(args, "kind") is { } kind
			? Task.FromResult(OpenCard(session, kind, args))
			: InPage(CoreCommands.OpenAgentCard, args, NameACard, ct));
		Handle(CoreCommands.OpenUrl, (args, ct) => {
			if (NamedArg(args, "url") is not { } url) {
				return InPage(CoreCommands.OpenUrl, args, "Pass 'url': the http(s) address to open.", ct);
			}

			if (!IsHttpUrl(url)) {
				return Task.FromResult(CommandResult.Failure($"'{url}' isn't an http(s) address."));
			}

			// Connecting asks the user for a key, in the page and in their browser.
			if (_sources.IdFor(url) is { } service && !_sources.IsConnected(url)) {
				return InPage(CoreCommands.OpenUrl, args, $"Opening this needs {_credentials.Require(service).DisplayName} connected. "
					+ "Ask the user to connect it, or to switch to this session first.", ct);
			}

			OpenTargetForWeb(session, url);
			return Task.FromResult(CommandResult.Success($"Opened {url} in a tab."));
		});
	}

	private static string? NamedArg(JsonElement args, string name) =>
		args.GetStringOrNull(name)?.Trim() is { Length: > 0 } value ? value : null;

	private static async Task<CommandResult> OpenDiffAsync(HostSession session, Func<Task<DiffStart>> start) {
		var open = session.AskForReview();
		var (opened, refusal) = await start().ConfigureAwait(false);
		if (opened.Outcome == ReviewOutcome.None) {
			return CommandResult.Failure(refusal?.Message ?? "Another review was asked for before this one was ready.");
		}

		open(opened.Outcome == ReviewOutcome.Opened ? ReviewPlacement.Top : null);
		return CommandResult.Success($"Opened the diff {opened.Label}.");
	}

	private static CommandResult OpenReview(HostSession session, JsonElement args) {
		var files = session.Changes.TurnChangeSummaries();
		if (files.Count == 0) {
			return CommandResult.Failure("This session has no changes to review.");
		}

		if (NamedArg(args, "path") is not { } path) {
			session.OpenReview(null);
			return CommandResult.Success("Opened the review.");
		}

		string full = Path.GetFullPath(path, session.WorkspaceRoot);
		if (files.FirstOrDefault(file => PathIdentity.Equals(file.Change.Path, full)) is not { } file) {
			return CommandResult.Failure($"'{path}' isn't in the review.");
		}

		// The embedded Claude sends scalars as strings.
		int line = args.TryGetProperty("line", out var value) && int.TryParse(value.ToString(), out int asked) ? Math.Max(1, asked) : file.Line;
		if (file.Change.CurrentExists) {
			session.OpenReviewFile(file.Change.Path, line);
		} else {
			session.OpenReview(new ReviewPlacement(new ReviewLocation(file.Change.Path, line), 0));
		}

		return CommandResult.Success($"Opened {path} in the review.");
	}

	private static CommandResult OpenCard(HostSession session, string kind, JsonElement args) =>
		session.OpenAgentCard(
			kind,
			NamedArg(args, "conversationId"),
			NamedArg(args, kind == AgentDashboards.ItemType ? "dashboardId" : "blockId"),
			SessionCommands.Flag(args, "background") ? EditorOpenIntent.Background : EditorOpenIntent.Navigation)
			? CommandResult.Success("Opened the card in a tab.")
			: CommandResult.Failure($"This session has no such card. {NameACard}");
}
