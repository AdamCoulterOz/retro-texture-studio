// Belt and braces alongside xunit.runner.json / the runsettings: no test runs concurrently
// with another, so one test's StudioState, bUnit context and fake runtimes are never shared.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true, MaxParallelThreads = 1)]
