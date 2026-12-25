namespace Weavie.Core.FileSystem;

/// <summary>A <see cref="JsonDocumentStore"/> of independent values that announces each real change.</summary>
public abstract class ObservedDocumentStore : JsonDocumentStore {
	/// <summary>Creates a store over <paramref name="path"/>; the subclass constructor loads it.</summary>
	protected ObservedDocumentStore(IFileSystem fileSystem, string path) : base(fileSystem, path) {
	}

	/// <summary>Raised (off the UI thread) after the state changes, so each window re-pushes it to its page.</summary>
	public event Action? Changed;

	/// <summary>Persists and announces a new <paramref name="value"/>; no write and no event when it is unchanged.</summary>
	protected void Update<T>(ref T field, T value) {
		using (SharedChange()) {
			if (EqualityComparer<T>.Default.Equals(field, value)) {
				return;
			}

			field = value;
			PersistLocked();
		}

		Changed?.Invoke();
	}
}
