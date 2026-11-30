namespace Weavie.Core.Scripts;

/// <summary>The session that owns a set of armed scripts.</summary>
public interface IScriptHost {
	/// <summary>The primary conversation's current turn, which a script armed now records as its arming turn.</summary>
	long CurrentTurnId();

	/// <summary>Tells the session a wake is saved and waiting; it sends the saved wakes when the agent can take a turn.</summary>
	void QueueWake(ScriptWake wake);

	/// <summary>Shows the user <paramref name="text"/> in the session.</summary>
	void Notify(string text);
}
