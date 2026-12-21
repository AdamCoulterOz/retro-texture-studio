namespace AppWorkflowTests.Fakes;

/// <summary>Upper bounds on every await in this harness. They are failure guards only: no
/// test's passing path waits on a clock. Signals come from StudioState.OnChange and from
/// test-held TaskCompletionSources; a bound elapsing means the test FAILS (TimeoutException),
/// never that it proceeds.</summary>
internal static class HarnessBounds
{
    /// <summary>Waiting for a deterministic signal (e.g. the revision reaching its armed
    /// countdown). Well under the production 1 s countdown tick × 5.</summary>
    public static readonly TimeSpan Signal = TimeSpan.FromSeconds(3);

    /// <summary>Waiting for a workflow task to finish after it was cancelled/released.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);
}
