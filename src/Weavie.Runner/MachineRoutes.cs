using Weavie.Core.Git;
using Weavie.Hosting.Machines;

namespace Weavie.Runner;

/// <summary>Answers <see cref="MachineApi"/>: the workspaces and folders of this machine, for windows that hold its token.</summary>
internal static class MachineRoutes {
	public static void Map(WebApplication app, RunnerWorkspaces workspaces) {
		var api = app.MapGroup(string.Empty);
		api.AddEndpointFilter(async (call, next) => {
			try {
				return await next(call).ConfigureAwait(false);
			} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitException) {
				return Results.Json(new MachineError(ex.Message), MachineJson.Default.MachineError, statusCode: StatusCodes.Status409Conflict);
			}
		});

		api.MapGet(MachineApi.Workspaces, async (CancellationToken ct) => Results.Json(
			await Task.WhenAll(workspaces.Known.Select(async folder =>
				new MachineWorkspace(WorkspaceBackend.PathOf(folder), folder, await workspaces.OriginAsync(folder, ct).ConfigureAwait(false)))).ConfigureAwait(false),
			MachineJson.Default.IReadOnlyListMachineWorkspace));
		api.MapGet(MachineApi.Find, async (string origin, string? folder, CancellationToken ct) =>
			await Answer(await workspaces.OpenRepoAsync(origin, folder, ct).ConfigureAwait(false), ct).ConfigureAwait(false));
		api.MapGet(MachineApi.Folders, async (string? path, string? origin, CancellationToken ct) => Results.Json(
			await workspaces.ListFoldersAsync(path, origin, ct).ConfigureAwait(false), MachineJson.Default.WorkspaceFolderListing));
		api.MapPost(MachineApi.Open, (OpenFolderRequest request, CancellationToken ct) => Answer(workspaces.Open(request.Folder), ct));
		api.MapPost(MachineApi.Clone, async (CloneRequest request, CancellationToken ct) => await Answer(
			workspaces.Open(await GitService.CloneAsync(request.Origin, request.Parent, ct).ConfigureAwait(false)), ct).ConfigureAwait(false));

		async Task<IResult> Answer(WorkspaceBackend? backend, CancellationToken ct) {
			if (backend is not { WorkspaceRoot: { } folder }) return Results.NoContent();
			// The window connects to the address as soon as it has it.
			await workspaces.ReadyAsync(backend, ct).ConfigureAwait(false);
			return Results.Json(
				new OpenMachineWorkspace(backend.Path, folder, await workspaces.OriginAsync(folder, ct).ConfigureAwait(false), backend.Token),
				MachineJson.Default.OpenMachineWorkspace);
		}
	}
}
