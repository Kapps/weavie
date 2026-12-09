using Weavie.Core.Connectors;
using Weavie.Core.Inference;

namespace Weavie.Core.Usage;

/// <summary>The evidence returned by one model operation. An ambiguous ACP reading stays available for inspection.</summary>
public sealed record ModelReport(InferenceUsage? Tokens, ConnectorCost? Cost, string? Model, long? Requests) {
	/// <summary>The source may still revise this reading.</summary>
	public bool Provisional { get; init; }
}

/// <summary>The provider scope in which a report was measured.</summary>
public sealed record ModelSource(string Provider, string? Model, string Conversation, bool Attributable);

/// <summary>The causal owner of a model dispatch, captured before any work begins.</summary>
public sealed record UsageOwner(string? Run, int Visit) {
	/// <summary>Independent conversation or session work.</summary>
	public static UsageOwner Outside { get; } = new(null, 0);
}

/// <summary>One dispatched operation. Missing or interrupted evidence never counts as zero.</summary>
public sealed record ModelAttempt(string Id, UsageOwner Owner, string Activity, ModelSource Source, string State, ModelReport? Report);

/// <summary>Commits an operation to its originating session.</summary>
public interface IModelAccount {
	/// <summary>Saves the latest state of this attempt before publication.</summary>
	void Record(ModelAttempt attempt);

	/// <summary>Records an observed activity interval for its initiating visit.</summary>
	void Interval(UsageInterval interval);
}

/// <summary>Shared dispatch boundary for ACP prompts and direct model transports.</summary>
public sealed record ModelDispatch(IModelAccount Account, UsageOwner Owner, string Activity) {
	private static readonly AsyncLocal<ModelDispatch?> Context = new();
	private static readonly AsyncLocal<ForwardedProvider?> Forwarder = new();

	// A typed decision may delegate to inference, which can prompt ACP. Only its transport leaves carry usage.
	private sealed class ForwardedProvider(IModelAccount account) {
		public IModelAccount Account => account;
		public bool Delegated;
	}

	/// <summary>Runs a provider that either returns its own receipt or delegates to another metered transport.</summary>
	public Task<InferenceProviderResult> ThroughProviderAsync(string provider, Func<Task<InferenceProviderResult>> send) {
		var forwarded = new ForwardedProvider(Account);
		async Task<InferenceProviderResult> Forward() {
			var previous = Forwarder.Value;
			Forwarder.Value = forwarded;
			try { return await send().ConfigureAwait(false); } finally { Forwarder.Value = previous; }
		}
		return ExecuteAsync(new(provider, null, "", true), Forward,
			result => new(result.Usage, null, result.ModelId, result.Requests), () => forwarded.Delegated);
	}

	/// <summary>Work admitted outside a Weavie session, such as workspace setup.</summary>
	public static ModelDispatch Workspace { get; } = new(new WorkspaceAccount(), UsageOwner.Outside, "Workspace");

	/// <summary>The immutable caller carried through an asynchronous operation.</summary>
	public static ModelDispatch Caller => Context.Value ?? Workspace;

	/// <summary>Binds a transport-independent async call tree to its caller.</summary>
	public IDisposable Enter() {
		var previous = Context.Value;
		Context.Value = this;
		return new Restore(previous);
	}

	/// <summary>Admits work before it is sent and records its evidence even if its caller or visit has since closed.</summary>
	public Task<T> SendAsync<T>(ModelSource source, Func<Task<T>> send, Func<T, ModelReport?> read) =>
		ExecuteAsync(source, send, read, static () => false);

	private async Task<T> ExecuteAsync<T>(ModelSource source, Func<Task<T>> send, Func<T, ModelReport?> read, Func<bool> delegated) {
		if (Forwarder.Value is { } parent && ReferenceEquals(Account, parent.Account)) parent.Delegated = true;
		var attempt = new ModelAttempt(Guid.NewGuid().ToString("N"), Owner, Activity, source, "pending", null);
		Account.Record(attempt);
		T result;
		ModelReport? report;
		try {
			result = await send().ConfigureAwait(false);
			report = read(result);
		} catch {
			Account.Record(attempt with { State = delegated() ? "delegated" : "unresolved" });
			throw;
		}
		Account.Record(attempt with { State = delegated() ? "delegated" : report is null ? "control" : "settled", Report = delegated() ? null : report });
		return result;
	}

	private sealed class Restore(ModelDispatch? previous) : IDisposable {
		public void Dispose() => Context.Value = previous;
	}

	private sealed class WorkspaceAccount : IModelAccount {
		public void Record(ModelAttempt attempt) { }
		public void Interval(UsageInterval interval) { }
	}
}
