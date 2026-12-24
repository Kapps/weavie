using Weavie.Core.Configuration;

namespace Weavie.Hosting.Desktop.Updates;

// Installing: the user's choices, the restart they confirm, and the replacement as the process exits.
public sealed partial class DesktopUpdater {
	// Held to unpack or replace, so preparing a restart and installing on exit never overlap.
	private readonly Lock _installing = new();
	private DesktopRelease? _restarting;

	/// <summary>Chooses whether the next quit installs the downloaded update; it asks for one install, then expires.</summary>
	internal void InstallOnQuit(bool on) {
		lock (_gate) {
			if (on && _ready is null) {
				throw new InvalidOperationException("No update is ready to install.");
			}

			_install.OnQuit = on;
			_state = _state with { OnQuit = on };
		}

		Changed?.Invoke();
	}

	/// <summary>
	/// Restarts into the downloaded update, unless the target or what the restart would end is no longer what the user
	/// accepted: then nothing happens and the current list comes back.
	/// </summary>
	internal async Task<RestartReview> RestartAsync(RestartRequest request) {
		var (release, review) = Review(request);
		if (!review.Restarting) {
			return review;
		}

		if (State.Work == UpdateWork.Preparing) {
			throw new InvalidOperationException("Weavie is already getting ready to restart.");
		}

		var ct = Begin(UpdateWork.Preparing);
		return await Task.Run(() => Prepare(release, request, ct)).ConfigureAwait(false);
	}

	// Unpacks the update while everything still runs, then quits if the user's answer still holds.
	private RestartReview Prepare(DesktopRelease release, RestartRequest request, CancellationToken ct) {
		lock (_installing) {
			try {
				if (!_install.TryClaim()) {
					throw new InvalidOperationException("Weavie is also open in another window started from this copy. Close it, then restart.");
				}

				_install.Unpack(release);
				var (target, review) = Review(request);
				Action? quit;
				lock (_gate) {
					bool accepted = review.Restarting && target == release && !ct.IsCancellationRequested;
					// Any window can quit the app; the one that asked may have closed since.
					quit = accepted ? _windows.FirstOrDefault()?.Quit : null;
				}

				if (quit is null) {
					return review with { Restarting = false };
				}

				quit();
				_restarting = release;
				return review;
			} catch (Exception ex) {
				// A download that was damaged or removed since it was checked has to be fetched again.
				bool intact = _install.HasArchive(release);
				Set(ct, state => {
					_ready = intact ? _ready : null;
					return state with { Ready = _ready?.Name, Failure = ex.Message };
				});
				throw;
			} finally {
				if (_restarting is null) {
					_install.Share();
					Set(ct, state => state with { Work = UpdateWork.Idle });
				}
			}
		}
	}

	/// <inheritdoc/>
	public void InstallOnExit() {
		_lifetime.Cancel();
		lock (_installing) {
			bool chosen = _install.OnQuit;
			var release = _restarting ?? (State.Mode == UpdateSettings.Always || chosen ? _ready : null);
			// While another process runs from this copy, the install and the choice wait for that one to quit.
			if ((release is null && !chosen) || (_restarting is null && !_install.TryClaim())) {
				return;
			}

			if (release is null) {
				_install.OnQuit = false;
				return;
			}

			UpdateOutcome outcome;
			try {
				if (_restarting is null) {
					_install.Unpack(release);
				}

				_install.Replace();
				outcome = new UpdateOutcome(true, $"Weavie updated to {release.Name}.");
			} catch (Exception ex) {
				outcome = new UpdateOutcome(false, $"Weavie couldn't install {release.Name}: {ex.Message}");
			}

			Console.WriteLine($"[updates] {outcome.Message}");
			_install.OnQuit = false;
			_install.Record(outcome);
			_install.Dispose();
			if (_restarting is not null) {
				_allowSuccessor();
				_install.Relaunch([]);
			}
		}
	}

	private (DesktopRelease Release, RestartReview Review) Review(RestartRequest request) {
		DesktopRelease release;
		Func<IReadOnlyList<RestartRisk>>[] windows;
		lock (_gate) {
			release = _ready ?? throw new InvalidOperationException("No update is ready to install.");
			windows = [.. _windows.Select(window => window.Risks)];
		}

		RestartRisk[] risks = [.. windows.SelectMany(window => window())];
		bool accepted = request.Build == release.Build && !risks.Except(request.Accepted).Any();
		return (release, new RestartReview(accepted, release.Name, risks));
	}
}
