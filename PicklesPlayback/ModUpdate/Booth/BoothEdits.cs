using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace PicklesPlayback.ModUpdate.Booth;

/// <summary>One particle a picture layer plays on: how it is found again, what it was, and what the editor made of it.</summary>
public sealed record BoothParticle(string Texture, int Ordinal, int Alike, byte[] StockUv, byte[] Uv, IReadOnlyList<(string Name, byte[] Data)> Slot,
                                   (double U0, double U1, double V0, double V1) Bounds, byte[] StockModel, byte[] Model);

/// <summary>An animated picture on the laptop or the big screen: its atlas and the particles that play it.</summary>
public sealed record BoothLayer(string AtlasPath, int Generation, IReadOnlyList<BoothParticle> Particles);

/// <summary>A laptop feed the editor switched off.</summary>
public sealed record HiddenFeed(string Texture, int Ordinal, int Alike, byte[] StockModel);

/// <summary>What the Playlist Editor's booth pictures changed in one published effect file.</summary>
public sealed record BoothEdit(BoothLayer? Laptop, BoothLayer? Screen, IReadOnlyList<HiddenFeed> Hidden, int FeedQuads)
{
    /// <summary>The editor's own name for the laptop layer (LaptopLayerMode).</summary>
    public string LaptopMode => Laptop != null ? "Animated" : Hidden.Count > 0 ? "Hidden" : "None";
}

/// <summary>
/// Recognises and moves the Playlist Editor's booth pictures (its DjBoothEffects: AvfxLaptopFeed.Hide/Animate, then
/// AvfxScreenAtlas.Animate). Recognition is a proof (ADR 0004): the edit read from a published file and its edited copy
/// must turn the first into the second byte for byte, so the geometry and all else are known to be Pickles'. Moving it
/// onto another release's file finds the particles by texture, never by index, and refuses when they differ there.
/// </summary>
public static partial class BoothEdits
{
    public const string AtlasPrefix = "vfx/ppe_v6_atlas/";

    [GeneratedRegex(@"\Avfx/ppe_v6_atlas/[0-9a-f]{8}_([0-9]{1,6})_(laptop|screen)\.atex\z")]
    private static partial Regex AtlasName();

    [GeneratedRegex(@"\Avfx/dj_display/[^/]+\.atex\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FeedTexture();

    // The editor's switched-off alpha curve: one step key at 0 (AvfxTableAnimation.HiddenKeys).
    private static readonly byte[] HiddenKeys =
        [0, 0, 2, 0, .. BitConverter.GetBytes(0x3F800000u), .. BitConverter.GetBytes(0x3F800000u), .. BitConverter.GetBytes(0xBE24166Fu)];

    /// <summary>The atlases a file names, or null when it isn't a readable effect.</summary>
    public static IReadOnlyList<string>? Atlases(byte[] file) =>
        AvfxTree.TryParse(file)?.All("Tex").Select(t => t.Text()).Where(t => t.StartsWith(AtlasPrefix, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The editor's edit that makes <paramref name="edited"/> out of <paramref name="stock"/>, or null when nothing it does explains every byte.</summary>
    public static BoothEdit? Read(byte[] stock, byte[] edited)
    {
        if (AvfxTree.TryParse(stock) is not { } s || AvfxTree.TryParse(edited) is not { } e) return null;
        var before = new Effect(s);
        var after = new Effect(e);
        int known = before.Textures.Count;
        var added = after.Textures.Skip(known).Select(t => (Path: t, Match: AtlasName().Match(t))).ToList();
        if (before.Particles.Count != after.Particles.Count || after.Textures.Count < known || added.Count > 2
            || added.Any(a => !a.Match.Success)) return null;

        var layers = added.Select(_ => new List<BoothParticle>()).ToList();
        var hidden = new List<HiddenFeed>();
        for (int i = 0; i < before.Particles.Count; i++)
        {
            int layer = after.TextureOf(i) - known;
            bool feed = before.IsFeedQuad(i);
            if (layer >= 0)
            {
                if (layer >= layers.Count) return null;
                bool laptop = added[layer].Match.Groups[2].Value == "laptop";
                if (laptop && !feed || Describe(before, after, i, laptop) is not { } p) return null;
                layers[layer].Add(p);
            }
            else if (feed && FeedChanged(before, after, i))
            {
                if (before.ModelData(i) is not { } model) return null;
                var (texture, ordinal, alike) = before.Place(i, quadsOnly: true);
                hidden.Add(new HiddenFeed(texture, ordinal, alike, model));
            }
        }
        // the editor changes every particle that shows a picture, never some of them
        if (layers.Any(l => l.Count == 0 || l.GroupBy(p => p.Texture, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() != g.First().Alike))
            || hidden.GroupBy(h => h.Texture, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() != g.First().Alike)) return null;

        BoothLayer? Of(string kind)
        {
            int at = added.FindIndex(a => a.Match.Groups[2].Value == kind);
            return at < 0 ? null : new BoothLayer(added[at].Path, int.Parse(added[at].Match.Groups[1].Value, CultureInfo.InvariantCulture), layers[at]);
        }
        var edit = new BoothEdit(Of("laptop"), Of("screen"), hidden, before.FeedQuadCount);
        if (edit is { Laptop: null, Screen: null, Hidden.Count: 0 } || edit.Laptop != null && hidden.Count > 0) return null;
        return Build(stock, edit) is { } again && again.AsSpan().SequenceEqual(edited) ? edit : null;
    }

    /// <summary>The edit made on another published file, or null when what it changes isn't the same there.</summary>
    public static byte[]? Apply(byte[] stock, BoothEdit edit) =>
        Build(stock, edit) is { } made && Read(stock, made) is { } check && check.LaptopMode == edit.LaptopMode
        && check.Laptop?.AtlasPath == edit.Laptop?.AtlasPath && check.Screen?.AtlasPath == edit.Screen?.AtlasPath ? made : null;

    private static BoothParticle? Describe(Effect before, Effect after, int i, bool laptop)
    {
        if (before.Uv(i) is not { } stockUv || after.Uv(i) is not { } uv || !AvfxParts.OnlyRescaled(stockUv, uv)
            || before.Slot(i) is not { } slot || before.ModelData(i) is not { } stockModel || after.ModelData(i) is not { } model
            || before.Bounds(i) is not { } bounds) return null;
        if (!stockModel.AsSpan().SequenceEqual(model) && (!laptop || !AvfxParts.OnlyMoved(stockModel, model))) return null;
        var (texture, ordinal, alike) = before.Place(i, laptop);
        return texture.Length == 0 ? null : new BoothParticle(texture, ordinal, alike, stockUv, uv, slot, bounds, stockModel, model);
    }

    private static bool FeedChanged(Effect before, Effect after, int i)
    {
        static byte[] Alpha(Effect e, int i) => e.Particles[i].Child("Col")?.Child("A")?.ToBytes() ?? [];
        return !Alpha(before, i).AsSpan().SequenceEqual(Alpha(after, i))
               || !before.SpawnFlags(i).SelectMany(f => f.Data!).SequenceEqual(after.SpawnFlags(i).SelectMany(f => f.Data!));
    }

    private static byte[]? Build(byte[] stock, BoothEdit edit)
    {
        if (AvfxTree.TryParse(stock) is not { } root) return null;
        var effect = new Effect(root);
        if (effect.FeedQuadCount != edit.FeedQuads) return null;

        // every particle is found and checked before anything changes
        var work = new List<(BoothLayer Layer, List<(int At, BoothParticle Particle)> Targets)>();
        foreach (var (layer, laptop) in new[] { (edit.Laptop, true), (edit.Screen, false) })
        {
            if (layer == null) continue;
            var targets = new List<(int, BoothParticle)>();
            foreach (var p in layer.Particles)
            {
                if (effect.Find(p.Texture, p.Ordinal, p.Alike, laptop) is not { } at || effect.Uv(at) is not { } uv || !uv.AsSpan().SequenceEqual(p.StockUv)
                    || effect.Slot(at) is not { } slot || !SameSlot(slot, p.Slot) || effect.Bounds(at) != p.Bounds) return null;
                if (laptop && (effect.ModelData(at) is not { } model || !model.AsSpan().SequenceEqual(p.StockModel))) return null;
                if (!p.StockModel.AsSpan().SequenceEqual(p.Model) && effect.SharesModel(at)) return null;
                targets.Add((at, p));
            }
            work.Add((layer, targets));
        }
        var feeds = new List<int>();
        foreach (var h in edit.Hidden)
        {
            if (effect.Find(h.Texture, h.Ordinal, h.Alike, quadsOnly: true) is not { } at || effect.ModelData(at) is not { } model
                || !model.AsSpan().SequenceEqual(h.StockModel) || effect.SpawnFlags(at).Count == 0) return null;
            feeds.Add(at);
        }

        foreach (int at in feeds)
        {
            if (effect.Particles[at].Child("Col")?.Child("A") is not { } alpha || alpha.Child("Keys") is not { Data: not null } keys
                || !alpha.SetInt("KeyC", 1) || !alpha.SetInt("BvPr", 0) || !alpha.SetInt("BvPo", 0)) return null;
            keys.Data = HiddenKeys;
            foreach (var flag in effect.SpawnFlags(at)) flag.Data = new byte[flag.Data!.Length];
        }
        foreach (var (layer, targets) in work)
        {
            if (AppendTexture(root, layer.AtlasPath) is not { } index) return null;
            foreach (var (at, p) in targets)
            {
                var slot = effect.Particles[at].Child("TC1")!;
                var list = slot.Child("TLst")!;
                list.Data = list.Data!.Length >= 4 ? BitConverter.GetBytes(index) : [(byte)index];
                slot.SetInt("TxNo", index);
                effect.Particles[at].Child("UvSt")!.Data = p.Uv;
                if (!p.StockModel.AsSpan().SequenceEqual(p.Model)) effect.Model(at)!.Data = p.Model;
            }
        }
        return root.ToBytes();
    }

    private static bool SameSlot(IReadOnlyList<(string Name, byte[] Data)> a, IReadOnlyList<(string Name, byte[] Data)> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Data.AsSpan().SequenceEqual(p.Second.Data));

    private static int? AppendTexture(AvfxTree root, string path)
    {
        var list = root.Children!;
        int count = root.All("Tex").Count(), last = list.FindLastIndex(c => c.Name == "Tex");
        if (count is 0 or >= 255) return null;
        list.Insert(last + 1, AvfxTree.Leaf("Tex", System.Text.Encoding.ASCII.GetBytes(path + "\0")));
        root.SetInt("TxCn", count + 1);
        return count;
    }

    /// <summary>One parsed effect, read the way the editor reads it.</summary>
    private sealed class Effect
    {
        private readonly List<AvfxTree> models;
        private readonly List<List<AvfxTree>> spawnLists;
        private readonly List<bool> feedQuads;

        public Effect(AvfxTree root)
        {
            Particles = root.All("Ptcl").ToList();
            Textures = root.All("Tex").Select(t => t.Text()).ToList();
            models = root.All("Modl").ToList();
            spawnLists = root.All("Emit").SelectMany(e => e.All("ItPr")).Select(l => l.Children ?? []).ToList();
            feedQuads = Enumerable.Range(0, Particles.Count)
                .Select(i => FeedTexture().IsMatch(TextureName(i)) && ModelData(i) is { } m && AvfxParts.IsLaptopQuad(m)).ToList();
        }

        public List<AvfxTree> Particles { get; }
        public List<string> Textures { get; }
        public int FeedQuadCount => feedQuads.Count(q => q);

        public bool IsFeedQuad(int i) => feedQuads[i];

        /// <summary>The first texture slot's index; the editor reads one byte, FF meaning none.</summary>
        public int TextureOf(int i) => Particles[i].Child("TC1")?.Child("TLst")?.Data is { Length: > 0 } d && d[0] != 0xFF ? d[0] : -1;

        private string TextureName(int i) => TextureOf(i) is var t && t >= 0 && t < Textures.Count ? Textures[t] : "";

        private IEnumerable<int> Like(string texture, bool quadsOnly) => Enumerable.Range(0, Particles.Count)
            .Where(i => string.Equals(TextureName(i), texture, StringComparison.OrdinalIgnoreCase) && (!quadsOnly || feedQuads[i]));

        public (string Texture, int Ordinal, int Alike) Place(int i, bool quadsOnly)
        {
            var alike = Like(TextureName(i), quadsOnly).ToList();
            return (TextureName(i), alike.IndexOf(i), alike.Count);
        }

        public int? Find(string texture, int ordinal, int alike, bool quadsOnly)
        {
            var found = Like(texture, quadsOnly).ToList();
            return found.Count == alike && ordinal >= 0 && ordinal < alike ? found[ordinal] : null;
        }

        public byte[]? Uv(int i) => Particles[i].Child("UvSt")?.Data;

        /// <summary>The texture slot without its index: the index's length stays, since it decides how it is written.</summary>
        public IReadOnlyList<(string Name, byte[] Data)>? Slot(int i) =>
            Particles[i].Child("TC1")?.Children?.Select(c => c.Name is "TLst" or "TxNo" ? (c.Name, BitConverter.GetBytes(c.Data?.Length ?? 0)) : (c.Name, c.Data ?? c.ToBytes())).ToList();

        private int ModelIndex(int i) => Particles[i].Child("Data")?.ReadInt("MdNo") ?? -1;

        public AvfxTree? Model(int i) => ModelIndex(i) is var m && m >= 0 && m < models.Count ? models[m] : null;

        public byte[]? ModelData(int i) => Model(i)?.Data;

        public bool SharesModel(int i) => Enumerable.Range(0, Particles.Count).Any(j => j != i && ModelIndex(j) == ModelIndex(i));

        public (double U0, double U1, double V0, double V1)? Bounds(int i) =>
            ModelData(i) is { } m ? AvfxParts.UvBounds(m, Math.Max(0, Particles[i].Child("TC1")?.ReadInt("UvSN") ?? 0)) : null;

        /// <summary>The on/off flag of every emitter item that spawns the particle.</summary>
        public List<AvfxTree> SpawnFlags(int particle)
        {
            var flags = new List<AvfxTree>();
            foreach (var list in spawnLists)
            {
                AvfxTree? enabled = null;
                foreach (var leaf in list)
                {
                    if (leaf.Name == "bEnb") enabled = leaf;
                    else if (leaf.Name == "TgtB" && enabled?.Data is { Length: > 0 } && leaf.Data is { Length: >= 4 } d
                             && BitConverter.ToInt32(d, 0) == particle) flags.Add(enabled);
                }
            }
            return flags;
        }
    }
}
