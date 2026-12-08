namespace AgentBar.Core.Tests.Usage;

/// Every test that swaps `UsagePrefs.Store` (a process-wide setting) runs in this one
/// collection, so two of them never swap it at the same time.
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UsagePrefsCollection
{
    public const string Name = "UsagePrefs";
}
