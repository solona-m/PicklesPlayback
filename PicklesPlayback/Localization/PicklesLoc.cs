using System.Reflection;

namespace PicklesPlayback;

/// <summary>
/// The one way Cue-cumber asks CheapLoc for a string: the plugin's own assembly is passed, never worked out.
/// CheapLoc's two-argument overload finds the table through <c>Assembly.GetCallingAssembly()</c>, which turns into
/// System.Linq's or CoreLib's once the JIT inlines the caller, and then shows "#Key". Both arguments must be literals:
/// <c>LocalizationTests.CodeKeysMatchEnglishJson</c> reads them from the IL, and <c>OnlyPicklesLocCallsCheapLoc</c> keeps
/// every other call out.
/// </summary>
internal static class PicklesLoc
{
    private static readonly Assembly Self = typeof(PicklesLoc).Assembly;

    public static string Localize(string key, string fallBack) => CheapLoc.Loc.Localize(key, fallBack, Self);
}
