using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PicklesPlayback.Qa;

/// <summary>The game-side values the harness may change. Framework thread only. Null: can't be read now.</summary>
internal interface IQaGameValues
{
    float[]? Read(string item);
    void Write(string item, float[] value);
}

/// <param name="Written">The last value the harness wrote; if the game no longer has it, someone else changed it and it stays.</param>
internal sealed record QaGameItem(float[] Original, float[] Written);

/// <summary>
/// The game settings and camera view the harness changed, kept in a file so they go back after a crash too. The file is
/// written before the game is. (Cue-cumber's own settings need none of this: a harness build never saves them.)
/// </summary>
internal sealed class QaGameState(string directory, IQaGameValues game)
{
    public const string BgmMuted = "game-bgm-muted", BackgroundSound = "game-background-sound", BackgroundMusic = "game-background-music", Camera = "camera";
    /// <summary>Only older builds changed this one; a file they left behind still puts it back.</summary>
    public const string BackgroundEffects = "game-background-effects";

    private readonly object gate = new();
    private string FilePath => Path.Combine(directory, "game-settings.json");

    public bool Pending { get { lock (gate) return Load().Count > 0; } }

    /// <summary>Records the original (first change only) and what is about to be written.</summary>
    public void Record(string item, float[] current, float[] next)
    {
        lock (gate)
        {
            var items = Load();
            // Changed by someone else since our last write: their value is the one to go back to.
            var original = items.TryGetValue(item, out var known) && Same(known.Written, current) ? known.Original : current;
            items[item] = new QaGameItem(original, next);
            Save(items);
        }
    }

    /// <summary>Puts every item (or just one) back, except those changed by someone else since. Framework thread.
    /// Items that can't be read now stay pending.</summary>
    public IReadOnlyDictionary<string, string> Restore(string? only = null)
    {
        lock (gate)
        {
            var items = Load();
            var result = new Dictionary<string, string>();
            foreach (var (item, value) in items.Where(i => only == null || i.Key == only).ToList())
            {
                if (game.Read(item) is not { } current) { result[item] = "pending"; continue; }
                bool ours = Same(value.Written, current);
                if (ours) game.Write(item, value.Original);
                result[item] = ours ? "restored" : "left-as-changed";
                items.Remove(item);
            }
            if (result.Count > 0) Save(items);
            return result;
        }
    }

    // The first number is the setting; any more (the camera's distance) only go along with it.
    private static bool Same(float[] a, float[] b) => a.Length > 0 && b.Length > 0 && a[0] == b[0];

    private Dictionary<string, QaGameItem> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<Dictionary<string, QaGameItem>>(File.ReadAllText(FilePath)) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private void Save(Dictionary<string, QaGameItem> items)
    {
        if (items.Count == 0) { File.Delete(FilePath); return; }
        Directory.CreateDirectory(directory);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(items));
        File.Move(FilePath + ".tmp", FilePath, overwrite: true);
    }
}
