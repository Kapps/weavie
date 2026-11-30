using System.Runtime.Versioning;
using Xunit;

namespace Weavie.Linux.Tests;

// TEMPORARY: repeats the Wayland boot to catch its rare CI hang. Remove before merging.
[SupportedOSPlatform("linux")]
public sealed class LinuxWaylandRepeatTests {
	[Fact]
	public async Task LinuxHost_PublishesItsAppId_FortyTimesInARow() {
		for (int run = 0; run < 40; run++) {
			await new LinuxWaylandIdentityTests().LinuxHost_PublishesTheDesktopAppIdToWayland();
		}
	}
}
