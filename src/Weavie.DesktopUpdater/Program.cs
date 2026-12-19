using Weavie.Hosting.Desktop;

try {
	if (args is not [var pipe] || Environment.ProcessPath is not { } executable) {
		throw new InvalidDataException("The desktop updater requires exactly one private handoff pipe.");
	}
	using var install = await DesktopInstallHandoff.ReceiveAsync(pipe, executable, CancellationToken.None);
	return 0;
} catch (Exception ex) {
	Console.Error.WriteLine(ex.Message);
	return 1;
}
