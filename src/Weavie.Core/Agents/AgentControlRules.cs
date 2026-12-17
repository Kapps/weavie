namespace Weavie.Core.Agents;

/// <summary>What Weavie knows about a provider's controls from the ACP category and option shape, never from an agent's name.</summary>
public static class AgentControlRules {
	private const string ModelCategory = "model";
	private const string ModeCategory = "mode";
	private const string CollaborationCategory = "collaboration_mode";
	private const string SpeedCategory = "speed";
	private const string PlanOption = "plan";

	/// <summary>The model axis, or <see langword="null"/> when the agent advertises none.</summary>
	public static AgentControlAxis? ModelAxis(IEnumerable<AgentControlAxis> axes) {
		ArgumentNullException.ThrowIfNull(axes);
		return axes.FirstOrDefault(axis => axis.Category == ModelCategory);
	}

	/// <summary>Whether <paramref name="axis"/> is the control that enters and leaves plan mode.</summary>
	public static bool IsPlanControl(AgentControlAxis axis) {
		ArgumentNullException.ThrowIfNull(axis);
		return (axis.Id is ModeCategory or CollaborationCategory || axis.Category is ModeCategory or CollaborationCategory)
			&& axis.Options.Any(option => option.Id == PlanOption) && axis.Options.Any(option => option.Id != PlanOption);
	}

	/// <summary>Whether <paramref name="axis"/> sits on its plan option.</summary>
	public static bool Planning(AgentControlAxis axis) => IsPlanControl(axis) && axis.Value == PlanOption;

	/// <summary>Whether <paramref name="axis"/> is the provider's fast-mode switch: ACP's <c>speed</c> kind, or the id agents gave it before that kind existed.</summary>
	public static bool IsFast(AgentControlAxis axis) {
		ArgumentNullException.ThrowIfNull(axis);
		return (axis.Category == SpeedCategory || axis.Id is "fast" or "fast-mode") && IsSwitch(axis);
	}

	/// <summary>Whether <paramref name="axis"/> is an on/off switch: a boolean, or a choice between the agent's own off and on.</summary>
	public static bool IsSwitch(AgentControlAxis axis) {
		ArgumentNullException.ThrowIfNull(axis);
		return axis.Kind == "boolean"
			|| (axis.Options.Count == 2 && axis.Options.All(option => IsOff(option.Id) || IsOn(option.Id)) && axis.Options.Any(option => IsOn(option.Id)));
	}

	/// <summary>Whether <paramref name="value"/> is the on side of the switch <paramref name="axis"/>.</summary>
	public static bool On(AgentControlAxis axis, string value) => IsSwitch(axis) && IsOn(value);

	private static bool IsOn(string id) => id is "on" or "true";

	private static bool IsOff(string id) => id is "off" or "false";

	/// <summary>Access controls a model default must never change, including providers with separate approval and sandbox selectors.</summary>
	public static bool Permission(AgentControlAxis axis) {
		ArgumentNullException.ThrowIfNull(axis);
		return axis.Id is ModeCategory or "approval" or "approvalPolicy" or "sandbox"
			|| axis.Category is ModeCategory or "approval" or "sandbox";
	}

	/// <summary>Whether a model preset can include this control without changing access.</summary>
	public static bool ModelSetting(AgentControlAxis axis) => RoleSettable(axis) && !Permission(axis);

	/// <summary>Whether a role or a workflow stage may set <paramref name="axis"/>: all but the permission and plan controls.</summary>
	public static bool RoleSettable(AgentControlAxis axis) {
		ArgumentNullException.ThrowIfNull(axis);
		return axis.Category != ModeCategory && !IsPlanControl(axis)
			&& !(axis.Value == PlanOption && (axis.Id == CollaborationCategory || axis.Category == CollaborationCategory));
	}
}
