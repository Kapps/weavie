using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Weavie.Runner.Tests;

public sealed class HeadlessLauncherTests {
	private const string Loopback = "127.0.0.1";

	private static WorkspaceBackend Backend(string? folder) => new() { WorkspaceRoot = folder, Port = 8701, Token = "token" };

	[Theory]
	[InlineData("Weavie.Headless", false)]
	[InlineData("Weavie.Headless.exe", false)]
	[InlineData("Weavie.Headless.dll", true)]
	[InlineData("Weavie.Headless.DLL", true)]
	public void LaunchesExecutablesDirectlyAndDllsThroughDotnet(string name, bool isDll) {
		string worker = Path.Combine("worker with spaces", name);
		var launcher = new HeadlessLauncher(() => worker, () => "http://127.0.0.1:8800", null);
		var info = launcher.BuildStartInfo(Backend("/tmp/workspace"));

		Assert.Equal(isDll ? "dotnet" : worker, info.FileName);
		Assert.Equal(new[] {
			"--remote", "--port", "8701", "--bind", Loopback, "--workspace", "/tmp/workspace",
			"--runner", "http://127.0.0.1:8800", "--token", "token", "--spawn-contract", RunnerIdentity.SpawnContract.ToString(),
		}, isDll ? info.ArgumentList.Skip(1) : info.ArgumentList);
		if (isDll) {
			Assert.Equal(worker, info.ArgumentList[0]);
		}
	}

	[Fact]
	public void TheHomeScreensWorkerGetsNoWorkspace() {
		var info = UpdateFixture.Launcher().BuildStartInfo(Backend(null));

		Assert.DoesNotContain("--workspace", info.ArgumentList);
	}

	// kapps/weavie#461: a worker handed a port another listener already held never came up, and every relaunch retried
	// that same doomed port. One that died for its own reasons finds its port free, and keeps it.
	[Fact]
	public void PortIsFree_TracksWhetherAListenerHoldsThePort() {
		int port = BackendManager.AllocatePort();
		Assert.True(HeadlessLauncher.PortIsFree(port));

		var listener = new TcpListener(IPAddress.Parse(Loopback), port);
		listener.Start();
		try {
			Assert.False(HeadlessLauncher.PortIsFree(port));
		} finally {
			listener.Stop();
		}

		// Released again: a repick must not fire on a port whose listener has gone away.
		Assert.True(HeadlessLauncher.PortIsFree(port));
	}
}
