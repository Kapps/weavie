using System.Text.Json;
using Weavie.Core;
using Weavie.Core.Commands;
using Weavie.Core.FileSystem;
using Weavie.Core.Sessions;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Messaging;
using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>
/// Session lifecycle commands default to their owning session, never a focused session on some page. Explicit
/// ids still target another known slot. Runs against a real <see cref="HostCore"/> over a temp git repo.
/// </summary>
[Collection(TestCollections.HostIntegration)]
public sealed class HostCoreSessionDeleteTests {
	private static IReadOnlyList<string?> SessionIds(TestHost host) =>
		[.. host.SessionCatalog.Select(s => s.GetProperty("id").GetString())];

	private static string[] NotificationMessages(TestHost host) => [.. host.Bridge
		.PostedEvents("notifications", "show")
		.Select(notification => notification.GetProperty("message").GetString()!)];

	private static MessageEnvelope? PostedEnvelope(TestHost host, Func<MessageEnvelope, bool> match) =>
		host.Bridge.Posted
			.Select(json => MessageEnvelope.TryParse(json, out var envelope) ? envelope : null)
			.LastOrDefault(envelope => envelope is not null && match(envelope));

	[Fact]
	public async Task Delete_WithoutId_TargetsTheOwningSession() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		Assert.Contains("feature", host.SessionLabels);
		host.Bridge.Clear();

		var result = await host.InvokeCommandAsync(
			"feature",
			SessionCommands.DeleteSession,
			new { reason = "done" },
			CancellationToken.None);

		Assert.True(result.Ok, result.Error);
		Assert.Null(result.Message);
		Assert.DoesNotContain("feature", host.SessionLabels);
		Assert.Equal(
			new[] { "Session 'feature' was deleted. Its branch was kept." },
			NotificationMessages(host));
	}

	[Fact]
	public async Task SelectedSessionRepliesBeforeDeletingItsOwnMessageBus() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.Bridge.Clear();

		var result = await host.InvokeClientCommandAsync(
			SessionCommands.DeleteSession,
			new { reason = "done" });

		Assert.True(result.Ok, result.Error);
		Assert.Null(result.Message);
		host.SelectWorkspaceSession();
		await Wait.ForAsync<bool>(() => host.SessionLabels.Contains("feature") ? null : true);
		Assert.Equal(
			new[] { "Session 'feature' was deleted. Its branch was kept." },
			NotificationMessages(host));
		var posted = host.Bridge.Posted
			.Select(json => MessageEnvelope.TryParse(json, out var envelope) ? envelope : null)
			.ToArray();
		int responseIndex = Array.FindIndex(
			posted,
			envelope => envelope is { Kind: MessageKind.Response, Feature: "commands", Name: "invoke" });
		int toastIndex = Array.FindIndex(
			posted,
			envelope => envelope is { Kind: MessageKind.Event, Feature: "notifications", Name: "show" });
		Assert.True(responseIndex >= 0);
		Assert.True(toastIndex > responseIndex);
	}

	[Fact]
	public async Task DeleteWaitingForEditorFlushDoesNotBlockAnotherSessionCommand() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		var source = host.WorkspaceSession;
		var originalResponder = host.Bridge.RequestResponder;
		MessageEnvelope? flush = null;
		host.Bridge.RequestResponder = request =>
			request is { Feature: "editor", Name: "flush" }
				? null
				: originalResponder?.Invoke(request);

		try {
			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.SessionRequest(
					source.Address,
					"slow-delete",
					"commands",
					"invoke",
					JsonSerializer.SerializeToElement(new {
						id = SessionCommands.DeleteSession,
						args = new { id = host.SlotId("feature"), reason = "done" },
					})).ToJson());
			flush = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Request, Feature: "editor", Name: "flush" }));

			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.SessionRequest(
					source.Address,
					"view-logs",
					"commands",
					"invoke",
					JsonSerializer.SerializeToElement(new {
						id = CoreCommands.ViewLogs,
						args = new { },
					})).ToJson());

			var response = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Response, RequestId: "view-logs" }));
			Assert.Null(response.Error);
			Assert.True(response.Payload.GetProperty("ok").GetBoolean());
			Assert.Null(PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Response, RequestId: "slow-delete" }));
		} finally {
			host.Bridge.RequestResponder = originalResponder;
			if (flush is not null) {
				host.Bridge.Receive(
					new WebPeer(TestHost.TestPageId),
					MessageEnvelope.Response(
						flush.Scope,
						flush.Session,
						flush.RequestId!,
						flush.Feature,
						flush.Name,
						JsonSerializer.SerializeToElement<object?>(null),
						"test released the flush").ToJson());
			}
		}

		var deleteResponse = await Wait.ForReferenceAsync(() => PostedEnvelope(
			host,
			envelope => envelope is { Kind: MessageKind.Response, RequestId: "slow-delete" }));
		Assert.False(deleteResponse.Payload.GetProperty("ok").GetBoolean());
	}

	[Fact]
	public async Task HostSessionCommandRoutingContinuesWhileDeleteWaitsForEditorFlush() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		var originalResponder = host.Bridge.RequestResponder;
		MessageEnvelope? flush = null;
		host.Bridge.RequestResponder = request =>
			request is { Feature: "editor", Name: "flush" }
				? null
				: originalResponder?.Invoke(request);

		try {
			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.Request(
					MessageScope.Host,
					null,
					"slow-host-delete",
					"sessions",
					"invoke",
					JsonSerializer.SerializeToElement(new {
						id = SessionCommands.DeleteSession,
						args = new { id = host.SlotId("feature"), reason = "done" },
					})).ToJson());
			flush = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Request, Feature: "editor", Name: "flush" }));

			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.Request(
					MessageScope.Host,
					null,
					"fast-host-route",
					"sessions",
					"invoke",
					JsonSerializer.SerializeToElement(new {
						id = CoreCommands.ViewLogs,
						args = new { },
					})).ToJson());

			var response = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Response, RequestId: "fast-host-route" }));
			Assert.Null(response.Error);
			Assert.False(response.Payload.GetProperty("ok").GetBoolean());
			Assert.Contains("not a host-scoped session command", response.Payload.GetProperty("error").GetString());

			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.Request(
					MessageScope.Host,
					null,
					"queued-classify",
					"sessions",
					"invoke",
					JsonSerializer.SerializeToElement(new {
						id = SessionCommands.DeleteSession,
						args = new { id = host.SlotId("feature"), classify = true },
					})).ToJson());
			MessageHealthSnapshot? health = null;
			for (int attempt = 0; attempt < 80; attempt++) {
				health = await host.Core.MessageHealthAsync(CancellationToken.None);
				if (health.ActiveOperations.Any(operation => operation.RequestId == "queued-classify")
					|| PostedEnvelope(
						host,
						envelope => envelope is { Kind: MessageKind.Response, RequestId: "queued-classify" }) is not null) {
					break;
				}

				await Task.Delay(25);
			}
			Assert.Null(PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Response, RequestId: "queued-classify" }));
			Assert.Contains(health!.ActiveOperations, operation => operation.RequestId == "queued-classify");
		} finally {
			host.Bridge.RequestResponder = originalResponder;
			if (flush is not null) {
				host.Bridge.Receive(
					new WebPeer(TestHost.TestPageId),
					MessageEnvelope.Response(
						flush.Scope,
						flush.Session,
						flush.RequestId!,
						flush.Feature,
						flush.Name,
						JsonSerializer.SerializeToElement<object?>(null),
						"test released the flush").ToJson());
			}
		}

		await Wait.ForReferenceAsync(() => PostedEnvelope(
			host,
			envelope => envelope is { Kind: MessageKind.Response, RequestId: "slow-host-delete" }));
		var classifyResponse = await Wait.ForReferenceAsync(() => PostedEnvelope(
			host,
			envelope => envelope is { Kind: MessageKind.Response, RequestId: "queued-classify" }));
		Assert.True(classifyResponse.Payload.GetProperty("ok").GetBoolean());
	}

	[Fact]
	public async Task NewSessionRejectsASourceDeletedWhileWaitingForTheLifecycleLane() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.SelectSession("feature");
		var source = host.Session("feature").Address;
		var originalResponder = host.Bridge.RequestResponder;
		MessageEnvelope? flush = null;
		host.Bridge.RequestResponder = request =>
			request is { Feature: "editor", Name: "flush" }
				? null
				: originalResponder?.Invoke(request);

		try {
			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.Request(
					MessageScope.Host,
					null,
					"stale-source-delete",
					"sessions",
					"invoke",
					JsonSerializer.SerializeToElement(new {
						id = SessionCommands.DeleteSession,
						args = new { id = source.Slot, force = true, reason = "done" },
					})).ToJson());
			flush = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Request, Feature: "editor", Name: "flush" }));

			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.Request(
					MessageScope.Host,
					null,
					"stale-source-create",
					"sessions",
					"invoke",
					JsonSerializer.SerializeToElement(new {
						id = SessionCommands.NewSession,
						args = new {
							branch = "after-delete",
							@base = "source",
							existing = false,
							source = new { slot = source.Slot, incarnation = source.Incarnation },
						},
					})).ToJson());

			var flushResponse = originalResponder?.Invoke(flush);
			Assert.NotNull(flushResponse);
			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.Response(
					flush.Scope,
					flush.Session,
					flush.RequestId!,
					flush.Feature,
					flush.Name,
					flushResponse.Payload,
					flushResponse.Error).ToJson());
			flush = null;

			var deleteResponse = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Response, RequestId: "stale-source-delete" }));
			Assert.True(deleteResponse.Payload.GetProperty("ok").GetBoolean());
			var createResponse = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Response, RequestId: "stale-source-create" }));
			Assert.False(createResponse.Payload.GetProperty("ok").GetBoolean());
			Assert.Contains(
				"source session no longer exists",
				createResponse.Payload.GetProperty("error").GetString());
		} finally {
			host.Bridge.RequestResponder = originalResponder;
			if (flush is not null) {
				host.Bridge.Receive(
					new WebPeer(TestHost.TestPageId),
					MessageEnvelope.Response(
						flush.Scope,
						flush.Session,
						flush.RequestId!,
						flush.Feature,
						flush.Name,
						JsonSerializer.SerializeToElement<object?>(null),
						"test released the flush").ToJson());
			}
		}
	}

	[Fact]
	public async Task SlowDeleteDoesNotBlockClassifyingOrDeletingAnotherSession() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("slow")).Ok);
		Assert.True((await host.CreateSessionAsync("other")).Ok);
		host.SelectSession("slow");
		var slow = host.Session("slow").Address;
		var originalResponder = host.Bridge.RequestResponder;
		MessageEnvelope? flush = null;
		host.Bridge.RequestResponder = request =>
			request is { Feature: "editor", Name: "flush" } && request.Session == slow
				? null
				: originalResponder?.Invoke(request);
		void Invoke(string requestId, object args) => host.Bridge.Receive(
			new WebPeer(TestHost.TestPageId),
			MessageEnvelope.Request(
				MessageScope.Host,
				null,
				requestId,
				"sessions",
				"invoke",
				JsonSerializer.SerializeToElement(new { id = SessionCommands.DeleteSession, args })).ToJson());
		Task<MessageEnvelope> Response(string requestId) => Wait.ForReferenceAsync(() => PostedEnvelope(
			host,
			envelope => envelope is { Kind: MessageKind.Response } && envelope.RequestId == requestId));

		try {
			Invoke("slow-delete", new { id = host.SlotId("slow") });
			flush = await Wait.ForReferenceAsync(() => PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Request, Feature: "editor", Name: "flush" }
					&& envelope.Session == slow));

			Invoke("other-classify", new { id = host.SlotId("other"), classify = true });
			Assert.True((await Response("other-classify")).Payload.GetProperty("ok").GetBoolean());
			Invoke("other-delete", new { id = host.SlotId("other") });
			Assert.True((await Response("other-delete")).Payload.GetProperty("ok").GetBoolean());
			Assert.DoesNotContain("other", host.SessionLabels);
			Assert.Contains("slow", host.SessionLabels);
			Assert.Null(PostedEnvelope(
				host,
				envelope => envelope is { Kind: MessageKind.Response, RequestId: "slow-delete" }));

			var flushResponse = originalResponder?.Invoke(flush);
			Assert.NotNull(flushResponse);
			host.Bridge.Receive(
				new WebPeer(TestHost.TestPageId),
				MessageEnvelope.Response(
					flush.Scope,
					flush.Session,
					flush.RequestId!,
					flush.Feature,
					flush.Name,
					flushResponse.Payload,
					flushResponse.Error).ToJson());
			flush = null;
			Assert.True((await Response("slow-delete")).Payload.GetProperty("ok").GetBoolean());
			Assert.DoesNotContain("slow", host.SessionLabels);
		} finally {
			host.Bridge.RequestResponder = originalResponder;
			if (flush is not null) {
				host.Bridge.Receive(
					new WebPeer(TestHost.TestPageId),
					MessageEnvelope.Response(
						flush.Scope,
						flush.Session,
						flush.RequestId!,
						flush.Feature,
						flush.Name,
						JsonSerializer.SerializeToElement<object?>(null),
						"test released the flush").ToJson());
			}
		}
	}

	[Fact]
	public async Task OpeningTheSourceSessionsOwnBranchLoadsItInsteadOfWaitingOnItself() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);

		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "feature",
			Existing = true,
		}).WaitAsync(TimeSpan.FromSeconds(10));

		Assert.True(result.Ok, result.Error);
		Assert.Equal("Loaded the existing session for 'feature'.", result.Message);
	}

	[Fact]
	public async Task CheckingOutABranchSwitchedToInsideASessionsWorktreeLoadsThatSession() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		TempGitRepo.Run(host.Session("feature").WorkspaceRoot, "switch", "-q", "-c", "renamed");
		var before = SessionIds(host);

		var result = await host.CreateSessionAsync(new NewSessionRequest {
			Branch = "renamed",
			Existing = true,
		}).WaitAsync(TimeSpan.FromSeconds(10));

		Assert.True(result.Ok, result.Error);
		Assert.Equal("Loaded the existing session for 'renamed'.", result.Message);
		Assert.Equal(before, SessionIds(host));
	}

	[Fact]
	public async Task ShutdownCancelsSelfDeleteWaitingToEnterTheUiLane() {
		var dispatcher = new ManualUiDispatcher(paused: false);
		await using var host = TestHost.CreateUnstarted(dispatcher);
		await host.Core.StartAsync();
		await host.ConnectAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		var session = host.Session("feature");
		string worktree = session.WorkspaceRoot;
		const string requestId = "self-delete-pending";
		dispatcher.Pause();
		host.Bridge.Receive(
			new WebPeer(TestHost.TestPageId),
			MessageEnvelope.SessionRequest(
				session.Address,
				requestId,
				"commands",
				"invoke",
				JsonSerializer.SerializeToElement(new {
					id = SessionCommands.DeleteSession,
					args = JsonSerializer.SerializeToElement(new { force = true, reason = "done" }),
				})).ToJson());
		await dispatcher.WaitForPostAsync().WaitAsync(TimeSpan.FromSeconds(2));
		Assert.True(dispatcher.RunNext());
		await dispatcher.WaitForPostAsync().WaitAsync(TimeSpan.FromSeconds(2));
		Assert.True(dispatcher.RunNext());

		var response = await Wait.ForReferenceAsync(() => host.Bridge.Posted
			.Select(json => MessageEnvelope.TryParse(json, out var envelope) ? envelope : null)
			.LastOrDefault(envelope => envelope is { Kind: MessageKind.Response, RequestId: requestId }));
		Assert.Null(response.Error);
		Assert.True(response.Payload.GetProperty("ok").GetBoolean());
		await dispatcher.WaitForPostAsync().WaitAsync(TimeSpan.FromSeconds(2));

		var dispose = Task.Run(() => host.Core.DisposeAsync().AsTask().GetAwaiter().GetResult());
		try {
			await dispose.WaitAsync(TimeSpan.FromSeconds(2));
		} finally {
			dispatcher.RunPending();
		}

		Assert.True(Directory.Exists(worktree));
	}

	[Fact]
	public async Task Unload_WithoutId_ParksTheOwningSession() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.Bridge.Clear();

		var result = await host.InvokeCommandAsync(
			"feature",
			SessionCommands.UnloadSession,
			new { },
			CancellationToken.None);

		Assert.True(result.Ok, result.Error);
		Assert.Null(result.Message);
		var feature = host.CatalogEntry("feature");
		Assert.False(feature.GetProperty("loaded").GetBoolean());
		Assert.Equal(
			new[] { "Session 'feature' was unloaded. Its worktree was kept." },
			NotificationMessages(host));
	}

	[Fact]
	public async Task ConcurrentUnloadFromDifferentSessionsTearsTheTargetDownOnce() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.Bridge.Clear();

		var fromWorkspace = host.InvokeCommandAsync(
			host.WorkspaceSession.SlotId,
			SessionCommands.UnloadSession,
			new { id = host.SlotId("feature") },
			CancellationToken.None);
		var fromOwner = host.InvokeCommandAsync(
			"feature",
			SessionCommands.UnloadSession,
			new { },
			CancellationToken.None);
		var results = await Task.WhenAll(fromWorkspace, fromOwner);

		Assert.All(results, result => Assert.True(result.Ok, result.Error));
		var feature = host.CatalogEntry("feature");
		Assert.False(feature.GetProperty("loaded").GetBoolean());
		Assert.Null(host.Core.SessionForTest("feature"));
		Assert.Equal(
			new[] { "Session 'feature' was unloaded. Its worktree was kept." },
			NotificationMessages(host));
	}

	[Fact]
	public async Task UnloadStopsWhenTheAttachedEditorCannotFlush() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.Bridge.Clear();
		var originalResponder = host.Bridge.RequestResponder;
		host.Bridge.RequestResponder = request =>
			request is { Feature: "editor", Name: "flush" }
				? new FakeWebResponse(JsonSerializer.SerializeToElement<object?>(null), "disk full")
				: originalResponder?.Invoke(request);

		var result = await host.InvokeCommandAsync(
			host.WorkspaceSession.SlotId,
			SessionCommands.UnloadSession,
			new { id = host.SlotId("feature") },
			CancellationToken.None);

		Assert.False(result.Ok);
		Assert.Contains("disk full", result.Error);
		Assert.Same(host.Session("feature"), host.Core.SessionForTest("feature"));
		Assert.Empty(NotificationMessages(host));
	}

	[Fact]
	public async Task Classify_WithoutId_UsesTheOwningSession() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);

		var result = await host.InvokeCommandAsync(
			"feature",
			SessionCommands.DeleteSession,
			new { classify = true },
			CancellationToken.None);

		Assert.True(result.Ok, result.Error);
	}

	[Fact]
	public async Task Delete_UnknownId_ReportsNoSuchSession() {
		await using var host = await TestHost.StartAsync();

		var result = await host.DeleteSessionAsync("no-such-branch", force: false, classify: false);

		Assert.False(result.Ok);
		Assert.Contains("No session has id", result.Error!);
	}

	[Fact]
	public async Task Delete_ByExplicitId_RemovesThatSessionFromTheRail() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		Assert.Contains("feature", host.SessionLabels);
		host.SelectWorkspaceSession();
		host.Bridge.Clear();

		var result = await host.DeleteSessionAsync("feature", force: false, classify: false);

		Assert.True(result.Ok, result.Error);
		Assert.Null(result.Message);
		Assert.DoesNotContain("feature", host.SessionLabels);
		Assert.Equal(
			new[] { "Session 'feature' was deleted. Its branch was kept." },
			NotificationMessages(host));
	}

	// Unload is the workspace session's only teardown: it releases the runtime while the slot stays on the rail.
	[Fact]
	public async Task WorkspaceSessionCanBeUnloadedAndStaysOnTheRail() {
		await using var host = await TestHost.StartAsync();
		string id = host.WorkspaceSession.SlotId;

		var result = await host.InvokeCommandAsync(
			id,
			SessionCommands.UnloadSession,
			new { },
			CancellationToken.None);

		Assert.True(result.Ok, result.Error);
		var slot = host.Bridge.LastEvent("sessions", "catalog")!.Value
			.EnumerateArray().Single(entry => entry.GetProperty("id").GetString() == id);
		Assert.False(slot.GetProperty("loaded").GetBoolean());
		Assert.True(Directory.Exists(host.RepoRoot));
	}

	[Fact]
	public async Task HostSessionCommandsWorkWithNoLiveSessionRuntime() {
		await using var host = await TestHost.StartAsync();
		string id = host.WorkspaceSession.SlotId;

		var unloaded = await host.HostRequestAsync<JsonElement>(
			"sessions",
			"invoke",
			new { id = SessionCommands.UnloadSession, args = new { id } });

		Assert.True(unloaded.GetProperty("ok").GetBoolean());
		Assert.Null(host.Core.SessionForTest(id));
		var clientCommand = await host.HostRequestAsync<JsonElement>(
			"commands",
			"invoke",
			new { id = CoreCommands.IncreaseFontSize, args = new { } });
		Assert.True(clientCommand.GetProperty("ok").GetBoolean());

		var loaded = await host.HostRequestAsync<JsonElement>(
			"sessions",
			"invoke",
			new { id = SessionCommands.LoadSession, args = new { id } });

		Assert.True(loaded.GetProperty("ok").GetBoolean());
		Assert.NotNull(host.Core.SessionForTest(id));
	}

	// Weavie did not make the home folder, so deleting its session drops the session and leaves the folder. It
	// stays deleted across restarts until Open Home Folder Session brings it back.
	[Fact]
	public async Task DeletingTheHomeFolderSessionKeepsTheFolderAndLastsUntilItIsOpenedAgain() {
		await using var host = await TestHost.StartAsync();
		string homeId = host.WorkspaceSession.SlotId;
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.SelectSession(host.SlotId("feature"));

		var classification = await host.DeleteSessionAsync(homeId, force: false, classify: true);
		Assert.Equal("kept", JsonDocument.Parse(classification.DataJson!).RootElement.GetProperty("state").GetString());

		Assert.True((await host.DeleteSessionAsync(homeId, force: false, classify: false)).Ok);
		Assert.DoesNotContain(homeId, SessionIds(host));
		Assert.True(Directory.Exists(host.RepoRoot));
		Assert.Contains($"Session 'main' was deleted. Its folder {host.RepoRoot} was kept.", NotificationMessages(host));

		await host.RestartAsync();
		Assert.DoesNotContain(homeId, SessionIds(host));
		Assert.Contains("feature", host.SessionLabels);

		var opened = await OpenHomeAsync(host);
		Assert.True(opened.GetProperty("ok").GetBoolean());
		Assert.True(opened.GetProperty("data").GetProperty("activateSession").GetBoolean());
		Assert.True(host.SessionCatalog.Single(entry => entry.GetProperty("id").GetString() == homeId).GetProperty("loaded").GetBoolean());

		await host.RestartAsync();
		Assert.Contains(homeId, SessionIds(host));
	}

	private static Task<JsonElement> OpenHomeAsync(TestHost host) => host.HostRequestAsync<JsonElement>(
		"sessions", "invoke", new { id = SessionCommands.OpenHomeSession, args = new { } });

	// A confirm that promised to keep the folder never removes a worktree, should the slot be one by then.
	[Fact]
	public async Task ADeleteConfirmedAsKeepingItsFolderRefusesAWorktree() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);

		var result = await host.InvokeCommandAsync(
			host.WorkspaceSession.SlotId,
			SessionCommands.DeleteSession,
			new { id = host.SlotId("feature"), force = true, keepFolder = true, reason = "done" },
			CancellationToken.None);

		Assert.Contains("deleting it now would remove its worktree", result.Error);

		// The host's own entry reads the same args the same way, as an agent sends them.
		var fromHost = await host.HostRequestAsync<JsonElement>("sessions", "invoke", new {
			id = SessionCommands.DeleteSession,
			args = new { id = host.SlotId("feature"), force = true, keepFolder = "true" },
		});
		Assert.Contains("deleting it now would remove its worktree", fromHost.GetProperty("error").GetString());
		Assert.Contains("feature", host.SessionLabels);
	}

	// The session deleting itself is torn down after its own reply.
	[Fact]
	public async Task TheHomeFolderSessionCanDeleteItself() {
		await using var host = await TestHost.StartAsync();
		string homeId = host.WorkspaceSession.SlotId;

		Assert.True((await host.DeleteSessionAsync(homeId, force: false, classify: false)).Ok);

		await Wait.UntilAsync(() => !SessionIds(host).Contains(homeId));
		Assert.Empty(host.SessionCatalog);

		// A file the OS hands over has no session to open in, and says so instead of waiting for the next one.
		host.Core.RequestOpenPath(Path.Combine(host.RepoRoot, "hello.ts"));
		await Wait.UntilAsync(() => NotificationMessages(host).Any(message => message.Contains("this window has no loaded session")));
		Assert.Empty(host.Bridge.PostedEvents("files", "openPath"));
	}

	// A dormant home session keeps its own provider, and is loaded and selected.
	[Fact]
	public async Task OpeningTheHomeFolderSessionLoadsTheOneThatIsThere() {
		await using var host = await TestHost.StartAsync();
		string homeId = host.WorkspaceSession.SlotId;
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.SelectSession(host.SlotId("feature"));
		Assert.True((await host.UnloadSessionAsync(homeId)).Ok);

		var opened = await OpenHomeAsync(host);

		Assert.Equal(homeId, opened.GetProperty("data").GetProperty("address").GetProperty("slot").GetString());
		Assert.True(host.SessionCatalog.Single(entry => entry.GetProperty("id").GetString() == homeId).GetProperty("loaded").GetBoolean());
	}

	// Its branch is checked out in the home folder, which git won't check out a second time.
	[Fact]
	public async Task OpeningTheHomeFoldersBranchBringsBackItsDeletedSession() {
		await using var host = await TestHost.StartAsync();
		string homeId = host.WorkspaceSession.SlotId;
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		host.SelectSession(host.SlotId("feature"));
		Assert.True((await host.DeleteSessionAsync(homeId, force: false, classify: false)).Ok);

		// It is named for the branch checked out there now, not the one the host started on.
		TempGitRepo.Run(host.RepoRoot, "checkout", "--quiet", "-b", "release");
		var opened = await host.CreateSessionAsync(new NewSessionRequest { Branch = "release", Existing = true });

		Assert.True(opened.Ok, opened.Error);
		Assert.Equal("release", host.SessionCatalog.Single(entry => entry.GetProperty("id").GetString() == homeId).GetProperty("label").GetString());
	}

	// A workspace whose stored catalog covers only worktree sessions, with the home folder's never deleted, gets
	// that session at the next open.
	[Fact]
	public async Task WorkspaceSessionIsRestoredWhenThePersistedCatalogOmitsIt() {
		await using var host = await TestHost.StartAsync();
		string workspaceId = host.WorkspaceSession.SlotId;
		Assert.True((await host.CreateSessionAsync("feature")).Ok);

		await host.RestartAsync(() => DropPersistedSession(host, workspaceId));

		Assert.Contains("feature", host.SessionLabels);
		var restored = Assert.Single(
			host.Bridge.LastEvent("sessions", "catalog")!.Value.EnumerateArray(),
			entry => entry.GetProperty("id").GetString() == workspaceId);
		Assert.Equal("main", restored.GetProperty("label").GetString());
		Assert.True(restored.GetProperty("loaded").GetBoolean());
	}

	// Removes one session from the on-disk catalog, standing in for state that never held it.
	private static void DropPersistedSession(TestHost host, string slotId) {
		var fileSystem = new LocalFileSystem();
		string file = WeaviePaths.WorkspaceSessionsFile(WorkspaceId.ForPath(host.RepoRoot));
		var snapshot = SessionStore.ReadSnapshot(fileSystem, file);
		SessionStore.WriteSnapshot(fileSystem, file, snapshot with {
			Items = [.. snapshot.Items.Where(item => item.Id.Value != slotId)],
		});
	}

	// Puts a checkout Weavie did not create on the rail: git creates it, reconcile discovers it at the next open.
	private static async Task<string> DiscoverCheckoutAsync(TestHost host, Action<string> afterAdd) {
		string checkout = Path.Combine(Path.GetDirectoryName(host.RepoRoot)!, "manual");
		await host.RestartAsync(() => {
			TempGitRepo.Run(host.RepoRoot, "worktree", "add", checkout, "-b", "manual");
			afterAdd(checkout);
		});
		return checkout;
	}

	// The catalog flags only the checkout Weavie didn't create, so the rail can tell it apart from its own worktrees.
	[Fact]
	public async Task CatalogMarksOnlyDiscoveredCheckoutsExternal() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		await DiscoverCheckoutAsync(host, static _ => { });

		var external = host.Bridge.LastEvent("sessions", "catalog")!.Value.EnumerateArray()
			.Where(entry => entry.GetProperty("external").GetBoolean())
			.Select(entry => entry.GetProperty("label").GetString());
		Assert.Equal(["manual"], external);
	}

	// A checkout Weavie did not create — another workspace's worktree, an agent's, a hand-made one — is
	// discovered onto the rail, so deleting it has to remove it; otherwise git keeps reporting it and the next
	// open rediscovers the session forever.
	[Fact]
	public async Task DeletingADiscoveredCheckoutRemovesItsWorktreeForGood() {
		await using var host = await TestHost.StartAsync();
		string checkout = await DiscoverCheckoutAsync(host, static _ => { });
		Assert.Contains("manual", host.SessionLabels);

		var result = await host.DeleteSessionAsync("manual", force: false, classify: false);

		Assert.True(result.Ok, result.Error);
		Assert.False(Directory.Exists(checkout));
		await host.RestartAsync();
		Assert.DoesNotContain("manual", host.SessionLabels);
	}

	[Fact]
	public async Task DeletingADiscoveredCheckoutWithChangesNeedsForce() {
		await using var host = await TestHost.StartAsync();
		string checkout = await DiscoverCheckoutAsync(
			host,
			static tree => File.WriteAllText(Path.Combine(tree, "readme.txt"), "edited\n"));

		var blocked = await host.DeleteSessionAsync("manual", force: false, classify: false);

		Assert.False(blocked.Ok);
		Assert.Contains("uncommitted changes", blocked.Error);
		Assert.True(Directory.Exists(checkout));
		Assert.Contains("manual", host.SessionLabels);

		Assert.True((await host.DeleteSessionAsync("manual", force: true, classify: false)).Ok);
		Assert.False(Directory.Exists(checkout));
	}

	[Fact]
	public async Task ClassifyingADiscoveredCheckoutReportsTheRemovalAndItsState() {
		await using var host = await TestHost.StartAsync();
		await DiscoverCheckoutAsync(
			host,
			static tree => File.WriteAllText(Path.Combine(tree, "readme.txt"), "edited\n"));

		var classification = await host.DeleteSessionAsync("manual", force: false, classify: true);

		using var data = JsonDocument.Parse(classification.DataJson!);
		Assert.Equal("modified", data.RootElement.GetProperty("state").GetString());
		Assert.False(data.RootElement.GetProperty("branchless").GetBoolean());
	}

	// git dropping its record is no proof of a branch either: the delete must not hand-delete the directory as
	// though committed work were safe.
	[Fact]
	public async Task DeletingACheckoutGitNoLongerReportsNeedsForce() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		string checkout = host.Session("feature").WorkspaceRoot;
		Directory.Delete(
			Directory.GetDirectories(Path.Combine(host.RepoRoot, ".git", "worktrees")).Single(),
			recursive: true);

		var blocked = await host.DeleteSessionAsync("feature", force: false, classify: false);

		Assert.False(blocked.Ok);
		Assert.Contains("no branch keeping its commits", blocked.Error);
		Assert.True(Directory.Exists(checkout));

		Assert.True((await host.DeleteSessionAsync("feature", force: true, classify: false)).Ok);
		Assert.False(Directory.Exists(checkout));
	}

	// Git refuses to remove a locked worktree even with force, so the delete fails in git's own words rather
	// than dropping the session and leaving a checkout the next open rediscovers.
	[Fact]
	public async Task DeletingADiscoveredCheckoutIsRefusedWhenItsWorktreeIsLocked() {
		await using var host = await TestHost.StartAsync();
		string checkout = await DiscoverCheckoutAsync(host, static _ => { });
		TempGitRepo.Run(host.RepoRoot, "worktree", "lock", checkout);

		var result = await host.DeleteSessionAsync("manual", force: true, classify: false);

		Assert.False(result.Ok);
		Assert.Contains("locked working tree", result.Error);
		Assert.True(Directory.Exists(checkout));
		Assert.Contains("manual", host.SessionLabels);
	}

	// A detached checkout has no branch to keep its commits, so removing it orphans them: that costs force, and
	// the toast must not claim a branch survived.
	[Fact]
	public async Task DeletingABranchlessCheckoutNeedsForceAndSaysNoBranchSurvived() {
		await using var host = await TestHost.StartAsync();
		string checkout = await DiscoverCheckoutAsync(
			host,
			static tree => TempGitRepo.Run(tree, "checkout", "--detach"));
		var classification = await host.DeleteSessionAsync("manual", force: false, classify: true);
		using (var data = JsonDocument.Parse(classification.DataJson!)) {
			Assert.True(data.RootElement.GetProperty("branchless").GetBoolean());
		}

		var blocked = await host.DeleteSessionAsync("manual", force: false, classify: false);

		Assert.False(blocked.Ok);
		Assert.Contains("no branch keeping its commits", blocked.Error);
		Assert.True(Directory.Exists(checkout));

		host.Bridge.Clear();
		Assert.True((await host.DeleteSessionAsync("manual", force: true, classify: false)).Ok);
		Assert.False(Directory.Exists(checkout));
		Assert.Contains(
			"Session 'manual' was deleted. Its checkout had no branch to keep.",
			NotificationMessages(host));
	}

	[Fact]
	public async Task RegistryLossDoesNotPreventDeletingTheOwnedCheckout() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("feature")).Ok);
		string checkout = host.Session("feature").WorkspaceRoot;
		string registry = WeaviePaths.WorkspaceWorktreesFile(WorkspaceId.ForPath(host.RepoRoot));

		await host.RestartAsync(() => File.Delete(registry));
		var result = await host.DeleteSessionAsync("feature", force: false, classify: false);

		Assert.True(result.Ok, result.Error);
		Assert.False(Directory.Exists(checkout));
		await host.RestartAsync();
		Assert.DoesNotContain("feature", host.SessionLabels);
	}

	[Fact]
	public async Task RegistryLossDoesNotPreventDeletingADetachedOwnedCheckout() {
		await using var host = await TestHost.StartAsync();
		Assert.True((await host.CreateSessionAsync("detached")).Ok);
		string checkout = host.Session("detached").WorkspaceRoot;
		TempGitRepo.Run(checkout, "checkout", "--detach");
		string registry = WeaviePaths.WorkspaceWorktreesFile(WorkspaceId.ForPath(host.RepoRoot));

		await host.RestartAsync(() => File.Delete(registry));
		var blocked = await host.DeleteSessionAsync("detached", force: false, classify: false);
		Assert.False(blocked.Ok);
		var result = await host.DeleteSessionAsync("detached", force: true, classify: false);

		Assert.True(result.Ok, result.Error);
		Assert.False(Directory.Exists(checkout));
	}

	// Deleting every deletable session leaves the workspace checkout's, so the rail is never empty.
	[Fact]
	public async Task DeletingEveryOtherSessionLeavesTheWorkspaceSession() {
		await using var host = await TestHost.StartAsync();
		string workspaceId = host.WorkspaceSession.SlotId;
		Assert.True((await host.CreateSessionAsync("feature")).Ok);

		Assert.True((await host.DeleteSessionAsync("feature", force: false, classify: false)).Ok);

		var remaining = Assert.Single(host.Bridge.LastEvent("sessions", "catalog")!.Value.EnumerateArray());
		Assert.Equal(workspaceId, remaining.GetProperty("id").GetString());
		Assert.Equal("main", remaining.GetProperty("label").GetString());
		Assert.True(remaining.GetProperty("loaded").GetBoolean());
	}
}
