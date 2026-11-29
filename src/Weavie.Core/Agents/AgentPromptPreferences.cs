using Weavie.Core.Configuration;

namespace Weavie.Core.Agents;

/// <summary>What the user's settings ask of an agent, said in the user's voice at the end of their prompt.</summary>
public static class AgentPromptPreferences {
	/// <summary>Asks for findings; without it agents don't call the tool.</summary>
	public const string PinAsk = "Pin what you find as you go. I read the pins, so don't repeat a pin in your reply; refer to it.";

	/// <summary>Describes the reader, and keeps brevity from cutting the work or the caveats.</summary>
	public const string AdhdReader = "I have ADHD. I lose the thread in long paragraphs and dense wording, so keep what you write to me brief and plain. "
		+ "Brief is about the words: do the work as thoroughly as you otherwise would, and still tell me the caveats and gaps.";

	/// <summary>The enabled sentences for one prompt, or null; <paramref name="pins"/> is false where the conversation shows no findings.</summary>
	public static string? Compose(SettingsStore settings, bool pins) {
		ArgumentNullException.ThrowIfNull(settings);
		string?[] asks = [
			pins && settings.RequireBool(AgentSettings.PinFindings) ? PinAsk : null,
			settings.RequireBool(AgentSettings.AdhdReader) ? AdhdReader : null,
		];
		return asks.OfType<string>().ToArray() is { Length: > 0 } enabled ? string.Join(" ", enabled) : null;
	}
}
