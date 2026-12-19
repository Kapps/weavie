using System.Collections.Immutable;

namespace Weavie.Hosting.Desktop;

/// <summary>The observations available for selection, including whether a connected worker still owes its first catalog.</summary>
internal readonly record struct DesktopWorkerSnapshot(ImmutableArray<DesktopWorkerBuild> Workers, bool AwaitingCatalogs);

internal sealed record DesktopWorkerReport(string BackendId, string State, DesktopWorkerCatalog? Catalog);
internal sealed record DesktopWorkerCatalog(string Incarnation, string BuildNumber, bool HasLoadedSessions);

/// <summary>Combines the remote catalogs observed by this desktop process's workspace windows.</summary>
internal sealed class DesktopWorkerObservations {
	private readonly Lock _gate = new();
	private readonly Dictionary<string, Backend> _backends = new(StringComparer.OrdinalIgnoreCase);
	private DesktopWorkerSnapshot _current = new([], false);

	internal DesktopWorkerSnapshot Current {
		get { lock (_gate) { return _current; } }
	}

	internal event Action? Changed;

	internal Window OpenWindow() => new(this);

	internal void ForgetBackend(string id) => Change(() => _backends.Remove(id));

	private void Report(Window window, DesktopWorkerReport report) => Change(() => {
		if (window.Closed) {
			return;
		}
		ArgumentException.ThrowIfNullOrWhiteSpace(report.BackendId);
		if (report.State == "opening") {
			if (!_backends.TryGetValue(report.BackendId, out var opening)) {
				_backends.Add(report.BackendId, opening = new Backend());
			}
			opening.Windows.TryGetValue(window, out var previous);
			opening.Windows[window] = new WindowObservation(ConnectionState.Opening, previous.Catalog, ++opening.Attempts);
			return;
		}

		if (!_backends.TryGetValue(report.BackendId, out var backend) || !backend.Windows.TryGetValue(window, out var observed)) {
			return;
		}
		switch (report.State) {
			case "catalog" when report.Catalog is { } catalog:
				ApplyCatalog(backend, window, observed, catalog);
				break;
			case "dropped":
				backend.Windows[window] = observed with { State = ConnectionState.Dropped };
				break;
			case "removed":
				RemoveWindow(report.BackendId, backend, window);
				break;
			default:
				throw new InvalidDataException("Invalid desktop worker observation.");
		}
	});

	private static void ApplyCatalog(Backend backend, Window window, WindowObservation observed, DesktopWorkerCatalog message) {
		ArgumentException.ThrowIfNullOrWhiteSpace(message.Incarnation);
		if (!Version.TryParse(message.BuildNumber, out var version) || version.Revision < 0) {
			throw new InvalidDataException("The remote worker build must have four numeric parts.");
		}
		if (observed.State == ConnectionState.Opening && observed.Attempt >= backend.LatestHello) {
			backend.Incarnation = message.Incarnation;
			backend.LatestHello = observed.Attempt;
		}
		if (observed.State != ConnectionState.Dropped) {
			backend.Windows[window] = observed with {
				State = ConnectionState.Live,
				Catalog = new Catalog(message.Incarnation, new DesktopWorkerBuild(version.Revision, message.HasLoadedSessions)),
			};
		}
	}

	private void Close(Window window) => Change(() => {
		window.Closed = true;
		foreach (var (id, backend) in _backends) {
			RemoveWindow(id, backend, window);
		}
	});

	private void RemoveWindow(string id, Backend backend, Window window) {
		backend.Windows.Remove(window);
		if (backend.Windows.Count == 0) {
			_backends.Remove(id);
		}
	}

	private void Change(Action mutate) {
		lock (_gate) {
			mutate();
			var next = BuildSnapshot();
			if (next.AwaitingCatalogs == _current.AwaitingCatalogs && next.Workers.SequenceEqual(_current.Workers)) {
				return;
			}
			_current = next;
		}
		Changed?.Invoke();
	}

	private DesktopWorkerSnapshot BuildSnapshot() {
		var workers = ImmutableArray.CreateBuilder<DesktopWorkerBuild>();
		bool awaitingCatalogs = false;
		foreach (var backend in _backends.Values) {
			var current = backend.Windows.Values.Where(report => report.Catalog?.Incarnation == backend.Incarnation);
			var live = current.Where(report => report.State == ConnectionState.Live).ToArray();
			int? qualifying = (live.Length == 0 ? current : live).Max(report =>
				report.Catalog is { Worker.HasLoadedSessions: true } catalog ? (int?)catalog.Worker.Build : null);
			if (qualifying is int build) {
				workers.Add(new DesktopWorkerBuild(build, true));
			} else if (live.Length > 0) {
				// A connected catalog confirms the unload even for windows that lost their connection earlier.
				foreach (var (window, observation) in backend.Windows) {
					if (observation.State != ConnectionState.Live) {
						backend.Windows[window] = observation with { Catalog = null };
					}
				}
			}
			awaitingCatalogs |= live.Length == 0 && backend.Windows.Values.Any(report => report.State == ConnectionState.Opening);
		}
		workers.Sort(static (a, b) => a.Build.CompareTo(b.Build));
		return new DesktopWorkerSnapshot(workers.ToImmutable(), awaitingCatalogs);
	}

	internal sealed class Window(DesktopWorkerObservations owner) : IDisposable {
		internal bool Closed { get; set; }
		internal void Report(DesktopWorkerReport report) => owner.Report(this, report);
		internal void ForgetBackend(string id) => owner.ForgetBackend(id);
		public void Dispose() => owner.Close(this);
	}

	private sealed class Backend {
		internal Dictionary<Window, WindowObservation> Windows { get; } = [];
		internal string? Incarnation { get; set; }
		internal long Attempts { get; set; }
		internal long LatestHello { get; set; }
	}

	private enum ConnectionState { Opening, Live, Dropped }
	private readonly record struct WindowObservation(ConnectionState State, Catalog? Catalog, long Attempt);
	private sealed record Catalog(string Incarnation, DesktopWorkerBuild Worker);
}
