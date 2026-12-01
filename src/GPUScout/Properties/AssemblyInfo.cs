using System.Runtime.CompilerServices;

// The scheduler's Tick() and other test seams stay internal to the app but are
// visible to the xUnit assembly.
[assembly: InternalsVisibleTo("GPUScout.Tests")]
