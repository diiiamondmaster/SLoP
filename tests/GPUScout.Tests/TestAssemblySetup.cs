using System;
using System.Runtime.CompilerServices;
using GPUScout.Core;

namespace GPUScout.Tests;

/// <summary>Runs once before any test in this assembly: disables the eBay client's
/// inter-request pacing for the whole test suite. The mock servers answer instantly,
/// and the v3.1 600 ms burst guard would otherwise add real wall-clock time to every
/// pipeline test without testing anything (pacing behavior is covered separately).</summary>
internal static class TestAssemblySetup
{
    [ModuleInitializer]
    internal static void DisableRequestPacing() =>
        EbayClient.MinRequestSpacing = TimeSpan.Zero;
}
