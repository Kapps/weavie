using Weavie.Core.Configuration;

namespace Weavie.Core.Agents;

/// <summary>What the user's settings ask of an agent, said in the user's voice at the end of their prompt.</summary>
public static class AgentPromptPreferences {
	/// <summary>Asks for findings; without it agents don't call the tool.</summary>
	public const string PinAsk = "Pin what you find as you go. I read the pins, so don't repeat a pin in your reply; refer to it.";

	/// <summary>Describes the reader, and keeps brevity from cutting the work or the caveats.</summary>
	public const string AdhdReader = "I have ADHD. I lose the thread in long paragraphs and dense wording, so keep what you write to me brief and plain. "
		+ "Brief is about the words: do the work as thoroughly as you otherwise would, and still tell me the caveats and gaps.";

	/// <summary>Asks for a walkthrough of the code an agent is about to change, published once per task and updated after its edits.</summary>
	public const string WalkthroughAsk = "Before your first edit for a task, once you understand the code you are about to change, publish a walkthrough "
		+ "of how it works today; if you already published one for this task, don't publish another. When your edits are done, update it: "
		+ WalkthroughUpdate;

	/// <summary>What an update to a walkthrough does, as the ask and the walkthrough tools say it.</summary>
	public const string WalkthroughUpdate =
		"say what you changed, change every stop the change alters, including stops whose code you did not touch, "
		+ "record their code again against the edited files, and add stops for what you found while editing.";

	/// <summary>Splits the work between pins and the walkthrough when both are asked for.</summary>
	public const string PinsAndWalkthrough = "Pins are what you conclude; the walkthrough explains how the code works and refers to a pin rather than restating it.";

	/// <summary>
	/// The enabled sentences for one prompt, or null; <paramref name="primary"/> is false for a conversation that shows no
	/// blocks, which is asked for neither pins nor a walkthrough.
	/// </summary>
	public static string? Compose(SettingsStore settings, bool primary) {
		ArgumentNullException.ThrowIfNull(settings);
		bool pins = primary && settings.RequireBool(AgentSettings.PinFindings);
		bool walkthrough = primary && settings.RequireBool(AgentSettings.WalkthroughBeforeEditing);
		string?[] asks = [
			pins ? PinAsk : null,
			walkthrough ? WalkthroughAsk : null,
			pins && walkthrough ? PinsAndWalkthrough : null,
			settings.RequireBool(AgentSettings.AdhdReader) ? AdhdReader : null,
		];
		return asks.OfType<string>().ToArray() is { Length: > 0 } enabled ? string.Join(" ", enabled) : null;
	}
}
