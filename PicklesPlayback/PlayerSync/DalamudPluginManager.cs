using System;
using System.Reflection;
using Dalamud.Plugin;

namespace PicklesPlayback.PlayerSync;

/// <summary>
/// The one place that touches Dalamud internals (docs/design/player-sync-token-refresh.md): Dalamud's own
/// <c>Service&lt;PluginManager&gt;.Get()</c>, by reflection. Every internal name the token refresh uses is a constant here,
/// and a test reads them out of Dalamud.dll with Mono.Cecil, so a Dalamud rename fails a test, not a DJ's set.
/// </summary>
internal static class DalamudPluginManager
{
    public const string ServiceType = "Dalamud.Service`1";
    public const string GetMethod = "Get";
    public const string PluginManagerType = "Dalamud.Plugin.Internal.PluginManager";
    public const string InstalledPluginsProperty = "InstalledPlugins";
    public const string LocalPluginType = "Dalamud.Plugin.Internal.Types.LocalPlugin";
    public const string InternalNameProperty = "InternalName";
    public const string IsLoadedProperty = "IsLoaded";
    public const string InstanceField = "instance";

    /// <summary>Dalamud's plugin manager; throws <see cref="MissingMemberException"/> (a constant's name) when it moved.</summary>
    public static object? Get()
    {
        var asm = typeof(IDalamudPluginInterface).Assembly;
        var service = asm.GetType(ServiceType) ?? throw new MissingMemberException(ServiceType);
        var manager = asm.GetType(PluginManagerType) ?? throw new MissingMemberException(PluginManagerType);
        var get = service.MakeGenericType(manager).GetMethod(GetMethod, BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes)
                  ?? throw new MissingMemberException(ServiceType + "." + GetMethod);
        return get.Invoke(null, null);
    }
}
