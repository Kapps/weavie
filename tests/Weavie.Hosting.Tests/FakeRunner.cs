using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Weavie.Core.Git;
using Weavie.Core.Remote;
using Weavie.Core.Workspaces;
using Weavie.Hosting.Machines;

namespace Weavie.Hosting.Tests;

/// <summary>A machine named "devbox" that answers the runner's machine API with what the test put on it.</summary>
internal sealed class FakeRunner : IAsyncDisposable {
	private const string Token = "machine-token";
	private readonly WebApplication _app;

	private FakeRunner(WebApplication app) {
		_app = app;
	}

	/// <summary>The folders opened there with each one's origin, the most recent last.</summary>
	public Dictionary<string, string?> Folders { get; } = [];

	/// <summary>Every call as "METHOD /route detail", in order.</summary>
	public List<string> Calls { get; } = [];

	/// <summary>Why the next clone fails, or null when it works.</summary>
	public string? CloneProblem { get; set; }

	/// <summary>How the machine is added.</summary>
	public RemoteAgent Agent => new("devbox", _app.Urls.Single(), Token);

	/// <summary>Where a page reaches <paramref name="folder"/> on it.</summary>
	public string AddressOf(string folder) => $"{Agent.Url}{PathOf(folder)}?token=worker-token";

	public static async Task<FakeRunner> StartAsync() {
		var builder = WebApplication.CreateSlimBuilder();
		builder.Logging.ClearProviders();
		var app = builder.Build();
		app.Urls.Add("http://127.0.0.1:0");
		var runner = new FakeRunner(app);
		runner.Map();
		await app.StartAsync().ConfigureAwait(false);
		return runner;
	}

	public async ValueTask DisposeAsync() => await _app.DisposeAsync().ConfigureAwait(false);

	private static string PathOf(string folder) => $"/w{folder}/";

	private void Map() {
		_app.Use(async (context, next) => {
			if (context.Request.Headers.Authorization != $"Bearer {Token}") {
				context.Response.StatusCode = StatusCodes.Status401Unauthorized;
				return;
			}

			await next(context).ConfigureAwait(false);
		});
		_app.MapGet(MachineApi.Workspaces, () => Results.Json(
			(IReadOnlyList<MachineWorkspace>)[.. Folders.Select(folder => new MachineWorkspace(PathOf(folder.Key), folder.Key, folder.Value))],
			MachineJson.Default.IReadOnlyListMachineWorkspace));
		_app.MapGet(MachineApi.Find, (string origin, string? folder) => {
			Calls.Add(folder is null ? $"find {origin}" : $"find {origin} {folder}");
			return Answer(Folders.OrderBy(known => known.Key == folder).LastOrDefault(known => RepoOrigin.Same(known.Value, origin)).Key);
		});
		_app.MapGet(MachineApi.Folders, (string? path, string? origin) => {
			Calls.Add($"folders {path ?? "-"} {origin ?? "-"}");
			return Results.Json(
				new WorkspaceFolderListing(new WorkspaceFolder("src", path ?? "/src", false, false), "/", []),
				MachineJson.Default.WorkspaceFolderListing);
		});
		_app.MapPost(MachineApi.Open, (OpenFolderRequest request) => {
			Calls.Add($"open {request.Folder}");
			Folders.TryAdd(request.Folder, null);
			return Answer(request.Folder);
		});
		_app.MapPost(MachineApi.Clone, (CloneRequest request) => {
			Calls.Add($"clone {request.Origin} {request.Parent}");
			if (CloneProblem is { } problem) {
				return Results.Json(new MachineError(problem), MachineJson.Default.MachineError, statusCode: StatusCodes.Status409Conflict);
			}

			string folder = $"{request.Parent}/{RepoOrigin.FolderName(request.Origin)}";
			Folders[folder] = request.Origin;
			return Answer(folder);
		});
	}

	private IResult Answer(string? folder) => folder is null
		? Results.NoContent()
		: Results.Json(new OpenMachineWorkspace(PathOf(folder), folder, Folders[folder], "worker-token"), MachineJson.Default.OpenMachineWorkspace);
}
