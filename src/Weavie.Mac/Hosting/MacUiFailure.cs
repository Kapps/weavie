namespace Weavie.Mac.Hosting;

internal static class MacUiFailure {
	internal static void Report(Exception failure) {
		Console.Error.WriteLine(failure);
		Show("Weavie Internal Error", failure.ToString(), NSAlertStyle.Critical);
	}

	internal static void ShowUpdateError(string message) => Show("Weavie Desktop Update", message, NSAlertStyle.Warning);

	private static void Show(string title, string message, NSAlertStyle style) {
		using var alert = new NSAlert {
			AlertStyle = style,
			MessageText = title,
			InformativeText = message,
		};
		alert.RunModal();
	}
}
