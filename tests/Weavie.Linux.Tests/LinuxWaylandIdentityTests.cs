using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using Weavie.Hosting.Desktop;
using Xunit;

namespace Weavie.Linux.Tests;

[SupportedOSPlatform("linux")]
public sealed class LinuxWaylandIdentityTests {
	[Fact]
	public async Task LinuxHost_PublishesTheDesktopAppIdToWayland() {
		const string appId = "io.github.kapps.weavie";
		using var root = new TempDirectory("weavie-wayland");
		string runtime = root.Combine("runtime");
		string dataHome = root.Combine("data");
		Directory.CreateDirectory(
			runtime,
			UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
		var output = new ConcurrentQueue<string>();
		Process? weston = null;
		Process? app = null;
		try {
			const string socketName = "wayland-weavie-test";
			var westonInfo = new ProcessStartInfo("weston") {
				RedirectStandardError = true,
				RedirectStandardOutput = true,
				UseShellExecute = false,
			};
			westonInfo.ArgumentList.Add("--backend=headless");
			westonInfo.ArgumentList.Add("--renderer=pixman");
			westonInfo.ArgumentList.Add("--shell=kiosk");
			westonInfo.ArgumentList.Add($"--socket={socketName}");
			westonInfo.ArgumentList.Add("--idle-time=0");
			westonInfo.ArgumentList.Add("--no-config");
			westonInfo.Environment["XDG_RUNTIME_DIR"] = runtime;
			weston = Start(westonInfo, output);
			await WaitForSocketAsync(Path.Combine(runtime, socketName), weston, output)
				.WaitAsync(TimeSpan.FromSeconds(10));
			await WaitForCompositorAsync(runtime, socketName, output)
				.WaitAsync(TimeSpan.FromSeconds(10));

			var appIdPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			var appInfo = new ProcessStartInfo("dbus-run-session") {
				RedirectStandardError = true,
				RedirectStandardOutput = true,
				UseShellExecute = false,
			};
			appInfo.ArgumentList.Add("--");
			appInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Weavie"));
			appInfo.Environment["XDG_RUNTIME_DIR"] = runtime;
			appInfo.Environment["TMPDIR"] = runtime;
			appInfo.Environment["XDG_DATA_HOME"] = dataHome;
			appInfo.Environment["WEAVIE_ROOT"] = root.Combine("weavie");
			appInfo.Environment["WAYLAND_DISPLAY"] = socketName;
			appInfo.Environment["GDK_BACKEND"] = "wayland";
			appInfo.Environment["WAYLAND_DEBUG"] = "client";
			app = Start(appInfo, output, line => {
				if (line.Contains($"set_app_id(\"{appId}\")", StringComparison.Ordinal)) {
					appIdPublished.TrySetResult();
				}
			});

			// On CI the app publishes its id in about a quarter of a second (441 boots, 2026-11-30), so 30s means
			// it hung; the failure lists every process and the app's output to show where.
			Task completed;
			try {
				completed = await Task.WhenAny(appIdPublished.Task, app.WaitForExitAsync())
					.WaitAsync(TimeSpan.FromSeconds(30));
			} catch (TimeoutException) {
				throw new TimeoutException(
					$"The Linux host published no Wayland app ID within 30s.\n{await ProcessesAsync()}\n{string.Join('\n', output)}");
			}
			Assert.True(
				ReferenceEquals(completed, appIdPublished.Task),
				$"The Linux host exited before publishing its Wayland app ID.\n{string.Join('\n', output)}");
			string desktopFile = appId + ".desktop";
			string bundledDesktopEntry = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, desktopFile));
			string expectedDesktopEntry = bundledDesktopEntry.Replace(
				"Exec=Weavie",
				$"Exec=\"{Path.Combine(AppContext.BaseDirectory, "Weavie")}\" %U",
				StringComparison.Ordinal);
			Assert.Equal(
				expectedDesktopEntry,
				File.ReadAllText(Path.Combine(dataHome, "applications", desktopFile)));
			Assert.Contains($"Icon={appId}", expectedDesktopEntry, StringComparison.Ordinal);
			Assert.Equal(
				File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "weavie.png")),
				File.ReadAllBytes(Path.Combine(
					dataHome, "icons", "hicolor", "512x512", "apps", appId + ".png")));
		} finally {
			await StopAsync(app);
			await StopAsync(weston);
			// The killed app leaves its socket behind, outside the folders this test owns.
			File.Delete(InstanceProtocol.PipeName(root.Combine("weavie"), "desktop"));
		}
	}

	private static Process Start(ProcessStartInfo info, ConcurrentQueue<string> output) =>
		Start(info, output, static _ => { });

	private static Process Start(
		ProcessStartInfo info,
		ConcurrentQueue<string> output,
		Action<string> inspect) {
		var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {info.FileName}.");
		process.ErrorDataReceived += (_, args) => Capture(args.Data, output, inspect);
		process.OutputDataReceived += (_, args) => Capture(args.Data, output, inspect);
		process.BeginErrorReadLine();
		process.BeginOutputReadLine();
		return process;
	}

	private static void Capture(string? line, ConcurrentQueue<string> output, Action<string> inspect) {
		if (line is null) {
			return;
		}

		output.Enqueue(line);
		inspect(line);
	}

	private static async Task WaitForSocketAsync(
		string path,
		Process weston,
		ConcurrentQueue<string> output) {
		while (!File.Exists(path)) {
			if (weston.HasExited) {
				await weston.WaitForExitAsync();
				throw new InvalidOperationException(
					$"Weston exited before creating its Wayland socket.\n{string.Join('\n', output)}");
			}

			await Task.Delay(20);
		}
	}

	private static async Task WaitForCompositorAsync(
		string runtime,
		string socketName,
		ConcurrentQueue<string> output) {
		var info = new ProcessStartInfo("wayland-info") {
			RedirectStandardError = true,
			RedirectStandardOutput = true,
			UseShellExecute = false,
		};
		info.Environment["XDG_RUNTIME_DIR"] = runtime;
		info.Environment["WAYLAND_DISPLAY"] = socketName;
		using var process = Start(info, output);
		await process.WaitForExitAsync();
		if (process.ExitCode != 0) {
			throw new InvalidOperationException(
				$"Wayland compositor handshake failed.\n{string.Join('\n', output)}");
		}
	}

	// What every process is doing, to show where a stalled boot waits.
	private static async Task<string> ProcessesAsync() {
		var info = new ProcessStartInfo("ps", "-eo pid,ppid,stat,wchan:32,etime,args --forest") {
			RedirectStandardOutput = true,
			UseShellExecute = false,
		};
		using var ps = Process.Start(info)!;
		string listing = await ps.StandardOutput.ReadToEndAsync();
		await ps.WaitForExitAsync();
		return listing;
	}

	private static async Task StopAsync(Process? process) {
		if (process is null) {
			return;
		}

		if (!process.HasExited) {
			process.Kill(entireProcessTree: true);
		}
		await process.WaitForExitAsync();
		process.Dispose();
	}
}
