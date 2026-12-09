using System.Text.Json;
using System.Text.Json.Nodes;
using Weavie.Core.Agents;
using static Weavie.AgentClientProtocol.AcpJson;

namespace Weavie.AgentClientProtocol;

internal static class AcpConfigurationOptions {
	public static IReadOnlyList<AgentControlAxis> ReadIfPresent(JsonElement owner) {
		if (!owner.TryGetProperty("configOptions", out var options) || options.ValueKind == JsonValueKind.Null) {
			return [];
		}
		if (options.ValueKind != JsonValueKind.Array) {
			throw new AcpProtocolException("ACP configOptions must be an array when present.");
		}
		return Read(options);
	}

	public static IReadOnlyList<AgentControlAxis> ReadRequired(JsonElement owner, string missingMessage) {
		if (!owner.TryGetProperty("configOptions", out var options) || options.ValueKind != JsonValueKind.Array) {
			throw new AcpProtocolException(missingMessage);
		}
		return Read(options);
	}

	public static JsonObject SetParameters(AgentControlAxis control, string value) {
		if (control.Options.All(option => option.Id != value)) {
			throw new AcpProtocolException(
				$"ACP no longer advertises '{value}' for the '{control.Id}' control.");
		}
		return control.Kind switch {
			"select" => new JsonObject { ["configId"] = control.Id, ["value"] = value },
			"boolean" when bool.TryParse(value, out bool boolean) =>
				new JsonObject { ["configId"] = control.Id, ["type"] = "boolean", ["value"] = boolean },
			"boolean" => throw new AcpProtocolException($"'{value}' is not a boolean ACP configuration value."),
			_ => throw new AcpProtocolException($"Unsupported ACP config option type '{control.Kind}'."),
		};
	}

	/// <summary>The mode axis of an agent that offers modes only through the legacy <c>modes</c> block.</summary>
	public static AgentControlAxis LegacyMode(JsonElement modes) {
		string current = RequiredString(modes, "currentModeId", "session mode state");
		if (!modes.TryGetProperty("availableModes", out var available) || available.ValueKind != JsonValueKind.Array) {
			throw new AcpProtocolException("The ACP session mode state is missing availableModes.");
		}
		var options = available.EnumerateArray().Select(mode => new AgentControlOption {
			Id = RequiredString(mode, "id", "session mode"),
			Label = RequiredString(mode, "name", "session mode"),
			Description = OptionalString(mode, "description"),
		}).ToArray();
		if (options.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != options.Length) {
			throw new AcpProtocolException("ACP session modes repeat an id.");
		}
		if (options.All(option => option.Id != current)) {
			throw new AcpProtocolException($"ACP session modes omit currentModeId '{current}'.");
		}
		return new AgentControlAxis {
			Id = "mode",
			Label = "Mode",
			Category = "mode",
			Kind = "select",
			Value = current,
			ValueLabel = options.FirstOrDefault(option => option.Id == current)?.Label ?? current,
			Options = options,
		};
	}

	/// <summary>Why <paramref name="agent"/> can't set <paramref name="axis"/> to <paramref name="value"/>, or <see langword="null"/> when it advertises both.</summary>
	public static string? Unadvertised(string agent, IEnumerable<AgentControlAxis> controls, string axis, string value) =>
		controls.FirstOrDefault(control => control.Id == axis) is not { } control
			? $"{agent} doesn't advertise the '{axis}' control; it advertises {string.Join(", ", controls.Select(c => c.Id))}."
			: control.Options.All(option => option.Id != value)
				? $"{agent} doesn't advertise '{value}' for the '{axis}' control; it advertises "
					+ $"{string.Join(", ", control.Options.Select(option => option.Id))}."
				: null;

	private static IReadOnlyList<AgentControlAxis> Read(JsonElement options) {
		var result = new List<AgentControlAxis>();
		foreach (var option in options.EnumerateArray()) {
			string id = RequiredString(option, "id", "session config option");
			if (result.Any(control => control.Id == id)) {
				throw new AcpProtocolException($"ACP repeated session config option '{id}'.");
			}
			string kind = RequiredString(option, "type", "session config option");
			string value;
			IReadOnlyList<AgentControlOption> values;
			if (kind == "boolean") {
				if (!option.TryGetProperty("currentValue", out var current)
					|| current.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) {
					throw new AcpProtocolException($"Boolean ACP config option '{id}' has no boolean currentValue.");
				}
				value = current.GetBoolean().ToString().ToLowerInvariant();
				values = [
					new AgentControlOption { Id = "true", Label = "On" },
					new AgentControlOption { Id = "false", Label = "Off" },
				];
			} else if (kind == "select") {
				value = RequiredString(option, "currentValue", "session config option");
				if (!option.TryGetProperty("options", out var choices) || choices.ValueKind != JsonValueKind.Array) {
					throw new AcpProtocolException($"Select ACP config option '{id}' has no options.");
				}
				values = ReadSelectOptions(id, choices);
				if (values.All(choice => choice.Id != value)) {
					throw new AcpProtocolException(
						$"Select ACP config option '{id}' has unadvertised currentValue '{value}'.");
				}
			} else {
				throw new AcpProtocolException($"Unsupported ACP config option type '{kind}'.");
			}
			result.Add(new AgentControlAxis {
				Id = id,
				Label = RequiredString(option, "name", "session config option"),
				Description = OptionalString(option, "description"),
				Category = OptionalString(option, "category"),
				Kind = kind,
				Value = value,
				ValueLabel = values.FirstOrDefault(choice => choice.Id == value)?.Label ?? value,
				Options = values,
			});
		}
		return result;
	}

	private static IReadOnlyList<AgentControlOption> ReadSelectOptions(string configId, JsonElement choices) {
		var entries = choices.EnumerateArray().ToArray();
		bool grouped = entries.Length > 0 && entries.All(choice => choice.TryGetProperty("options", out _));
		if (!grouped && entries.Any(choice => choice.TryGetProperty("options", out _))) {
			throw new AcpProtocolException($"Select ACP config option '{configId}' mixes grouped and flat values.");
		}
		var values = grouped
			? entries.SelectMany(group => {
				RequiredString(group, "group", "session config group");
				string name = RequiredString(group, "name", "session config group");
				if (!group.TryGetProperty("options", out var options) || options.ValueKind != JsonValueKind.Array) {
					throw new AcpProtocolException($"Select ACP config group '{name}' has no options.");
				}
				return options.EnumerateArray().Select(choice => SelectOption(choice, name));
			})
			: entries.Select(choice => SelectOption(choice, null));
		var result = values.ToArray();
		if (result.Select(option => option.Id).Distinct(StringComparer.Ordinal).Count() != result.Length) {
			throw new AcpProtocolException($"Select ACP config option '{configId}' repeats a value id.");
		}
		return result;
	}

	private static AgentControlOption SelectOption(JsonElement choice, string? group) => new() {
		Id = RequiredString(choice, "value", "session config value"),
		Label = RequiredString(choice, "name", "session config value"),
		Description = OptionalString(choice, "description"),
		Group = group,
	};
}
