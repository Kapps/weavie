using System.Text.Json.Serialization;

namespace Weavie.Core.Agents;

/// <summary>Who sent one structured-agent turn.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(User), "user")]
[JsonDerivedType(typeof(Session), "session")]
[JsonDerivedType(typeof(Script), "script")]
[JsonDerivedType(typeof(Workflow), "workflow")]
public abstract record AgentTurnOrigin {
	private AgentTurnOrigin() { }

	/// <summary>The user typed it.</summary>
	public sealed record User : AgentTurnOrigin;

	/// <summary>The agent of the Weavie session <paramref name="Id"/>, titled <paramref name="Title"/>, sent it.</summary>
	public sealed record Session(string Id, string Title) : AgentTurnOrigin;

	/// <summary>The session's own armed scripts named <paramref name="Names"/> woke the agent with it.</summary>
	public sealed record Script(IReadOnlyList<string> Names) : AgentTurnOrigin {
		/// <summary>The script names as one line.</summary>
		[JsonIgnore]
		public string Label => string.Join(", ", Names);
	}

	/// <summary>
	/// Workflow run <paramref name="Run"/> sent it for visit <paramref name="Visit"/> (0 for none), as its
	/// <paramref name="Purpose"/>: stage, revise, question, summary, or notice.
	/// </summary>
	public sealed record Workflow(string Run, int Visit, string Purpose) : AgentTurnOrigin;

	/// <summary>The origin a pane row or transcript entry records: null for a prompt the user typed.</summary>
	[JsonIgnore]
	public AgentTurnOrigin? Recorded => this is User ? null : this;
}
