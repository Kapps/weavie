using System.Text.Json;
using System.Text.Json.Serialization;

namespace Weavie.Scripts;

/// <summary>A session's armed scripts and the wakes not yet delivered to its agent.</summary>
/// <param name="Scripts">Every script, live or ended, in arming order.</param>
/// <param name="PendingWakes">Wakes queued and not yet sent.</param>
public sealed partial record ArmedScriptsDocument(IReadOnlyList<ArmedScript> Scripts, IReadOnlyList<ScriptWake> PendingWakes) {
	/// <summary>No scripts and no wakes.</summary>
	public static ArmedScriptsDocument Empty { get; } = new([], []);

	/// <summary>The document <paramref name="text"/> holds; throws <see cref="JsonException"/> when it isn't one.</summary>
	public static ArmedScriptsDocument Read(string text) =>
		JsonSerializer.Deserialize(text, ArmedScriptJson.Default.ArmedScriptsDocument) ?? throw new JsonException("The armed scripts document is empty.");

	/// <summary>The persisted text of this document.</summary>
	public string Write() => JsonSerializer.Serialize(this, ArmedScriptJson.Default.ArmedScriptsDocument);

	[JsonSourceGenerationOptions(
		WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
		RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true)]
	[JsonSerializable(typeof(ArmedScriptsDocument))]
	private sealed partial class ArmedScriptJson : JsonSerializerContext;
}

/// <summary>Where a session's armed scripts are saved; the owner chooses the medium.</summary>
public interface IArmedScriptStore {
	/// <summary>The saved document.</summary>
	ArmedScriptsDocument Document { get; }

	/// <summary>Why the saved document could not be read, when it couldn't.</summary>
	string? LoadFailure { get; }

	/// <summary>Saves <paramref name="document"/>; throws <see cref="ScriptException"/> when it can't be saved.</summary>
	void Save(ArmedScriptsDocument document);
}
