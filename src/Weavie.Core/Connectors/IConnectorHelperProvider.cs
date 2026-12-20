using Weavie.Core.Agents;
using Weavie.Core.Inference;

namespace Weavie.Core.Connectors;

/// <summary>An agent provider that can run connector calls through a helper agent of its own.</summary>
public interface IConnectorHelperProvider : IAgentProvider {
	/// <summary>
	/// Creates a helper that runs <paramref name="profile"/> in <paramref name="folder"/>, timing its deadlines with
	/// <paramref name="time"/>; it starts on its first call.
	/// </summary>
	IConnectorHelper OpenConnectorHelper(InferenceProviderProfile profile, string folder, TimeProvider time);
}

/// <summary>One warm helper agent; calls run in parallel and every non-cancellation failure is a value.</summary>
public interface IConnectorHelper : IAsyncDisposable {
	/// <summary>Whether the helper can take no more calls: it failed to start, or its process exited.</summary>
	bool Failed { get; }

	/// <summary>How long the agent keeps its prompt cache; null until the helper has started.</summary>
	TimeSpan? CacheLifetime { get; }

	/// <summary>Runs one call to the caller's deadline; throws only when <paramref name="ct"/> is cancelled.</summary>
	Task<ConnectorCallOutcome> CallAsync(ConnectorCallRequest request, CancellationToken ct);

	/// <summary>
	/// The connectors the agent reports, read with no model by <paramref name="timeLimit"/>; throws
	/// <see cref="ConnectorException"/> when it can't.
	/// </summary>
	Task<IReadOnlyList<ConnectorServer>> ListAsync(TimeSpan timeLimit, CancellationToken ct);
}
