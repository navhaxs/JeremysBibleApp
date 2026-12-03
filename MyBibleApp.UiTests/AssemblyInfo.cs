using Xunit;

// Avalonia.Headless owns a single UI thread: tests must not run in parallel.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
