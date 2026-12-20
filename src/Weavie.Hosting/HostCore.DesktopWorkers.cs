using System.Text.Json;
using Weavie.Hosting.Desktop;
using Weavie.Hosting.Messaging;

namespace Weavie.Hosting;

public sealed partial class HostCore {
	private void WireDesktopWorkerMessages(DesktopWorkerObservations.Window workers) {
		const string feature = "desktopWorkers", observation = "observe";
		_messages.Host.Feature(feature).HandleOwned(observation, MessageActivity.ActionFailed("Recording a remote worker catalog"),
			WireJson.Default.DesktopWorkerReport, page => page.Transport == WebPeer.Native && page.Home is { Device: null },
			(report, _, _) => {
				DesktopWorkerObservations.Validate(report);
				workers.Flush();
				return Task.CompletedTask;
			});
		_messages.Host.Received += (_, envelope) => {
			if (envelope.Kind == MessageKind.Event && envelope.Feature == feature && envelope.Name == observation) {
				try {
					if (envelope.Payload.Deserialize(WireJson.Default.DesktopWorkerReport) is { } report) {
						workers.Admit(report);
					}
				} catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException) {
					// The handler reports malformed facts without putting them in the quit snapshot.
				}
			}
		};
	}
}
