namespace Weavie.Scripts;

/// <summary>What a run's registry calls are recorded against, and how it wakes the agent.</summary>
public interface IRegistryCallLog {
	/// <summary>Records a finished call; its arguments are never kept.</summary>
	void Record(ScriptCall call);

	/// <summary>Queues one agent turn carrying <paramref name="text"/>; false when the caller's script is no longer live.</summary>
	bool Wake(string text);
}

/// <summary>Mints each run's credential for calling Weavie.</summary>
public interface IScriptCredentials {
	/// <summary>A new credential whose calls are recorded against <paramref name="log"/>; dispose it when the run ends.</summary>
	IScriptCredential Mint(IRegistryCallLog log);
}

/// <summary>One run's credential: what its child is given, revoked once disposed.</summary>
public interface IScriptCredential : IAsyncDisposable {
	/// <summary>The environment variables the run's child is given.</summary>
	IReadOnlyDictionary<string, string> Environment { get; }
}
