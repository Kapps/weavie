using Weavie.Hosting.Messaging;

namespace Weavie.Hosting.Desktop;

internal sealed record DesktopRestartWindow(string Label, IUiDispatcher Ui, Func<DesktopRestartRisk[]> ReadLocalWork);
internal sealed record DesktopRestartWindowProbe(Func<CancellationToken, Task<DesktopRestartRisk[]>> Read);
internal sealed record DesktopRestartRiskRow(string Workspace, string Session, string Reason);
internal sealed record DesktopRestartRisk(SessionAddress Session, string WorkId, long Revision, DesktopRestartRiskRow Row);
internal sealed record DesktopRestartReview(Guid Id, DesktopRestartRiskRow[] Risks);
internal sealed record DesktopRestartRequest(Guid ReviewId);
internal sealed record DesktopRestartConfirmation(DesktopRestartReview? Review);
internal sealed record DesktopRestartRejection(string Message, bool ReviewAgain) {
	public bool ShowRecovery { get; init; }
}
internal sealed record DesktopConfirmedRestart(DesktopInstallOffer Offer, DesktopRestartSnapshot Work, Func<bool> IsCurrent,
	Action<DesktopRestartRejection> Reject);

internal sealed record DesktopRestartSnapshot(long Windows, DesktopRestartRisk[] Risks) {
	internal bool Matches(DesktopRestartSnapshot current) =>
		Windows == current.Windows && Risks.SequenceEqual(current.Risks);
}

/// <summary>Collects a complete snapshot of local work across the packaged process's live windows.</summary>
internal sealed class DesktopRestartRisks {
	private readonly Lock _gate = new();
	private readonly List<Window> _windows = [];
	private long _revision;

	internal IDisposable Register(DesktopRestartWindow source, Func<CancellationToken, Task<DesktopRestartWindowProbe>> probe) {
		var window = new Window(this, source, probe);
		lock (_gate) {
			_windows.Add(window);
			_revision++;
		}
		return window;
	}

	internal async Task<DesktopRestartSnapshot> CaptureAsync(CancellationToken ct) {
		var (windows, revision) = ReadWindows();
		var probes = await Task.WhenAll(windows.Select(window => window.Probe(ct))).ConfigureAwait(false);
		var reports = await Task.WhenAll(probes.Select(probe => probe.Read(ct))).ConfigureAwait(false);
		ct.ThrowIfCancellationRequested();
		return Complete(revision, reports);
	}

	/// <summary>Rechecks native work on the shared UI thread immediately before initiating an approved restart.</summary>
	internal DesktopRestartSnapshot CaptureLocal() {
		var (windows, revision) = ReadWindows();
		return Complete(revision, [.. windows.Select(window => window.Source.ReadLocalWork())]);
	}

	private (Window[] Windows, long Revision) ReadWindows() {
		lock (_gate) {
			return ([.. _windows], _revision);
		}
	}

	private DesktopRestartSnapshot Complete(long revision, DesktopRestartRisk[][] reports) {
		lock (_gate) {
			if (_revision != revision) {
				throw new InvalidOperationException("Weavie windows changed during the restart review. Check again before restarting.");
			}
		}
		return new(revision, [.. reports.SelectMany(risks => risks)]);
	}

	private void Remove(Window window) {
		lock (_gate) {
			if (_windows.Remove(window)) {
				_revision++;
			}
		}
	}

	private sealed class Window(DesktopRestartRisks owner, DesktopRestartWindow source,
		Func<CancellationToken, Task<DesktopRestartWindowProbe>> probe) : IDisposable {
		internal DesktopRestartWindow Source { get; } = source;
		internal Task<DesktopRestartWindowProbe> Probe(CancellationToken ct) => probe(ct);
		public void Dispose() => owner.Remove(this);
	}
}
