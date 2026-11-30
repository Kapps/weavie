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
}
