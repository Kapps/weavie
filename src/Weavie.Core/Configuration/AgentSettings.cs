using Weavie.Core.Agents;
using Weavie.Core.Json;

namespace Weavie.Core.Configuration;

/// <summary>Agent settings surfaced live to the web.</summary>
public static class AgentSettings {
	/// <summary>The provider id new sessions default to; the New Session prompt both reads and updates it.</summary>
	public const string DefaultProvider = "agent.defaultProvider";

	/// <summary>Setting key for the role new sessions start on.</summary>
	public const string DefaultRole = "agent.defaultRole";

	/// <summary>How long (ms) to batch a structured pane's live messages into one bridge frame; 0 sends each inline.</summary>
	public const string PaneCoalesceMs = "agent.paneCoalesceMs";

	/// <summary>Automatically allows ACP tool permissions, excluding mode changes such as plan approval.</summary>
	public const string AllowAllPermissions = "agent.allowAllPermissions";

	/// <summary>Opens an agent's plan in the editor as soon as it asks for review.</summary>
	public const string PlanReviewAutoOpen = "agent.planReview.autoOpen";

	/// <summary>Loads the https images an agent's reply shows, fetched from the machine the agent runs on.</summary>
	public const string RemoteImages = "agent.remoteImages";

	/// <summary>Asks the agent, in each prompt, to pin what it finds.</summary>
	public const string PinFindings = "agent.pinFindings";

	/// <summary>Has agents give each finding in plain spoken sentences, which the user can play one word at a time.</summary>
	public const string PlainLanguageFindings = "agent.findings.plainLanguage";

	/// <summary>Tells the agent, in each prompt, that its reader has ADHD and needs brief, plain writing.</summary>
	public const string AdhdReader = "agent.adhdReader";

	/// <summary>How far down the agent pane a reply read from its start rests, as a fraction of the pane's height.</summary>
	public const string ReplyStartOffset = "agent.replyStartOffset";

	/// <summary>Tells the agent, in each prompt, that the user prefers diagrams and tables to paragraphs.</summary>
	public const string PreferVisuals = "agent.preferVisuals";

	/// <summary>Whether thought text is shown inline or in a separate collapsed disclosure.</summary>
	public const string ThoughtDisplay = "agent.thoughtDisplay";

	/// <summary>The initial view of an agent table on this device.</summary>
	public const string TableView = "agent.tableView";

	/// <summary>How many lines of a finding point's text show under its head before the row is opened.</summary>
	public const string FindingPreviewLines = "agent.findings.previewLines";

	/// <summary>Whether opening a finding point collapses the other points in that finding.</summary>
	public const string FindingCollapseOtherPoints = "agent.findings.collapseOtherPoints";

	/// <summary>How fast Play shows a card one word at a time, in words a minute.</summary>
	public const string PlaybackWordsPerMinute = "agent.playback.wordsPerMinute";

	/// <summary>Whether earlier agent updates are folded behind a disclosure.</summary>
	public const string ProgressDisplay = "agent.progressDisplay";

	/// <summary>Whether a workflow run's finished stages fold into one row each on the run's rail.</summary>
	public const string FoldWorkflowStages = "agent.foldWorkflowStages";

	/// <summary>Asks the agent to publish a walkthrough of the code it is about to change, before editing it.</summary>
	public const string WalkthroughBeforeEditing = "agent.walkthrough.beforeEditing";

	/// <summary>The keys the host subscribes to, to re-push the agent defaults on change.</summary>
	public static readonly IReadOnlyList<string> Keys = [DefaultProvider, CoreSettings.ClaudePath];

	/// <summary>The keys of the agent display device group.</summary>
	public static readonly IReadOnlyList<string> DisplayKeys = [
		ReplyStartOffset, ThoughtDisplay, ProgressDisplay, FoldWorkflowStages, TableView, FindingPreviewLines, FindingCollapseOtherPoints,
		PlaybackWordsPerMinute,
	];

	/// <summary>Builds the resolved agent defaults for the web (the bootstrap global or the change push).</summary>
	public static string BuildJson(SettingsStore store, IReadOnlyList<AgentProviderInfo> providers) {
		ArgumentNullException.ThrowIfNull(store);
		ArgumentNullException.ThrowIfNull(providers);
		return JsonWrite.Object(writer => {
			writer.WriteString("defaultProvider", store.RequireString(DefaultProvider));
			writer.WriteStartArray("providers");
			foreach (var provider in providers) {
				writer.WriteStartObject();
				writer.WriteString("id", provider.Id);
				writer.WriteString("name", provider.Name);
				writer.WriteBoolean("available", provider.Available);
				writer.WriteString("unavailableReason", provider.UnavailableReason);
				writer.WriteString("warning", provider.Warning);
				writer.WriteString(
					"surface",
					provider.Capabilities.HasFlag(AgentProviderCapabilities.StructuredPane)
						? "structured"
						: "terminal");
				writer.WriteEndObject();
			}
			writer.WriteEndArray();
		});
	}

	/// <summary>Builds the resolved agent display device group for the web.</summary>
	public static string BuildDisplayJson(SettingsStore store) {
		ArgumentNullException.ThrowIfNull(store);
		return JsonWrite.Object(writer => {
			writer.WriteNumber("replyStartOffset", store.RequireNumber(ReplyStartOffset));
			writer.WriteString("thoughtDisplay", store.RequireString(ThoughtDisplay));
			writer.WriteString("progressDisplay", store.RequireString(ProgressDisplay));
			writer.WriteBoolean("foldWorkflowStages", store.RequireBool(FoldWorkflowStages));
			writer.WriteString("tableView", store.RequireString(TableView));
			writer.WriteNumber("findingPreviewLines", store.RequireInt(FindingPreviewLines));
			writer.WriteBoolean("findingCollapseOtherPoints", store.RequireBool(FindingCollapseOtherPoints));
			writer.WriteNumber("playbackWordsPerMinute", store.RequireInt(PlaybackWordsPerMinute));
		});
	}
}
