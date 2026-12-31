using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Emotes;

/// <summary>Reads the Emote sheet once at load. Names and commands come in the client's language; the default uses English.</summary>
internal static class EmoteSheet
{
    /// <summary>EmoteMode.ConditionMode of the emotes that loop until the player moves: the dances, /hum. Sitting and sleeping are 11.</summary>
    private const byte DanceMode = 3;

    public static EmoteCatalog Load(IDataManager data, ILogSink log)
    {
        List<EmoteRow> local;
        try
        {
            local = data.GetExcelSheet<Emote>()
                .Select(e => new EmoteRow(e.RowId, e.Name.ExtractText(), e.TextCommand.ValueNullable?.Command.ExtractText() ?? "", e.EmoteCategory.RowId,
                                          e.ActionTimeline[0].RowId, e.EmoteMode.RowId,
                                          e.ActionTimeline[0].ValueNullable?.Key.ExtractText() ?? "",
                                          e.EmoteMode.ValueNullable?.ConditionMode == DanceMode))
                .ToList();
        }
        catch (Exception e)
        {
            log.Warning("[Pickles] The emote list couldn't be read: " + LogText.Describe(e));
            return EmoteCatalog.Empty;
        }

        var english = new List<(uint, IReadOnlyList<string>)>();
        try
        {
            foreach (var e in data.GetExcelSheet<Emote>(ClientLanguage.English))
            {
                if (e.TextCommand.ValueNullable is not { } t) continue;
                english.Add((e.RowId, new[] { t.Command.ExtractText(), t.ShortCommand.ExtractText(), t.Alias.ExtractText(), t.ShortAlias.ExtractText() }));
            }
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] English emote names unavailable, so no default emote: " + LogText.Describe(e));
        }
        return EmoteCatalog.Build(local, english);
    }
}
