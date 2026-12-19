using Weavie.Hosting.Desktop;

try {
	if (args is not [var pipe] || Environment.ProcessPath is not { } executable) {
		throw new InvalidDataException("The desktop updater requires exactly one private handoff pipe.");
	}
	using var install = await DesktopInstallHandoff.ReceiveAsync(pipe, executable, CancellationToken.None);
	var outcome = new DesktopReplacementInstaller().Apply(install);
	if (outcome.Detail is { } detail) {
		Console.Error.WriteLine(detail);
	}
	return outcome.State == DesktopInstallState.AwaitingStartup ? 0 : 1;
} catch (Exception ex) {
	Console.Error.WriteLine(ex.Message);
	return 1;
}
