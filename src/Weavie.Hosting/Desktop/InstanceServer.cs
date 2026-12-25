using System.IO.Pipes;
using System.Net.Sockets;
using Weavie.Core.Hooks;

namespace Weavie.Hosting.Desktop;

/// <summary>
/// Listens for a second launch handing over the paths the OS gave it. Modelled on <c>HookBridgeServer</c>: a
/// fixed pool of always-listening instances, reused via <c>Disconnect</c> rather than disposed between
/// connections, because disposing a bound instance unlinks the socket file on Unix.
/// </summary>
public sealed class InstanceServer : IAsyncDisposable {
	private const int MaxInstances = 4;

	private readonly string _pipeName;
	private readonly Func<HandoffRequest, CancellationToken, Task<HandoffReply>> _handle;
	private readonly Action<string> _log;
	private readonly Func<string, NamedPipeServerStream> _openListener;
	private readonly string _lockPath;
	private readonly CancellationTokenSource _cts = new();
	private FileStream? _ownership;
	private Task? _acceptLoop;

	/// <summary>Serves handovers to <paramref name="app"/> in <paramref name="weavieRoot"/>.</summary>
	/// <param name="weavieRoot">The Weavie root the pipe name derives from.</param>
	/// <param name="app">Which of the apps that share the root this is.</param>
	/// <param name="handle">Decides what happens to the handed-over paths; runs off the UI thread, and is canceled on dispose.</param>
	/// <param name="log">Diagnostic log sink.</param>
	public InstanceServer(
		string weavieRoot,
		string app,
		Func<HandoffRequest, CancellationToken, Task<HandoffReply>> handle,
		Action<string> log)
		: this(weavieRoot, app, handle, log, OpenListener) { }

	internal InstanceServer(
		string weavieRoot,
		string app,
		Func<HandoffRequest, CancellationToken, Task<HandoffReply>> handle,
		Action<string> log,
		Func<string, NamedPipeServerStream> openListener) {
		ArgumentException.ThrowIfNullOrEmpty(weavieRoot);
		ArgumentNullException.ThrowIfNull(handle);
		ArgumentNullException.ThrowIfNull(log);
		ArgumentNullException.ThrowIfNull(openListener);
		_pipeName = InstanceProtocol.PipeName(weavieRoot, app);
		_lockPath = Path.Combine(weavieRoot, $"{_pipeName}.owner");
		_handle = handle;
		_log = log;
		_openListener = openListener;
	}

	/// <summary>Whether the last <see cref="TryStart"/> failed because another process already serves handovers.</summary>
	public bool HeldElsewhere { get; private set; }

	/// <summary>
	/// Becomes the instance that serves handovers, or returns false when another process already is
	/// (<see cref="HeldElsewhere"/>) or the endpoint can't be opened. Binding alone cannot decide that: a second bind of the
	/// same name takes the endpoint over on Unix, leaving the first one listening where no caller reaches it. May be
	/// called again after it returns false.
	/// </summary>
	public bool TryStart() {
		if (_acceptLoop is not null) {
			throw new InvalidOperationException("The instance server is already started.");
		}

		HeldElsewhere = false;
		try {
			Directory.CreateDirectory(Path.GetDirectoryName(_lockPath)!);
			// The file stays behind: deleting it could leave one process holding the old file and another a new one.
			_ownership = new FileStream(_lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
		} catch (IOException ex) when (FileLock.IsHeldElsewhere(ex)) {
			HeldElsewhere = true;
			return false;
		} catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
			_log($"Could not claim the open-with endpoint: {ex.Message}");
			return false;
		}

		var listeners = new List<NamedPipeServerStream>(MaxInstances);
		try {
			for (int i = 0; i < MaxInstances; i++) {
				listeners.Add(_openListener(_pipeName));
			}
		} catch (Exception ex) {
			foreach (var listener in listeners) {
				listener.Dispose();
			}
			_ownership.Dispose();
			_ownership = null;
			if (IsEndpointUnavailable(ex)) {
				_log($"Opening files from the desktop is unavailable: {ex.Message}");
				return false;
			}
			throw;
		}

		_acceptLoop = Task.WhenAll(listeners.Select(server => Task.Run(() => ServeAsync(server, _cts.Token))));
		return true;
	}

	internal static NamedPipeServerStream OpenListener(string pipeName) =>
		new(
			pipeName, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte,
			PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

	private async Task ServeAsync(NamedPipeServerStream initialServer, CancellationToken ct) {
		var server = (NamedPipeServerStream?)initialServer;
		try {
			while (!ct.IsCancellationRequested) {
				if (server is null) {
					try {
						server = _openListener(_pipeName);
					} catch (Exception ex) when (IsEndpointUnavailable(ex)) {
						_log($"Opening files from the desktop is unavailable: {ex.Message}");
						return;
					}
				}

				try {
					await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
					await HandleAsync(server, ct).ConfigureAwait(false);
					server.Disconnect();
				} catch (OperationCanceledException) {
					break;
				} catch (Exception ex) {
					_log($"open-with handover failed: {ex.Message}");
					server.Dispose();
					server = null;
				}
			}
		} finally {
			server?.Dispose();
		}
	}

	private static bool IsEndpointUnavailable(Exception ex) =>
		ex is IOException or UnauthorizedAccessException or SocketException;

	private async Task HandleAsync(NamedPipeServerStream server, CancellationToken ct) {
		if (await HookProtocol.ReadFramedAsync(server, ct).ConfigureAwait(false) is not { } payload) {
			return;
		}

		HandoffReply reply;
		try {
			reply = InstanceProtocol.DecodeRequest(payload) is { } request
				? await _handle(request, ct).ConfigureAwait(false)
				: new HandoffReply(false, string.Empty);
		} catch (Exception ex) {
			// Hanging up at once tells the caller there is no answer; a decline would mean something else.
			_log($"Open-with handover failed: {ex.Message}");
			return;
		}

		await HookProtocol.WriteFramedAsync(server, InstanceProtocol.EncodeReply(reply), ct).ConfigureAwait(false);
	}

	/// <inheritdoc/>
	public async ValueTask DisposeAsync() {
		await _cts.CancelAsync().ConfigureAwait(false);
		if (_acceptLoop is { } loop) {
			try {
				await loop.ConfigureAwait(false);
			} catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException) {
				// Teardown races the accept loop by design.
			}
		}

		_ownership?.Dispose();
		_cts.Dispose();
	}
}
