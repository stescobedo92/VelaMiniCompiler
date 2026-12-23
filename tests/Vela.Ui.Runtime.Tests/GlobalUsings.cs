global using Xunit;

// Avalonia has one thread for its controls in each process, and the tests of two classes would fight for it.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
