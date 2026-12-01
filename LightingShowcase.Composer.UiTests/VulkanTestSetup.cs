using System.Runtime.CompilerServices;
using LightingShowcase.Composer;
using LightingShowcase.Rendering;

namespace LightingShowcase.Composer.UiTests;

internal static class VulkanTestSetup
{
    [ModuleInitializer]
    internal static void ConfigureProbe()
    {
        // The Composer executable handles the probe argument. The test host cannot dispatch it.
        VeldridVulkanDevicePreflight.ProbeAssemblyPath = typeof(Program).Assembly.Location;
    }
}
