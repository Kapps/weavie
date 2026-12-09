using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;
using Weavie.Core.Connectors;
using Weavie.Core.Sessions;
using Xunit;
using static Weavie.Hosting.Tests.HostCoreWorkflowTests;

namespace Weavie.Hosting.Tests;

// The host's one connector helper serves every session: unloading a session cancels only its own calls, and a live
// helper never holds an update.
[Collection(TestCollections.HostIntegration)]
public sealed class HostCoreConnectorTests {
	private const string Call = """{"name":"callConnector","arguments":{"tool":"mcp__fake__echo","arguments":{},"timeLimitSeconds":60}}""";

	[Fact]
	public async Task UnloadingASessionCancelsOnlyItsOwnConnectorCalls() {
		using var dir = new TempDirectory("weavie-connector-host");
		await using var host = await TestHost.StartAsync();
		string state = Connector(host, dir);
		var first = await StartAsync(host, "first");
		var second = await StartAsync(host, "second");
		using var warm = await PostAsync(first, Call, CancellationToken.None);
		File.WriteAllText(state, """{"mode":"hang"}""");
		using var stop = new CancellationTokenSource();
		var firstCall = PostAsync(first, Call, CancellationToken.None);
		await Eventually(() => Log(state).Contains("prompt s2 model=default effort=medium mode=default"));
		var secondCall = PostAsync(second, Call, stop.Token);
		await Eventually(() => Log(state).Contains("prompt s3 model=default effort=medium mode=default"));

		Assert.True((await host.InvokeCommandAsync(first.SlotId, SessionCommands.UnloadSession, new { id = first.SlotId }, CancellationToken.None)).Ok);

		await Eventually(() => Log(state).Contains("close s2"));
		string[] log = Log(state);
		Assert.InRange(Array.IndexOf(log, "cancel s2"), 0, Array.IndexOf(log, "close s2") - 1);
		Assert.DoesNotContain("cancel s3", log);
		Assert.False(secondCall.IsCompleted);
		await stop.CancelAsync();
		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => secondCall);
		using var unloaded = await firstCall;
		Assert.DoesNotContain("echo", await unloaded.Content.ReadAsStringAsync(), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ALiveHelperHoldsNoUpdate() {
		using var dir = new TempDirectory("weavie-connector-host");
		await using var host = await TestHost.StartAsync();
		Connector(host, dir);
		Assert.IsType<ConnectorCallSuccess>(await host.Connectors.CallAsync(
			new ConnectorCallRequest("mcp__fake__echo", JsonSerializer.SerializeToElement(new { }), TimeSpan.FromSeconds(60)), CancellationToken.None));

		bool exited = false;
		host.Core.BeginDrain(() => exited = true, manual: false);

		Assert.True(exited);
	}

	[Fact]
	public async Task AForkAfterAStalledOne_Succeeds() {
		using var dir = new TempDirectory("weavie-connector-host");
		await using var host = await TestHost.StartAsync();
		string state = Connector(host, dir);
		Assert.IsType<ConnectorCallSuccess>(await Echo(host, TimeSpan.FromSeconds(60)));
		File.WriteAllText(state, """{"mode":"ok","hangFork":true}""");
		Assert.IsType<ConnectorCallFailure>(await Echo(host, TimeSpan.FromSeconds(2)));
		File.WriteAllText(state, """{"mode":"ok"}""");

		Assert.IsType<ConnectorCallSuccess>(await Echo(host, TimeSpan.FromSeconds(60)));
		Assert.IsType<ConnectorCallSuccess>(await Echo(host, TimeSpan.FromSeconds(60)));
	}

	private static Task<ConnectorCallOutcome> Echo(TestHost host, TimeSpan limit) => host.Connectors.CallAsync(
		new ConnectorCallRequest("mcp__fake__echo", JsonSerializer.SerializeToElement(new { }), limit), CancellationToken.None);

	private static string Connector(TestHost host, TempDirectory dir) {
		string state = Path.Combine(dir.Path, "state.json");
		File.WriteAllText(state, """{"mode":"ok"}""");
		host.RegisterConnectorFake("fake-connector", state);
		host.Settings.Set(InferenceSettings.DefaultProvider, JsonSerializer.SerializeToElement("fake-connector"));
		return state;
	}

	private static string[] Log(string state) {
		string path = Path.Combine(Path.GetDirectoryName(state)!, "connector.log");
		return File.Exists(path) ? File.ReadAllLines(path) : [];
	}

	private static async Task<HostSession> StartAsync(TestHost host, string branch) {
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest { Branch = branch, Base = "main", AgentProviderId = "structured" })).Ok);
		var session = host.Session(branch);
		await Eventually(() => session.Status.Status == SessionStatus.Idle);
		return session;
	}

	private static async Task<HttpResponseMessage> PostAsync(HostSession session, string call, CancellationToken ct) {
		using var client = new HttpClient();
		using var request = new HttpRequestMessage(HttpMethod.Post, session.Registry.StreamableHttpUrl) {
			Content = new StringContent($$"""{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{{call}}}""", Encoding.UTF8, "application/json"),
		};
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Registry.Credential.Token);
		var response = await client.SendAsync(request, ct);
		await response.Content.LoadIntoBufferAsync(ct);
		return response;
	}
}
