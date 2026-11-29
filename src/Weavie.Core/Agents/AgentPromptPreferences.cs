using Weavie.Core.Configuration;

namespace Weavie.Core.Agents;

/// <summary>What the user's settings ask of an agent, said in the user's voice at the end of their prompt.</summary>
public static class AgentPromptPreferences {
	/// <summary>Asks for findings; without it agents don't call the tool.</summary>
	public const string PinAsk = "Pin what you find as you go. I read the pins, so don't repeat a pin in your reply; refer to it.";

	/// <summary>Describes the reader, and keeps brevity from cutting the work or the caveats.</summary>
	public const string AdhdReader = "I have ADHD. I lose the thread in long paragraphs and dense wording, so keep what you write to me brief and plain. "
		+ "Brief is about the words: do the work as thoroughly as you otherwise would, and still tell me the caveats and gaps.";

	/// <summary>Prefers what the pane draws to prose, in replies only, so a commit message or a PR body stays text.</summary>
	public const string Visuals = "In your replies to me, I prefer diagrams and tables to paragraphs of text where they fit.";

	/// <summary>Every sentence <see cref="Compose"/> can return.</summary>
	public static readonly IReadOnlyList<string> Sentences = [PinAsk, Visuals, AdhdReader];

	/// <summary>
	/// The enabled sentences for one prompt as their own paragraph, since an agent reads a prompt's text blocks as one run, or null;
	/// <paramref name="pins"/> is false where the conversation shows no findings.
	/// </summary>
	public static string? Compose(SettingsStore settings, bool pins) {
		ArgumentNullException.ThrowIfNull(settings);
		string?[] asks = [
			pins && settings.RequireBool(AgentSettings.PinFindings) ? PinAsk : null,
			settings.RequireBool(AgentSettings.PreferVisuals) ? Visuals : null,
			settings.RequireBool(AgentSettings.AdhdReader) ? AdhdReader : null,
		];
		return asks.OfType<string>().ToArray() is { Length: > 0 } enabled ? $"\n\n{string.Join(" ", enabled)}\n\n" : null;
	}
}
