namespace Weavie.Core.Inference;

/// <summary>Raw token categories, with unknown values preserved. Total is explicit or derived at a reader with known semantics.</summary>
public sealed record InferenceUsage {
	internal static InferenceUsage Inclusive(long? input, long? output, long? cached) {
		input = input is >= 0 ? input : null;
		output = output is >= 0 ? output : null;
		cached = cached is >= 0 && !(cached > input) ? cached : null;
		return new() {
			InputTokens = input,
			OutputTokens = output,
			CachedInputTokens = cached,
			FreshInputTokens = input - cached,
			TotalTokens = input <= long.MaxValue - output ? input + output : null,
		};
	}

	/// <summary>All tokens in the reported scope.</summary>
	public long? TotalTokens { get; init; }

	/// <summary>Input as reported by this source.</summary>
	public long? InputTokens { get; init; }

	/// <summary>Cache reads.</summary>
	public long? CachedInputTokens { get; init; }

	/// <summary>Cache writes.</summary>
	public long? CachedWriteTokens { get; init; }

	/// <summary>Output as reported by this source.</summary>
	public long? OutputTokens { get; init; }

	/// <summary>Reasoning output.</summary>
	public long? ThoughtTokens { get; init; }

	/// <summary>Fresh input when the inclusion semantics establish it.</summary>
	public long? FreshInputTokens { get; init; }
}
