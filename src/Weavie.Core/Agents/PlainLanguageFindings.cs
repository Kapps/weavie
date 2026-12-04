using System.Text.Json;
using Weavie.Core.Commands;
using Weavie.Core.Configuration;

namespace Weavie.Core.Agents;

/// <summary>The Turn on behind the plain-language tip: agents give each finding in plain spoken sentences.</summary>
public static class PlainLanguageFindings {
	/// <summary>Turns <see cref="AgentSettings.PlainLanguageFindings"/> on in <paramref name="settings"/>, the machine's own.</summary>
	public static CommandResult Enable(SettingsStore settings) {
		ArgumentNullException.ThrowIfNull(settings);
		string? shadow = settings.Set(AgentSettings.PlainLanguageFindings, JsonSerializer.SerializeToElement(true, CoreJson.Default.Boolean)).ShadowedByEnv;
		return shadow is null
			? CommandResult.Success("Agents give findings in plain language in sessions started from now on.")
			: CommandResult.Failure($"Saved, but {shadow} overrides {AgentSettings.PlainLanguageFindings}.");
	}
}
