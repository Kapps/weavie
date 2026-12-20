using System.Runtime.InteropServices;
using Weavie.AcpDistribution;
using Weavie.Core;
using Weavie.Core.Agents;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Connectors;
using Weavie.Core.Credentials;
using Weavie.Core.Diagnostics;
using Weavie.Core.FileSystem;
using Weavie.Core.Inference;
using Weavie.Core.Inference.Decisions;
using Weavie.Core.Remote;
using Weavie.Core.Review;
using Weavie.Core.Scripts;
using Weavie.Core.Search;
using Weavie.Core.Sessions;
using Weavie.Core.Sources;
using Weavie.Core.Suggestions;
using Weavie.Core.Theming;
using Weavie.Core.Workflows;
using Weavie.Hosting.Agents;
using Weavie.Hosting.Agents.Claude;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Inference;
using Weavie.Scripts;

namespace Weavie.Hosting;

/// <summary>
/// The app-global Core stores a <see cref="HostCore"/> drives: settings, the command catalog + keybindings, and
/// theme overrides. Most hosts use <see cref="CreateDefault"/>; a multi-window host shares one instance across
/// windows, so they're passed in rather than owned by the core.
/// </summary>
public sealed record HostServices : IDisposable {
	/// <summary>User settings (<c>~/.weavie/settings.toml</c>) — the change hub the host reacts to.</summary>
	public required SettingsStore Settings { get; init; }
	internal DesktopUpdateCoordinator? DesktopUpdates { get; init; }

	/// <summary>The command catalog (built-in commands, including the session commands).</summary>
	public required CommandRegistry CommandRegistry { get; init; }

	/// <summary>The contextual-suggestion catalog (built-in nudges the per-workspace service evaluates).</summary>
	public required SuggestionRegistry SuggestionRegistry { get; init; }

	/// <summary>This root's stable identity (<c>~/.weavie/device.json</c>), named by the pages it serves.</summary>
	public required DeviceIdentity Device { get; init; }

	/// <summary>The user keybindings resolved over the defaults (<c>~/.weavie/keybindings.json</c>).</summary>
	public required KeybindingStore Keybindings { get; init; }

	/// <summary>Per-theme colour overrides (<c>~/.weavie/theme-overrides.json</c>).</summary>
	public required ThemeOverridesStore ThemeOverrides { get; init; }

	/// <summary>The required embedded-agent provider catalog.</summary>
	public required AgentProviderRegistry AgentProviders { get; init; }

	/// <summary>The advertised models of every consultable provider, refreshed from probes and live sessions.</summary>
	public required AgentModelCatalog AgentModels { get; init; }

	/// <summary>The user's workflow roles, shared by every window.</summary>
	public required WorkflowRoleStore WorkflowRoles { get; init; }

	/// <summary>What a conversation of a provider starts on: its saved defaults under the default role.</summary>
	public required AgentControlDefaults AgentDefaults { get; init; }

	/// <summary>Resolves embedded agents' requests to consult another configured agent.</summary>
	public required AgentConsultation AgentConsultation { get; init; }

	/// <summary>Runs connector calls through the host's one helper agent.</summary>
	public required ConnectorCalls Connectors { get; init; }

	/// <summary>The installed ACP catalog and official registry operations.</summary>
	public required IAcpAgentCatalog AcpAgents { get; init; }

	/// <summary>The shared ACP display and continuation store.</summary>
	public required AcpSessionStore AcpSessions { get; init; }

	/// <summary>The app-global typed inference service over the installed agent providers.</summary>
	public required IInferenceService Inference { get; init; }

	/// <summary>
	/// The registered remote agents (<c>~/.weavie/remote-agents.json</c>) — app-global so every window shares
	/// one registry and re-pushes it to its page on change.
	/// </summary>
	public required RemoteAgentStore RemoteAgents { get; init; }

	/// <summary>
	/// The session rail's UI state (<c>~/.weavie/rail-state.json</c>) — last-used backend, selected session, and
	/// session-panel layout; app-global so every window shares it and re-pushes it to its page on change.
	/// </summary>
	public required RailStateStore RailState { get; init; }

	/// <summary>
	/// The find-in-files panel's UI state (<c>~/.weavie/search-state.json</c>) — match options, include/exclude
	/// globs, recent search terms; app-global so every window shares it and re-pushes it to its page on change.
	/// </summary>
	public required SearchStateStore SearchState { get; init; }

	/// <summary>The session overview's app-global collapsed sections (<c>~/.weavie/review-overview-state.json</c>).</summary>
	public required ReviewOverviewStateStore ReviewOverviewState { get; init; }

	/// <summary>
	/// Lists open pull requests for the Open-PR flow. The default talks to GitHub; the headless harness swaps a
	/// <see cref="StaticPullRequestProvider"/> so a PR journey is deterministic and offline.
	/// </summary>
	public required IPullRequestProvider PullRequests { get; init; }

	/// <summary>Loads/posts a PR's review comments (same GitHub client as <see cref="PullRequests"/>, or the harness stub).</summary>
	public required IReviewCommentStore ReviewComments { get; init; }

	/// <summary>Loads a PR's overview and posts PR-level comments (same GitHub client, or the harness stub).</summary>
	public required IPullRequestDiscussion PullRequestDiscussion { get; init; }

	/// <summary>
	/// The source system (Notion, …): validates the user's pasted access token and fetches docs. The default talks
	/// to the real Notion API; the headless harness injects a deterministic stand-in for the connect/fetch journey.
	/// </summary>
	public required ISourceConnector Sources { get; init; }

	/// <summary>Every declared service's key (Notion, …): connect validates before saving, disconnect deletes.</summary>
	public required CredentialService Credentials { get; init; }

	/// <summary>Answers decisions through the provider <c>inference.decisionProvider</c> names.</summary>
	public required IDecisionService Decisions { get; init; }

	/// <summary>The process's captured console output (stdout/stderr teed into a bounded ring), backing the in-app log viewer.</summary>
	public required LogBuffer LogBuffer { get; init; }

	/// <summary>Where <see cref="CrashReporter"/> appends a terminating exception (<c>~/.weavie/logs/last-crash.log</c>).</summary>
	public required string LastCrashFile { get; init; }

	/// <summary>Where <see cref="CrashReporter"/> rotates the report once surfaced (<c>~/.weavie/logs/previous-crash.log</c>).</summary>
	public required string PreviousCrashFile { get; init; }

	/// <summary>Where this run stamps how it ended, so a run that vanishes is still explained (see <see cref="ExitJournal"/>).</summary>
	public required string ExitJournalFile { get; init; }

	/// <summary>Runs a session's armed scripts, from the session's Weavie folder.</summary>
	public required Func<string, IScriptProcess> ScriptProcess { get; init; }

	/// <summary>
	/// Builds the standard app-global store set — settings + keybindings watched live, console logging wired —
	/// that every host shares across its windows and its welcome screen, holding secrets in <paramref name="credentials"/>.
	/// </summary>
	public static HostServices CreateDefault(ICredentialStore credentials) => Create(credentials, package: null);

	internal static HostServices CreateDesktop(ICredentialStore credentials, string resourcesDirectory) =>
		CreateDesktop(credentials, ReadDesktopPackage(resourcesDirectory));

	internal static HostServices CreateDesktop(ICredentialStore credentials, DesktopPackageIdentity? package) => Create(credentials, package);

	internal static DesktopPackageIdentity? ReadDesktopPackage(string resourcesDirectory) =>
		DesktopPackageIdentity.Load(resourcesDirectory, HostCore.BuildNumber, RuntimeInformation.RuntimeIdentifier);

	internal static (SettingsStore Settings, DesktopUpdateCoordinator? DesktopUpdates) CreateProcessSettings(
		DesktopPackageIdentity? package, string? filePath, bool enableWatcher) {
		var registry = CoreSettings.CreateRegistry();
		if (package is not null) {
			DesktopUpdateSettings.Register(registry, package);
		}
		var settings = CoreSettings.CreateStore(registry, filePath, enableWatcher);
		return (settings, package is null ? null : new DesktopUpdateCoordinator(package, settings, TimeProvider.System,
			new DesktopReleaseSource(WeaviePaths.DesktopUpdateTrustDir, WeaviePaths.DesktopUpdateArchivesDir)));
	}

	private static HostServices Create(ICredentialStore credentials, DesktopPackageIdentity? package) {
		ArgumentNullException.ThrowIfNull(credentials);
		// Install the console tee first so every store's construction log below lands in the in-app log viewer too.
		var logBuffer = LogBuffer.InstallConsoleCapture(WeaviePaths.HostLogFile);
		var (settings, desktopUpdates) = CreateProcessSettings(package, filePath: null, enableWatcher: true);
		settings.Log += Log;
		var registry = CoreCommands.CreateRegistry();
		var suggestions = CoreSuggestions.CreateRegistry();
		var keybindings = new KeybindingStore(registry, filePath: null, enableWatcher: true, desktopUpdates: desktopUpdates is not null);
		keybindings.Log += Log;
		var themeOverrides = new ThemeOverridesStore(new LocalFileSystem(), path: null);
		themeOverrides.Log += Log;
		var claudeSessions = new ClaudeSessionStore(new LocalFileSystem(), WeaviePaths.ClaudeSessionsFile);
		claudeSessions.Log += Log;
		var acpAgents = AcpDistributionService.CreateDefault();
		var acpSessions = new AcpSessionStore(WeaviePaths.AcpSessionsFile);
		var workflowRoles = new WorkflowRoleStore(new LocalFileSystem(), WeaviePaths.WorkflowRolesFile);
		var agentDefaults = new AgentControlDefaults(new AcpControlStore(new LocalFileSystem(), WeaviePaths.AcpControlsFile), workflowRoles);
		var agentProviders = AgentProviderComposition.Create(settings, claudeSessions, acpAgents, acpSessions, agentDefaults);
		var agentModels = new AgentModelCatalog(agentProviders);
		agentModels.Start();
		var remoteAgents = new RemoteAgentStore(new LocalFileSystem(), path: null);
		remoteAgents.Log += Log;
		var railState = new RailStateStore(new LocalFileSystem(), path: null);
		railState.Log += Log;
		var searchState = new SearchStateStore(new LocalFileSystem(), path: null);
		searchState.Log += Log;
		var reviewOverviewState = new ReviewOverviewStateStore(new LocalFileSystem(), path: null);
		reviewOverviewState.Log += Log;
		var github = new GitHubReviewProvider(http: null, new GitHubTokenSource());
		var inference = InferenceComposition.CreateDefault(settings, agentProviders);
		var connected = ConnectedServicesComposition.Create(new HttpClient(), credentials, settings, inference);
		var services = new HostServices {
			Settings = settings,
			DesktopUpdates = desktopUpdates,
			Device = DeviceIdentity.LoadOrCreate(WeaviePaths.DeviceFile),
			CommandRegistry = registry,
			SuggestionRegistry = suggestions,
			Keybindings = keybindings,
			ThemeOverrides = themeOverrides,
			AgentProviders = agentProviders,
			AgentModels = agentModels,
			WorkflowRoles = workflowRoles,
			AgentDefaults = agentDefaults,
			AgentConsultation = new AgentConsultation(agentProviders, agentModels),
			Connectors = new ConnectorCalls(settings, agentProviders, TimeProvider.System),
			AcpAgents = acpAgents,
			AcpSessions = acpSessions,
			Inference = inference,
			RemoteAgents = remoteAgents,
			RailState = railState,
			SearchState = searchState,
			ReviewOverviewState = reviewOverviewState,
			PullRequests = github,
			ReviewComments = github,
			PullRequestDiscussion = github,
			Sources = connected.Sources,
			Credentials = connected.Credentials,
			Decisions = connected.Decisions,
			LogBuffer = logBuffer,
			LastCrashFile = WeaviePaths.LastCrashFile,
			PreviousCrashFile = WeaviePaths.PreviousCrashFile,
			ExitJournalFile = WeaviePaths.ExitJournalFile,
			ScriptProcess = folder => new ShellScriptProcess(folder, AppContext.BaseDirectory),
		};
		desktopUpdates?.Start();
		return services;
	}

	/// <summary>Stops the connector helper, model probes and the settings/keybinding watchers; called once the hosts are torn down.</summary>
	public void Dispose() {
		DesktopUpdates?.Dispose();
		Connectors.DisposeAsync().AsTask().GetAwaiter().GetResult();
		AgentModels.Dispose();
		Keybindings.Dispose();
		Settings.Dispose();
	}

	private static void Log(string line) {
		Console.WriteLine(line);
		Console.Out.Flush();
	}
}
