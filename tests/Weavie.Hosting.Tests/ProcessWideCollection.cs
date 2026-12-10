using Xunit;

namespace Weavie.Hosting.Tests;

/// <summary>Tests that change process-wide state, such as the open-file limit; xUnit runs them alone, after every other test.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessWideCollection {
	/// <summary>The collection name.</summary>
	public const string Name = "process-wide";
}
