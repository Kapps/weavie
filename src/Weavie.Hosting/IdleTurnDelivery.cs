using Weavie.Core.Sessions;

namespace Weavie.Hosting;

/// <summary>
/// Holds one piece of agent work until the session's status is one of <c>deliverOn</c>, then sends it once, off the
/// thread that raised the status; a send that fails is reported to <c>failed</c>. A newer item replaces a pending
/// one; after <see cref="Dispose"/> nothing is sent.
/// </summary>
internal sealed class IdleTurnDelivery<T>(
	SessionStatusMachine status,
	IReadOnlySet<SessionStatus> deliverOn,
	Func<T, Task> send,
	Action<T, Exception> failed) : IDisposable where T : class {
	private readonly Lock _gate = new();
	private T? _pending;
	private bool _subscribed;
	private int _sending;
	private bool _changedWhileSending;
	private bool _closed;

	/// <summary>Holds <paramref name="item"/> until it can be sent.</summary>
	public void Queue(T item) {
		lock (_gate) {
			ObjectDisposedException.ThrowIf(_closed, this);
			Subscribe();
			_pending = item;
		}

		TryDeliver(status.Status);
	}

	/// <summary>
	/// Holds <paramref name="item"/>, from a send that failed, until the status next changes to one it can be sent in;
	/// a change while that send ran counts, so the current status is checked at once.
	/// </summary>
	public void Hold(T item) {
		bool changed;
		lock (_gate) {
			if (_closed) return;
			Subscribe();
			_pending = item;
			changed = _changedWhileSending;
		}

		if (changed) TryDeliver(status.Status);
	}

	/// <inheritdoc/>
	public void Dispose() {
		lock (_gate) {
			_closed = true;
			_pending = null;
			Unsubscribe();
		}
	}

	private void OnChanged(SessionStatusChange change) {
		lock (_gate) _changedWhileSending |= _sending > 0;
		TryDeliver(change.Next);
	}

	// Status changes fire under the agent's locks and callers queue under their own, so the send never runs inline.
	private void TryDeliver(SessionStatus current) {
		if (!deliverOn.Contains(current)) {
			return;
		}

		_ = Task.Run(async () => {
			T pending;
			lock (_gate) {
				if (_pending is not { } owed || !deliverOn.Contains(status.Status)) {
					return;
				}

				pending = owed;
				_pending = null;
				_sending++;
				_changedWhileSending = false;
			}

			try {
				await send(pending).ConfigureAwait(false);
			} catch (Exception ex) {
				failed(pending, ex);
			} finally {
				lock (_gate) {
					_sending--;
					if (_pending is null && _sending == 0) Unsubscribe();
				}
			}
		});
	}

	private void Subscribe() {
		if (!_subscribed) status.Changed += OnChanged;
		_subscribed = true;
	}

	private void Unsubscribe() {
		if (_subscribed) status.Changed -= OnChanged;
		_subscribed = false;
	}
}
