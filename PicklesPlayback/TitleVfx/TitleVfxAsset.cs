using System;
using System.Text;

namespace PicklesPlayback.TitleVfx;

/// <summary>
/// The scroller effect, built offline (tools/title-vfx) and embedded. Each song gets its own copy whose texture path
/// names that song's texture: the path's 16-character id is overwritten in place, so no chunk size changes.
/// </summary>
internal static class TitleVfxAsset
{
    public const string ResourceName = "PicklesPlayback.TitleVfx.title_scroller.avfx";

    private static readonly Lazy<byte[]> Template = new(() => TitleVfxTuning.ReadResource(ResourceName));

    /// <summary>The embedded bytes (a copy).</summary>
    public static byte[] Embedded() => (byte[])Template.Value.Clone();

    /// <summary>A copy of the effect whose texture path is <see cref="TitleVfxTuning.TexturePath"/> of <paramref name="id"/>.</summary>
    public static byte[] ForId(string id)
    {
        if (!TitleVfxTuning.IsId(id)) throw new ArgumentException("not a title id", nameof(id));
        return Patch(Template.Value, id);
    }

    /// <summary>Patches the placeholder path in <paramref name="avfx"/>; it must occur exactly once.</summary>
    internal static byte[] Patch(byte[] avfx, string id)
    {
        byte[] placeholder = Encoding.ASCII.GetBytes(TitleVfxTuning.TexturePath(TitleVfxTuning.PlaceholderId));
        int at = avfx.AsSpan().IndexOf(placeholder);
        if (at < 0 || avfx.AsSpan(at + 1).IndexOf(placeholder) >= 0)
            throw new InvalidOperationException("the effect's texture path must occur exactly once");
        byte[] copy = (byte[])avfx.Clone();
        Encoding.ASCII.GetBytes(TitleVfxTuning.TexturePath(id)).CopyTo(copy, at);
        return copy;
    }
}
