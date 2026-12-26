using System.Text.Json.Serialization;

namespace Weavie.Core.Editor;

/// <summary>A position within an opened file. The editor resolves a fragment against its live document.</summary>
[method: JsonConstructor]
public readonly record struct FileOpenTarget(
	int? Line,
	[property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Fragment) {
	/// <summary>The one-based source line for a numeric reveal.</summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? Line { get; } = Line is { } value ? Math.Max(1, value) : null;

	/// <summary>The one-based column on <see cref="Line"/>; the line's start when null.</summary>
	[JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
	public int? Column { get; init; }
}
