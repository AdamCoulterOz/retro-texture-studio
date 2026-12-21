namespace AppWorkflowTests.Fakes;

/// <summary>Upper bounds for <c>WorkspacePersistenceTests</c>. Independent of
/// <see cref="HarnessBounds"/> so the two suites can be tuned (or removed) separately.
///
/// Every await is bounded. Red outcomes are reached by test-held TaskCompletionSource signals
/// from <see cref="WorkspaceJsRuntime"/>. Only two places wait on a clock, and only because the
/// production behaviour under test IS a timer (<c>Task.Delay(1500)</c> in
/// <c>StudioState.ScheduleAutoSave</c>):
/// <list type="bullet">
/// <item><see cref="DebounceObservation"/>: after a close, proving the absence of a later
/// debounced write needs a window longer than the 1.5 s debounce.</item>
/// <item><see cref="QuietWindow"/>: proving that FlushAsync does NOT progress while an earlier
/// write is held has no positive signal on the fixed path.</item>
/// </list>
/// On current source both red paths return early on a signal (~1.5 s and ~0 s). Only a
/// passing (fixed) run waits the whole window.</summary>
internal static class WorkspaceBounds
{
    /// <summary>Waiting for a positive signal (a held write starting, a public call returning).
    /// Includes the one ~1.5 s debounce wait that defect 2 needs to get T1 into its write.</summary>
    public static readonly TimeSpan Signal = TimeSpan.FromSeconds(3);

    /// <summary>Waiting for a released or cancelled workflow to finish.</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    /// <summary>The production debounce (<c>ScheduleAutoSave</c>). Documentation only. No
    /// test sleeps for it.</summary>
    public static readonly TimeSpan ProductionDebounce = TimeSpan.FromMilliseconds(1500);

    /// <summary>The window for a debounced write that must NOT happen, measured from the
    /// <c>Notify()</c> that scheduled it. It must be &gt; 1.5 s, and is capped at the 3 s bound.</summary>
    public static readonly TimeSpan DebounceObservation = TimeSpan.FromSeconds(3);

    /// <summary>How long FlushAsync is given to move past a held earlier write. A correct
    /// FlushAsync never does, so the passing path spends the whole window.</summary>
    public static readonly TimeSpan QuietWindow = TimeSpan.FromSeconds(3);

    /// <summary>The signal's result if it completes within <paramref name="remaining"/>,
    /// otherwise null. Never throws a timeout. A non-positive budget still reports a signal
    /// that has already completed.</summary>
    public static async Task<T?> SignalOrNullAsync<T>(Task<T> signal, TimeSpan remaining)
        where T : class
    {
        if (signal.IsCompleted)
        {
            return await signal;
        }
        if (remaining <= TimeSpan.Zero)
        {
            return null;
        }
        try
        {
            return await signal.WaitAsync(remaining);
        }
        catch (TimeoutException)
        {
            return null;
        }
    }
}
