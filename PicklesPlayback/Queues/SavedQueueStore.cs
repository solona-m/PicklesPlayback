using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Queues;

/// <summary>Named queues inside the config. Names are trimmed, 1-64 characters, unique ignoring case.</summary>
internal sealed class SavedQueueStore(Configuration config, Func<DateTime> utcNow)
{
    public const int MaxNameLength = 64;

    public IReadOnlyList<SavedQueue> Queues => config.SavedQueues;

    public static string? ValidateName(string? name)
    {
        string n = (name ?? "").Trim();
        if (n.Length == 0) return Strings.Queue.NameEmpty;
        if (n.Length > MaxNameLength) return string.Format(Strings.Queue.NameTooLongFmt, MaxNameLength);
        return null;
    }

    public SavedQueue? Find(string name)
    {
        string n = name.Trim();
        return config.SavedQueues.FirstOrDefault(q => string.Equals(q.Name, n, StringComparison.OrdinalIgnoreCase));
    }

    public bool Exists(string name) => Find(name) != null;

    /// <summary>Saves (or, with overwrite, replaces) a queue. Returns an error message, or null when saved.</summary>
    public string? Save(string name, IReadOnlyList<QueueItemData> items, bool overwrite)
    {
        if (ValidateName(name) is { } bad) return bad;
        string n = name.Trim();
        var existing = Find(n);
        if (existing != null && !overwrite) return string.Format(Strings.Queue.ExistsFmt, existing.Name);
        if (existing == null && config.SavedQueues.Count >= Configuration.MaxSavedQueues)
            return string.Format(Strings.Queue.TooManyFmt, Configuration.MaxSavedQueues);
        int total = config.SavedEntryCount - (existing?.Items.Count ?? 0) + items.Count;
        if (total > Configuration.MaxSavedEntries)
            return string.Format(Strings.Queue.TooManySongsFmt, Configuration.MaxSavedEntries);
        int cues = items.Sum(i => i.Cue?.Count ?? 0);
        if (cues > 0 && config.CueChangeCount - (existing?.Items.Sum(i => i.Cue?.Count ?? 0) ?? 0) + cues > Configuration.MaxSavedCueChanges)
            return string.Format(Strings.Cue.TotalCapFmt, Configuration.MaxSavedCueChanges);

        // A deep copy: the saved queue never shares a list with the current queue.
        var copy = items.Select(i => new QueueItemData
        {
            ModDirectory = i.ModDirectory, GroupName = i.GroupName, OptionName = i.OptionName,
            Cue = i.Cue is { Count: > 0 } c ? c.Select(x => new CueItemData { ModDirectory = x.ModDirectory, GroupName = x.GroupName, Options = x.Options.ToList() }).ToList() : null,
        }).ToList();
        if (existing != null)
        {
            existing.Items = copy;
            existing.SavedUtc = utcNow();
        }
        else
        {
            config.SavedQueues.Add(new SavedQueue { Name = n, Items = copy, SavedUtc = utcNow() });
        }
        return null;
    }

    public bool Delete(string name)
    {
        var q = Find(name);
        return q != null && config.SavedQueues.Remove(q);
    }
}
