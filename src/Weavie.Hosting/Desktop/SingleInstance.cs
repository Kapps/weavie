using System.Diagnostics;

namespace Weavie.Hosting.Desktop;

/// <summary>What a launch turned out to be.</summary>
public enum LaunchRole {
	/// <summary>This process is the running app.</summary>
	App,

	/// <summary>The running app took what the launch was asked to open, so this process has nothing left to do.</summary>
	HandedOver,

	/// <summary>Another process is the running app, and it doesn't answer or doesn't finish quitting.</summary>
	Unanswered,
}

/// <summary>Keeps an app to one process: a launch either becomes that process or hands itself over to it.</summary>
public static class SingleInstance {
	private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(100);

	/// <summary>
	/// Claims the app through <paramref name="server"/>, or makes the <paramref name="offer"/> to the process that has it.
	/// A process that declines is quitting, so the launch waits up to <paramref name="quitLimit"/> for it to finish and
	/// takes its place.
	/// </summary>
	public static async Task<LaunchRole> EnterAsync(
		InstanceServer server, Func<Task<HandoffReply?>> offer, TimeSpan quitLimit, CancellationToken ct) {
		ArgumentNullException.ThrowIfNull(server);
		ArgumentNullException.ThrowIfNull(offer);
		long started = Stopwatch.GetTimestamp();
		bool unanswered = false;
		while (!server.TryStart() && server.HeldElsewhere) {
			var reply = await offer().ConfigureAwait(false);
			if (reply is { Accepted: true }) {
				return LaunchRole.HandedOver;
			}

			// One missing answer can be a process that exited in between; the next claim settles that.
			if ((reply is null && unanswered) || Stopwatch.GetElapsedTime(started) > quitLimit) {
				return LaunchRole.Unanswered;
			}

			unanswered = reply is null;
			await Task.Delay(RetryInterval, ct).ConfigureAwait(false);
		}

		return LaunchRole.App;
	}
}
