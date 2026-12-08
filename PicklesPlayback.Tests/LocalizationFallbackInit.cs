using System.Runtime.CompilerServices;

namespace PicklesPlayback.Tests;

/// <summary>English fallbacks before any test touches a string (Dalamud does this through LocSetup in game).</summary>
internal static class LocalizationFallbackInit
{
    [ModuleInitializer]
    internal static void Init() => CheapLoc.Loc.SetupWithFallbacks(typeof(Plugin).Assembly);
}
