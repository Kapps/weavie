using System.Text.Json;
using Weavie.Core.Agents;
using Weavie.Core.Configuration;
using Weavie.Core.Connectors;
using Weavie.Core.Inference;
using Weavie.Core.Sessions;
using Weavie.Core.Tests.Inference;
using Weavie.TestSupport;
using Xunit;

namespace Weavie.Core.Tests.Connectors;

public sealed class ConnectorCallsTests : IDisposable {
	private readonly TempDirectory _dir = new("weavie-connector-calls-tests");
	private readonly SettingsStore _settings;
	private readonly AgentProviderRegistry _providers = new();
	private readonly HelperProvider _helpers = new();
	private readonly ManualTimeProvider _time = new();
	private readonly ConnectorCalls _calls;

	public ConnectorCallsTests() {
		_settings = CoreSettings.CreateStore(_dir.Combine("settings.toml"), enableWatcher: false);
		_providers.Register(_helpers);
		_providers.Register(new InferenceServiceTests.FakeProvider("claude", new InferenceProviderSuccess { ModelId = "m", OutputJson = "{}" }));
		Set(InferenceSettings.DefaultProvider, "helper");
		_calls = new ConnectorCalls(_settings, _providers, _time);
	}

	public void Dispose() {
		_calls.DisposeAsync().AsTask().GetAwaiter().GetResult();
		_settings.Dispose();
		_dir.Dispose();
	}

	[Fact]
	public async Task TheTerminalProviderCannotServeACall() {
		Set(InferenceSettings.DefaultProvider, "claude");

		var failure = Assert.IsType<ConnectorCallFailure>(await Call());

		Assert.Equal("inference.defaultProvider is 'claude', the terminal agent, which cannot fork. Set it to an ACP agent.", failure.Detail);
		Assert.Equal("claude", failure.Provider);
		Assert.Empty(_helpers.Opened);
	}

	[Fact]
	public async Task CallsShareOneHelperStampedWithTheProvider() {
		var first = await Call();
		await Call();

		Assert.Equal("helper", first.Provider);
		var helper = Assert.Single(_helpers.Opened);
		Assert.Equal(2, helper.Calls);
		Assert.Equal(WeaviePaths.ConnectorHelperFolder("helper"), helper.Folder);
		Assert.Same(_time, helper.Time);
	}

	[Fact]
	public async Task ASettingsChangeRetiresTheHelperOnceItsLastCallReturns() {
		var held = new TaskCompletionSource<ConnectorCallOutcome>();
		_helpers.Next = held.Task;
		var running = Call();
		Set(InferenceSettings.Model, "haiku");

		await Call();

		Assert.Equal(["", "haiku"], _helpers.Opened.Select(helper => helper.Profile.Model));
		Assert.False(_helpers.Opened[0].Disposed);
		held.SetResult(Success());
		await running;
		Assert.True(_helpers.Opened[0].Disposed);
		Assert.False(_helpers.Opened[1].Disposed);
	}

	[Fact]
	public async Task AHelperIdlePastItsCacheLifetimeIsRetiredAndTheNextCallBuildsAnother() {
		await Call();
		_time.Advance(TimeSpan.FromMinutes(59));
		Assert.False(_helpers.Opened[0].Disposed);

		_time.Advance(TimeSpan.FromMinutes(2));

		await Wait.UntilAsync(() => _helpers.Opened[0].Disposed);
		await Call();
		Assert.Equal(2, _helpers.Opened.Count);
	}

	[Fact]
	public async Task AFailedHelperIsDroppedAndTheNextCallRebuildsIt() {
		await Call();
		_helpers.Opened[0].Failed = true;

		await Call();

		Assert.True(_helpers.Opened[0].Disposed);
		Assert.Equal(2, _helpers.Opened.Count);
	}

	[Fact]
	public async Task AHelperThatHadNotStartedWhenItsLastCallGaveUpIsRetired() {
		_helpers.Unstarted = true;

		var failure = Assert.IsType<ConnectorCallFailure>(await Call());

		Assert.Equal("The connector call passed its 5 s limit.", failure.Detail);
		Assert.True(_helpers.Opened[0].Disposed);
		await Call();
		Assert.Equal(2, _helpers.Opened.Count);
	}

	private Task<ConnectorCallOutcome> Call() =>
		_calls.CallAsync(new ConnectorCallRequest("mcp__x__y", JsonSerializer.SerializeToElement(new { }), TimeSpan.FromSeconds(5)), CancellationToken.None);

	private void Set(string key, string value) => _settings.Set(key, JsonSerializer.SerializeToElement(value));

	private static ConnectorCallSuccess Success() => new() { Result = "ok", OtherContent = 0, Usage = null, Cold = false };

	private sealed class HelperProvider : IAgentInferenceProvider, IConnectorHelperProvider {
		public List<Helper> Opened { get; } = [];

		public Task<ConnectorCallOutcome>? Next { get; set; }

		// The next helper opened is still starting when its call gives up at the deadline.
		public bool Unstarted { get; set; }

		public AgentProviderInfo Info { get; } = new() {
			Id = "helper",
			Name = "Helper",
			Capabilities = AgentProviderCapabilities.StructuredPane,
			Available = true,
		};

		public InferenceProviderInfo InferenceInfo { get; } = new() { Categories = [], UtilityModel = "", UtilityEffort = "" };

		public IConnectorHelper OpenConnectorHelper(InferenceProviderProfile profile, string folder, TimeProvider time) {
			var helper = new Helper(this, profile, folder, time);
			if (Unstarted) {
				helper.CacheLifetime = null;
				Next = Task.FromResult<ConnectorCallOutcome>(new ConnectorCallFailure { Detail = "The connector call passed its 5 s limit.", Usage = null, Cold = true });
				Unstarted = false;
			}
			Opened.Add(helper);
			return helper;
		}

		public Task<InferenceProviderResult> QueryInferenceAsync(InferenceProviderRequest request, CancellationToken ct) => throw new NotSupportedException();

		public Task<InferenceControls> ProbeInferenceControlsAsync(string model, CancellationToken ct) => throw new NotSupportedException();

		public string? ConversationId(string workspace) => null;

		public void SetConversation(string workspace, string? conversationId) { }

		public IReadOnlyList<AgentTranscriptEntry> ReadTranscript(string workspace) => throw new NotSupportedException();

		public IAgentSession CreateSession(AgentSessionContext context) => throw new NotSupportedException();
	}

	private sealed class Helper(HelperProvider owner, InferenceProviderProfile profile, string folder, TimeProvider time) : IConnectorHelper {
		public InferenceProviderProfile Profile => profile;

		public string Folder => folder;

		public TimeProvider Time => time;

		public int Calls { get; private set; }

		public bool Disposed { get; private set; }

		public bool Failed { get; set; }

		public TimeSpan? CacheLifetime { get; set; } = TimeSpan.FromHours(1);

		public Task<ConnectorCallOutcome> CallAsync(ConnectorCallRequest request, CancellationToken ct) {
			Calls++;
			var next = owner.Next ?? Task.FromResult<ConnectorCallOutcome>(Success());
			owner.Next = null;
			return next;
		}

		public Task<IReadOnlyList<ConnectorServer>> ListAsync(TimeSpan timeLimit, CancellationToken ct) => Task.FromResult<IReadOnlyList<ConnectorServer>>([]);

		public ValueTask DisposeAsync() {
			Disposed = true;
			return ValueTask.CompletedTask;
		}
	}
}
