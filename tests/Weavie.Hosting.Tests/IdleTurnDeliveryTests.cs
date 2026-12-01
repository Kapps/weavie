using Weavie.Core.Agents;
using Weavie.Core.Sessions;
using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class IdleTurnDeliveryTests {
	[Fact]
	public async Task AHeldItem_IsSentAtTheNextStatusChangeItCanBeSentIn_NotBefore() {
		var status = new SessionStatusMachine();
		status.Observe(new AgentSessionStarted("startup"));
		var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var delivery = new IdleTurnDelivery<string>(status, new HashSet<SessionStatus> { SessionStatus.Idle }, _ => {
			sent.TrySetResult();
			return Task.CompletedTask;
		}, (_, _) => { });

		delivery.Hold("owed");
		await Task.Delay(200);
		Assert.False(sent.Task.IsCompleted);

		status.Observe(new AgentPromptSubmitted(null, "work"));
		status.Observe(new AgentSessionStarted("startup"));

		await sent.Task.WaitAsync(TimeSpan.FromSeconds(10));
	}

	[Fact]
	public async Task AFailedSend_IsRetriedAtOnce_WhenTheStatusChangedWhileItRan() {
		var status = new SessionStatusMachine();
		status.Observe(new AgentSessionStarted("startup"));
		var attempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var fail = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var retried = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		int sends = 0;
		IdleTurnDelivery<string>? delivery = null;
		delivery = new IdleTurnDelivery<string>(status, new HashSet<SessionStatus> { SessionStatus.Idle }, async _ => {
			if (Interlocked.Increment(ref sends) > 1) {
				retried.TrySetResult();
				return;
			}
			attempt.TrySetResult();
			await fail.Task;
			throw new InvalidOperationException("The agent was busy.");
		}, (item, _) => delivery!.Hold(item));
		using (delivery) {
			delivery.Queue("owed");
			await attempt.Task.WaitAsync(TimeSpan.FromSeconds(10));

			// The agent goes busy and idle again while the first send is still failing: that idle finds nothing pending.
			status.Observe(new AgentPromptSubmitted(null, "work"));
			status.Observe(new AgentSessionStarted("startup"));
			fail.TrySetResult();

			await retried.Task.WaitAsync(TimeSpan.FromSeconds(10));
		}
	}

	[Fact]
	public async Task AFailedSend_WaitsForTheNextStatusChange_WhenNoneCameWhileItRan() {
		var status = new SessionStatusMachine();
		status.Observe(new AgentSessionStarted("startup"));
		int sends = 0;
		IdleTurnDelivery<string>? delivery = null;
		delivery = new IdleTurnDelivery<string>(status, new HashSet<SessionStatus> { SessionStatus.Idle }, _ => {
			Interlocked.Increment(ref sends);
			return Task.FromException(new InvalidOperationException("The agent refused it."));
		}, (item, _) => delivery!.Hold(item));
		using (delivery) {
			delivery.Queue("owed");
			await Wait.UntilAsync(() => Volatile.Read(ref sends) == 1);
			await Task.Delay(200);
			Assert.Equal(1, Volatile.Read(ref sends));

			status.Observe(new AgentPromptSubmitted(null, "work"));
			status.Observe(new AgentSessionStarted("startup"));

			await Wait.UntilAsync(() => Volatile.Read(ref sends) == 2);
		}
	}
}
