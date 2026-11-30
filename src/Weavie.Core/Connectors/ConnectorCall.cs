using System.Text.Json;
using Weavie.Core.Inference;

namespace Weavie.Core.Connectors;

/// <summary>One connector tool call: the tool as the helper agent names it, its input, and the caller's deadline.</summary>
/// <param name="Tool">The tool's full name, e.g. <c>mcp__claude_ai_Claude_Docs__guide</c>.</param>
/// <param name="Arguments">The tool's input, passed as given.</param>
/// <param name="TimeLimit">The deadline for the whole call: building, connecting and the turn.</param>
public sealed record ConnectorCallRequest(string Tool, JsonElement Arguments, TimeSpan TimeLimit);

/// <summary>A cost an agent reported.</summary>
/// <param name="Amount">The amount.</param>
/// <param name="Currency">Its currency, e.g. <c>USD</c>.</param>
public sealed record ConnectorCost(decimal Amount, string Currency);

/// <summary>What one helper turn spent.</summary>
/// <param name="Tokens">The turn's token counts.</param>
/// <param name="Cost">The turn's cost, or null for an agent that reports none.</param>
/// <param name="Model">The model the turn ran on.</param>
public sealed record ConnectorUsage(InferenceUsage Tokens, ConnectorCost? Cost, string Model);

/// <summary>How one connector call ended.</summary>
public abstract record ConnectorCallOutcome {
	/// <summary>What the call's turn spent; null when it ran no turn or the spend is unknown.</summary>
	public required ConnectorUsage? Usage { get; init; }

	/// <summary>Whether the call built the helper or was the tool's first call in it.</summary>
	public required bool Cold { get; init; }

	/// <summary>The provider that served the call.</summary>
	public string Provider { get; init; } = "";

	/// <summary>How long the call took.</summary>
	public TimeSpan Elapsed { get; init; }
}

/// <summary>The tool's own result.</summary>
public sealed record ConnectorCallSuccess : ConnectorCallOutcome {
	/// <summary>The tool's text content, joined.</summary>
	public required string Result { get; init; }

	/// <summary>How many non-text content items the tool returned beside its text.</summary>
	public required int OtherContent { get; init; }
}

/// <summary>A call that did not return the tool's result; <see cref="Detail"/> is for the caller.</summary>
public sealed record ConnectorCallFailure : ConnectorCallOutcome {
	/// <summary>Why, in the words the caller sees.</summary>
	public required string Detail { get; init; }
}

/// <summary>Where a connector is in connecting.</summary>
public enum ConnectorState {
	/// <summary>Connected; its tools can be called.</summary>
	Connected,

	/// <summary>Still connecting.</summary>
	Connecting,

	/// <summary>Needs the user to sign in.</summary>
	NeedsAuthentication,

	/// <summary>Failed to connect.</summary>
	Failed,

	/// <summary>Turned off by the user.</summary>
	Disabled,
}

/// <summary>One connector the helper agent reports, read with no model.</summary>
/// <param name="Name">The connector's display name.</param>
/// <param name="State">Where it is in connecting.</param>
/// <param name="Detail">The agent's note: an error, or how many tools it serves; empty when none.</param>
/// <param name="ToolPrefix">The prefix every one of its tool names starts with.</param>
public sealed record ConnectorServer(string Name, ConnectorState State, string Detail, string ToolPrefix);

/// <summary>A connector request Weavie refuses before any turn; the message is for the caller.</summary>
public sealed class ConnectorException(string message) : Exception(message);
