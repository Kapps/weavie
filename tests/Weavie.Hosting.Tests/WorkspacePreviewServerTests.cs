using System.Net;
using System.Text.Json;
using Weavie.Core.Sessions;
using Weavie.Hosting.Messaging;
using Weavie.Hosting.Web;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class WorkspacePreviewServerTests {
	private static readonly HttpClient Http = new();

	private static SessionMessageBus PreviewBus() => new(new SessionAddress("preview", "one"), _ => { }, (_, _) => { }, _ => { });

	[Fact]
	public async Task LinkedWorkspaceRootServesRegularAssetsButNotLinkedEntries() {
		using var temp = new TempDirectory();
		await using var bus = PreviewBus();
		var routes = new WorkspaceFileRoutes();
		string workspace = temp.Combine("linked");
		Directory.CreateSymbolicLink(workspace, temp.CreateDirectory("workspace"));
		temp.WriteFile("workspace/style.css", "p{}");
		File.CreateSymbolicLink(temp.Combine("workspace", "linked.css"), temp.WriteFile("outside.css", "private"));
		routes.Register("one", workspace, () => null);
		var (grant, _) = routes.GrantPreview("one", bus.Peer(WebPeer.Native), Path.Combine(workspace, "page.html"));
		using var asset = new StreamReader(Assert.IsType<MediaResource>(routes.OpenPreviewAsset(grant, "style.css")).Stream);
		Assert.Equal("p{}", await asset.ReadToEndAsync());
		Assert.Null(routes.OpenPreviewAsset(grant, "linked.css"));
	}

	[Fact]
	public async Task DocumentGrantsRejectHiddenRootsRawTraversalAndAReplacedParent() {
		using var temp = new TempDirectory();
		await using var bus = PreviewBus();
		var peer = bus.Peer(WebPeer.Native);
		var routes = new WorkspaceFileRoutes();
		string documents = temp.CreateDirectory("managed", ".hidden");
		routes.Register("one", temp.CreateDirectory("workspace"), () => documents);
		Assert.Throws<InvalidOperationException>(() => routes.GrantPreview("one", peer, Path.Combine(documents, "page.html")));

		documents = temp.CreateDirectory("managed", "run");
		temp.WriteFile("managed/other/style.css", "private");
		var (grant, _) = routes.GrantPreview("one", peer, Path.Combine(documents, "page.html"));
		// Pass raw segments directly. An HTTP client would normalize away the grant before sending the request.
		Assert.Null(routes.OpenPreviewAsset(grant, "../other/style.css"));

		Directory.Move(temp.Combine("managed"), temp.Combine("original"));
		temp.WriteFile("replacement/run/style.css", "redirected");
		Directory.CreateSymbolicLink(temp.Combine("managed"), temp.Combine("replacement"));
		Assert.Throws<InvalidOperationException>(() => routes.GrantPreview("one", peer, Path.Combine(documents, "page.html")));
		Assert.Null(routes.OpenPreviewAsset(grant, "style.css"));
	}

	[Fact]
	public async Task WorktreePreviewUsesEditorTextWithoutServingHiddenOrLinkedHtmlAsAssets() {
		await using var host = await TestHost.StartAsync();
		string hidden = Path.Combine(host.RepoRoot, ".draft.html");
		await File.WriteAllTextAsync(hidden, "private");
		string linked = Path.Combine(host.RepoRoot, "linked.html");
		File.CreateSymbolicLink(linked, hidden);
		foreach (string path in new[] { hidden, linked }) {
			var (_, url) = await GrantAsync(host, host.WorkspaceSession, path);
			await AssertMissingAsync(url + Path.GetFileName(path));
		}
		if (!OperatingSystem.IsWindows()) {
			await GrantAsync(host, host.WorkspaceSession, Path.Combine(host.RepoRoot, "draft:1?.html"));
		}
	}

	[Fact]
	public async Task ServesWorkspaceAssetsToAGrantWithoutCredentials() {
		await using var host = await TestHost.StartAsync();
		Directory.CreateDirectory(Path.Combine(host.RepoRoot, "mock"));
		Directory.CreateDirectory(Path.Combine(host.RepoRoot, "shared"));
		await File.WriteAllTextAsync(Path.Combine(host.RepoRoot, "mock", "style.css"), "p{color:red}");
		await File.WriteAllTextAsync(Path.Combine(host.RepoRoot, "shared", "app.js"), "export {}");
		var (grant, baseUrl) = await GrantAsync(host, host.WorkspaceSession, Path.Combine(host.RepoRoot, "mock", "page.html"));
		Assert.EndsWith($"/weavie-preview/{grant}/mock/", baseUrl, StringComparison.Ordinal);

		using var css = await Http.GetAsync(new Uri(new Uri(baseUrl), "style.css"));
		Assert.Equal(HttpStatusCode.OK, css.StatusCode);
		Assert.Equal("p{color:red}", await css.Content.ReadAsStringAsync());
		Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
		Assert.Equal("sandbox allow-scripts", css.Headers.GetValues("Content-Security-Policy").Single());
		Assert.Equal("*", css.Headers.GetValues("Access-Control-Allow-Origin").Single());
		Assert.Equal("nosniff", css.Headers.GetValues("X-Content-Type-Options").Single());

		using var sibling = await Http.GetAsync(new Uri(new Uri(baseUrl), "../shared/app.js"));
		Assert.Equal(HttpStatusCode.OK, sibling.StatusCode);

		host.SessionEvent(host.WorkspaceSession, "files", "previewRelease", new { grant });
		await AssertMissingAsync(baseUrl + "style.css");
	}

	[Fact]
	public async Task GrantsStayWithOneRootAndOneSessionWhenTheParentChangesRuns() {
		await using var host = await HostCoreWorkflowTests.StartAsync(new HostCoreWorkflowTests.DecisionStub("yes", 0.9));
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "parent",
			Base = "main",
			AgentProviderId = "structured",
		})).Ok);
		var parent = host.SelectedSession;
		var run = parent.Workflow.Start("flow", HostCoreWorkflowTests.Json("{}"));
		string documents = run.DocumentsDirectory;
		string page = Path.Combine(documents, "page.html");
		await File.WriteAllTextAsync(page, "<h1>Mockup</h1>");
		await File.WriteAllTextAsync(Path.Combine(documents, "style.css"), "shared");
		await File.WriteAllTextAsync(Path.Combine(parent.WorkspaceRoot, "style.css"), "worktree");
		await File.WriteAllTextAsync(Path.Combine(parent.WorkspaceRoot, "local.css"), "local only");
		Assert.True((await host.CreateSessionAsync("child")).Ok);
		var child = host.SelectedSession;
		Assert.NotEqual(parent.WorkspaceRoot, child.WorkspaceRoot);

		var (grant, shared) = await GrantAsync(host, parent, page);
		Assert.EndsWith($"/weavie-preview/{grant}/", shared, StringComparison.Ordinal);
		var (_, inherited) = await GrantAsync(host, child, page);
		var (_, local) = await GrantAsync(host, parent, Path.Combine(parent.WorkspaceRoot, "page.html"));
		Assert.Equal("shared", await Http.GetStringAsync(shared + "style.css"));
		Assert.Equal("worktree", await Http.GetStringAsync(local + "style.css"));
		await AssertMissingAsync(shared + "local.css");
		await AssertMissingAsync(local + "page.html");
		await Assert.ThrowsAsync<InvalidOperationException>(() => GrantAsync(host, host.WorkspaceSession, page));
		await Assert.ThrowsAsync<InvalidOperationException>(() => GrantAsync(host, child, Path.Combine(parent.WorkspaceRoot, "page.html")));

		parent.Workflow.Cancel(run.Id);
		var next = parent.Workflow.Start("flow", HostCoreWorkflowTests.Json("{}"));
		await File.WriteAllTextAsync(Path.Combine(next.DocumentsDirectory, "style.css"), "replacement");
		await Assert.ThrowsAsync<InvalidOperationException>(() => GrantAsync(host, parent, page));
		await Assert.ThrowsAsync<InvalidOperationException>(() => GrantAsync(host, child, Path.Combine(next.DocumentsDirectory, "page.html")));
		await AssertMissingAsync(shared + "style.css");
		Assert.Equal("shared", await Http.GetStringAsync(inherited + "style.css"));
		Assert.Equal("worktree", await Http.GetStringAsync(local + "style.css"));
	}

	[Fact]
	public async Task RejectsHiddenLinkedAndEscapingWorkflowPathsAtGrantAndReadTime() {
		await using var host = await HostCoreWorkflowTests.StartAsync(new HostCoreWorkflowTests.DecisionStub("yes", 0.9));
		Assert.True((await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "mockup",
			Base = "main",
			AgentProviderId = "structured",
			Workflow = "flow",
		})).Ok);
		var session = host.SelectedSession;
		string documents = session.Workflow.Current!.DocumentsDirectory;
		string sibling = documents + "-other";
		Directory.CreateDirectory(sibling);
		Directory.CreateDirectory(Path.Combine(documents, ".hidden"));
		await File.WriteAllTextAsync(Path.Combine(sibling, "secret.html"), "outside");
		await File.WriteAllTextAsync(Path.Combine(documents, ".hidden", "page.html"), "hidden");
		await File.WriteAllTextAsync(Path.Combine(documents, ".private.html"), "hidden");
		Directory.CreateSymbolicLink(Path.Combine(documents, "linked"), sibling);
		File.CreateSymbolicLink(Path.Combine(documents, "link.html"), Path.Combine(sibling, "secret.html"));
		var (_, url) = await GrantAsync(host, session, Path.Combine(documents, "page.html"));
		string traversal = Path.Combine(documents, "..", Path.GetFileName(sibling), "secret.html");
		await Assert.ThrowsAsync<InvalidOperationException>(() => GrantAsync(host, session, traversal));
		foreach (string path in new[] { ".hidden/page.html", ".private.html", "linked/secret.html", "link.html" }) {
			await Assert.ThrowsAsync<InvalidOperationException>(() => GrantAsync(host, session, Path.Combine(documents, path)));
			await AssertMissingAsync(url + path);
		}

		Directory.Move(documents, documents + "-saved");
		Directory.CreateSymbolicLink(documents, sibling);
		await Assert.ThrowsAsync<InvalidOperationException>(() => GrantAsync(host, session, Path.Combine(documents, "secret.html")));
		await AssertMissingAsync(url + "secret.html");
	}

	[Fact]
	public async Task RefusesHiddenSymlinkedAndOutsidePaths() {
		await using var host = await TestHost.StartAsync();
		string outside = Path.Combine(Path.GetDirectoryName(host.RepoRoot)!, $"outside-{Guid.NewGuid():N}");
		Directory.CreateDirectory(outside);
		await File.WriteAllTextAsync(Path.Combine(outside, "secret.txt"), "secret");
		await File.WriteAllTextAsync(Path.Combine(host.RepoRoot, ".env"), "TOKEN=1");
		Directory.CreateSymbolicLink(Path.Combine(host.RepoRoot, "linked"), outside);
		var (_, baseUrl) = await GrantAsync(host, host.WorkspaceSession, Path.Combine(host.RepoRoot, "page.html"));

		foreach (string path in new[] { ".env", ".git/config", "linked/secret.txt", "missing.css" }) {
			await AssertMissingAsync(baseUrl + path);
		}

		using var unauthorizedMedia = await Http.GetAsync($"{host.Core.WorkspaceOrigin}/weavie-media/x.png");
		Assert.Equal(HttpStatusCode.Unauthorized, unauthorizedMedia.StatusCode);
		var outsideGrant = await Assert.ThrowsAsync<InvalidOperationException>(
			() => GrantAsync(host, host.WorkspaceSession, Path.Combine(outside, "page.html")));
		Assert.Contains("outside this session's workspace", outsideGrant.Message, StringComparison.Ordinal);
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => GrantAsync(host, host.WorkspaceSession, Path.Combine(host.RepoRoot, ".github", "page.html")));
	}

	[Fact]
	public async Task RevokesAPagesGrantsWhenItDisconnects() {
		await using var host = await TestHost.StartAsync();
		await File.WriteAllTextAsync(Path.Combine(host.RepoRoot, "style.css"), "p{}");
		var (_, baseUrl) = await GrantAsync(host, host.WorkspaceSession, Path.Combine(host.RepoRoot, "page.html"));
		using var granted = await Http.GetAsync(baseUrl + "style.css");
		Assert.Equal(HttpStatusCode.OK, granted.StatusCode);

		host.Bridge.Disconnect(new WebPeer(TestHost.TestPageId));
		host.DrainMessages();
		await AssertMissingAsync(baseUrl + "style.css");
	}

	[Fact]
	public async Task RevokesASessionsGrantsWhenItUnloads() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("preview-route")).Ok);
		var session = host.SelectedSession;
		await File.WriteAllTextAsync(Path.Combine(session.WorkspaceRoot, "pixel.png"), "png");
		var (_, baseUrl) = await GrantAsync(host, session, Path.Combine(session.WorkspaceRoot, "page.html"));

		using var loaded = await Http.GetAsync(baseUrl + "pixel.png");
		Assert.Equal(HttpStatusCode.OK, loaded.StatusCode);
		Assert.True((await host.UnloadSessionAsync("preview-route")).Ok);
		await AssertMissingAsync(baseUrl + "pixel.png");
	}

	private static async Task<(string Grant, string Base)> GrantAsync(TestHost host, HostSession session, string path) {
		var granted = await host.SessionRequestAsync<JsonElement>(session, "files", "previewGrant", new { path });
		return (granted.GetProperty("grant").GetString()!, $"{host.Core.WorkspaceOrigin}/" + granted.GetProperty("base").GetString());
	}

	private static async Task AssertMissingAsync(string url) {
		using var response = await Http.GetAsync(url);
		Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{url} answered {response.StatusCode}");
	}
}
