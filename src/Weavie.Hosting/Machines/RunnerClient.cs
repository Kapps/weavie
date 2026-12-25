using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Weavie.Core.Git;
using Weavie.Core.Remote;
using Weavie.Core.Workspaces;

namespace Weavie.Hosting.Machines;

/// <summary>Asks one machine's runner about its folders and workspaces. Failures are worded for the person who asked.</summary>
public sealed class RunnerClient {
	// A clone takes as long as it takes, so only reaching the machine has a limit; callers end the rest.
	private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(10) }) {
		Timeout = Timeout.InfiniteTimeSpan,
	};

	private readonly string _name;
	private readonly string _url;
	private readonly string _token;

	/// <summary>Creates a client for the runner on <paramref name="machine"/>, which its name stands for in messages.</summary>
	public RunnerClient(RemoteAgent machine) {
		if (!Uri.TryCreate(machine.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) {
			throw new MachineException("The runner's address must start with http:// or https://.");
		}

		_name = machine.Name;
		_url = machine.Url.TrimEnd('/');
		_token = machine.Token;
	}

	/// <summary>Where a page reaches <paramref name="workspace"/>, with the token that lets it in.</summary>
	public string AddressOf(OpenMachineWorkspace workspace) =>
		$"{_url}{workspace.Path}?token={Uri.EscapeDataString(workspace.Token)}";

	/// <summary>The workspaces known on the machine, most recent first.</summary>
	public async Task<IReadOnlyList<MachineWorkspace>> WorkspacesAsync(CancellationToken ct) =>
		await SendAsync(HttpMethod.Get, MachineApi.Workspaces, null, MachineJson.Default.IReadOnlyListMachineWorkspace, ct).ConfigureAwait(false) ?? [];

	/// <summary>The machine's workspace whose main repo is <paramref name="origin"/>, or null when none was opened there yet.</summary>
	public Task<OpenMachineWorkspace?> FindRepoAsync(string origin, CancellationToken ct) => SendAsync(
		HttpMethod.Get, $"{MachineApi.Find}?origin={Sent(origin)}", null, MachineJson.Default.OpenMachineWorkspace, ct);

	/// <summary>The machine's workspace in <paramref name="folder"/>, or null when it isn't one.</summary>
	public Task<OpenMachineWorkspace?> FindFolderAsync(string folder, CancellationToken ct) => SendAsync(
		HttpMethod.Get, $"{MachineApi.Find}?folder={Uri.EscapeDataString(folder)}", null, MachineJson.Default.OpenMachineWorkspace, ct);

	/// <summary>The folders in <paramref name="path"/>, or where the machine starts when null, marking checkouts of <paramref name="origin"/>.</summary>
	public async Task<WorkspaceFolderListing> FoldersAsync(string? path, string? origin, CancellationToken ct) {
		string query = string.Join('&', new[] {
			path is null ? null : $"path={Uri.EscapeDataString(path)}",
			origin is null ? null : $"origin={Sent(origin)}",
		}.OfType<string>());
		return Answered(await SendAsync(HttpMethod.Get, $"{MachineApi.Folders}?{query}", null, MachineJson.Default.WorkspaceFolderListing, ct).ConfigureAwait(false));
	}

	/// <summary>Opens <paramref name="folder"/> there.</summary>
	public async Task<OpenMachineWorkspace> OpenAsync(string folder, CancellationToken ct) => Answered(await SendAsync(
		HttpMethod.Post, MachineApi.Open, JsonContent.Create(new OpenFolderRequest(folder), MachineJson.Default.OpenFolderRequest),
		MachineJson.Default.OpenMachineWorkspace, ct).ConfigureAwait(false));

	/// <summary>Clones <paramref name="origin"/> into <paramref name="parent"/> there, with that machine's own access, and opens it.</summary>
	public async Task<OpenMachineWorkspace> CloneAsync(string origin, string parent, CancellationToken ct) => Answered(await SendAsync(
		HttpMethod.Post, MachineApi.Clone,
		JsonContent.Create(new CloneRequest(RepoOrigin.WithoutCredentials(origin), parent), MachineJson.Default.CloneRequest),
		MachineJson.Default.OpenMachineWorkspace, ct).ConfigureAwait(false));

	private static string Sent(string origin) => Uri.EscapeDataString(RepoOrigin.WithoutCredentials(origin));

	private T Answered<T>(T? answer) where T : class => answer ?? throw new MachineException($"{_name} sent an empty answer.");

	private async Task<T?> SendAsync<T>(HttpMethod method, string route, HttpContent? content, JsonTypeInfo<T> type, CancellationToken ct) where T : class {
		using var request = new HttpRequestMessage(method, _url + route) { Content = content };
		request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
		try {
			using var response = await Http.SendAsync(request, ct).ConfigureAwait(false);
			return response.StatusCode switch {
				HttpStatusCode.OK => await response.Content.ReadFromJsonAsync(type, ct).ConfigureAwait(false),
				HttpStatusCode.NoContent => null,
				HttpStatusCode.Conflict => throw new MachineException(
					(await response.Content.ReadFromJsonAsync(MachineJson.Default.MachineError, ct).ConfigureAwait(false))!.Error),
				HttpStatusCode.Unauthorized => throw new MachineException($"{_name} doesn't accept this token."),
				HttpStatusCode.NotFound => throw new MachineException($"The Weavie runner on {_name} has to be updated first."),
				_ => throw new MachineException($"{_name} answered with HTTP {(int)response.StatusCode}."),
			};
		} catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is OperationCanceledException && !ct.IsCancellationRequested)) {
			throw new MachineException($"Can't reach {_name}: {ex.Message}", ex);
		}
	}
}

/// <summary>A machine that couldn't be reached or refused, in words for the person who asked.</summary>
public sealed class MachineException : Exception {
	/// <summary>Creates the failure.</summary>
	public MachineException(string message) : base(message) { }

	/// <summary>Creates the failure from what caused it.</summary>
	public MachineException(string message, Exception inner) : base(message, inner) { }
}
