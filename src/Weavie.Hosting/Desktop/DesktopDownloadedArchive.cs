namespace Weavie.Hosting.Desktop;

/// <summary>Verified bytes and evidence, with a cache lease that can outlive the discovery coordinator.</summary>
internal sealed class DesktopDownloadedArchive(DesktopReleaseCandidate release, string path) : IDisposable {
	private readonly Lock _gate = new();
	private readonly FileStream? _file;
	private int _references = 1;
	private bool _disposed;

	internal DesktopDownloadedArchive(DesktopReleaseCandidate release, FileStream file) : this(release, file.Name) {
		_file = file;
	}

	internal DesktopReleaseCandidate Release { get; } = release;
	internal string Path { get; } = path;

	internal IDisposable Retain() {
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_disposed, this);
			_references++;
			return new Reference(this);
		}
	}

	public void Dispose() {
		lock (_gate) {
			if (!_disposed) {
				_disposed = true;
				ReleaseReference();
			}
		}
	}

	private void ReleaseReference() {
		lock (_gate) {
			if (--_references == 0) {
				_file?.Dispose();
			}
		}
	}

	private sealed class Reference(DesktopDownloadedArchive archive) : IDisposable {
		private DesktopDownloadedArchive? _archive = archive;
		public void Dispose() => Interlocked.Exchange(ref _archive, null)?.ReleaseReference();
	}
}
