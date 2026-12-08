using System;
using Dalamud.Plugin;

namespace PicklesPlayback.Localization;

/// <summary>
/// Binds the string table to the player's Dalamud UI language and keeps it bound. There is deliberately no plugin-level
/// language setting: Dalamud only adds the Chinese and Korean glyphs when its own language is one of those, so picking
/// one here while Dalamud stayed English would draw boxes.
/// </summary>
public sealed class LocSetup : IDisposable
{
    private readonly IDalamudPluginInterface pi;

    public LocSetup(IDalamudPluginInterface pi)
    {
        this.pi = pi;
        PicklesLanguage.Use(pi.UiLanguage);
        pi.LanguageChanged += OnLanguageChanged;
    }

    private static void OnLanguageChanged(string langCode) => PicklesLanguage.Use(langCode);

    public void Dispose() => pi.LanguageChanged -= OnLanguageChanged;
}
