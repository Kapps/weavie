using Xunit;

namespace Weavie.Hosting.Tests;

public sealed class WindowFeatureDisposalTests {
	[Fact]
	public async Task PushWindowStateAfterCoreDisposalIsIgnored() {
		var host = await TestHost.StartAsync();
		await host.DisposeAsync();

		var exception = Record.Exception(() => host.Core.PushWindowState(true, true));

		Assert.Null(exception);
	}
}
