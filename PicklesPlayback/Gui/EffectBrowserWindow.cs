using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using PicklesPlayback.Effects;
using PicklesPlayback.Gui.Theme;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

/// <summary>
/// Effects: Pickles' catalogue as a grid of preview tiles (docs/design/effect-browser.md). Only rows on screen are drawn,
/// and textures come from Dalamud's shared texture cache, which frees them when they go unused.
/// </summary>
internal sealed class EffectBrowserWindow : Window
{
    private const float TileWidth = 192, ImageHeight = 108;
    private readonly EffectBrowserViewModel vm;
    private readonly ITextureProvider textures;
    private readonly Action openSettings;
    private readonly ThemePalette p = PickleTheme.Palette;
    private ThemeScope? scope;
    private int titleGeneration = -1;
    private string? hovered;
    private double hoverStart;

    public EffectBrowserWindow(IEffectControl control, ITextureProvider textures, Action openSettings)
        : base(Strings.Effects.TitleText)
    {
        vm = new EffectBrowserViewModel(control);
        this.textures = textures;
        this.openSettings = openSettings;
        Size = new Vector2(1060, 720);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(480, 360), MaximumSize = new Vector2(4000, 4000) };
    }

    public override void OnOpen() => vm.Open();

    public override void PreDraw()
    {
        if (titleGeneration != Strings.Generation)   // a language change: once, not every frame
        {
            WindowName = Strings.Effects.TitleText;
            titleGeneration = Strings.Generation;
        }
        scope = new ThemeScope(p);   // Cue-cumber's theme, as the main and Settings windows have
    }

    public override void PostDraw()
    {
        scope?.Dispose();
        scope = null;
    }

    public override void Draw()
    {
        var t = Strings.Effects;
        DrawToolbar();
        if (vm.TopLine is { } top)
        {
            ImGui.TextColored(p.TextDim, top);
            if (vm.ShowRetryLoad) { ImGui.SameLine(); if (ImGui.SmallButton(t.RetryButton)) vm.RetryLoad(); }
            if (vm.ShowOpenSettings) { ImGui.SameLine(); if (ImGui.SmallButton(t.OpenSettingsButton)) openSettings(); }
        }
        DrawChange();
        DrawTry();
        ImGui.Separator();
        var sections = vm.Sections();
        if (vm.Searching || sections.Count == 1) DrawSection(sections.FirstOrDefault(), "##fx-results");
        else
        {
            using var bar = Dalamud.Interface.Utility.Raii.ImRaii.TabBar("###fx-tabs");
            if (bar)
                for (int i = 0; i < sections.Count; i++)
                {
                    using var tab = Dalamud.Interface.Utility.Raii.ImRaii.TabItem($"{sections[i].Title} ({sections[i].Tiles.Count})###fx-tab-{sections[i].Title}");   // by section, not position: a filter can hide one
                    if (tab) DrawSection(sections[i], "##fx-grid-" + i);
                }
        }
        DrawConfirm();
        DrawTryConfirm();
    }

    // Closing the window ends a try (it only posts; the framework tick does the work).
    public override void OnClose() => vm.WindowClosed();

    private void DrawTry()
    {
        var t = Strings.Effects;
        if (vm.TryLine is not { } line) return;
        ImGui.TextColored(line.Warn ? p.Warn : p.Text, EffectText.Safe(line.Text));
        if (vm.ShowPlayAgain) { ImGui.SameLine(); if (ImGui.SmallButton(t.PlayAgainButton)) vm.PlayAgain(); }
        if (vm.ShowStopTrying) { ImGui.SameLine(); if (ImGui.SmallButton(t.StopTryingButton)) vm.StopTrying(); }
    }

    private void DrawTryConfirm()
    {
        var t = Strings.Effects;
        if (vm.ConfirmTry != null && !ImGui.IsPopupOpen("###fx-try-confirm-popup")) ImGui.OpenPopup("###fx-try-confirm-popup");
        bool open = true;
        if (!ImGui.BeginPopupModal(t.TryConfirmButtonText + "###fx-try-confirm-popup", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (vm.ConfirmTry != null && !open) vm.ConfirmTryNo();
            return;
        }
        ImGui.PushTextWrapPos(420 * ImGuiHelpers.GlobalScale);
        ImGui.TextUnformatted(EffectText.Safe(vm.ConfirmTryText));
        ImGui.PopTextWrapPos();
        if (ImGui.Button(Strings.Effects.TryConfirmButton)) { vm.ConfirmTryYes(); ImGui.CloseCurrentPopup(); }
        ImGui.SameLine();
        if (ImGui.Button(Strings.Effects.KeepButton) || vm.ConfirmTry == null) { vm.ConfirmTryNo(); ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }

    private void DrawSection(EffectSectionView? section, string id)
    {
        if (section is { Title: var title } && title == Strings.Effects.SectionUntested) ImGui.TextColored(p.Warn, Strings.Effects.UntestedWarning);
        using var child = Dalamud.Interface.Utility.Raii.ImRaii.Child(id, Vector2.Zero);
        if (!child) return;
        if (section == null || section.Tiles.Count == 0) { ImGui.TextColored(p.TextDim, Strings.Effects.NoResults); return; }
        DrawGrid(section.Tiles);
    }

    private void DrawToolbar()
    {
        var t = Strings.Effects;
        string search = vm.Search;
        ImGui.SetNextItemWidth(260 * ImGuiHelpers.GlobalScale);
        if (ImGui.InputTextWithHint("###fx-search", t.Search, ref search, 100)) vm.Search = search;
        ImGui.SameLine();
        ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
        using (var combo = Dalamud.Interface.Utility.Raii.ImRaii.Combo("###fx-menu", vm.Menu ?? t.AllMenus))
        {
            if (combo)
            {
                if (ImGui.Selectable(t.AllMenus + "###fx-all", vm.Menu == null)) vm.Menu = null;
                foreach (var m in vm.Menus)
                    if (ImGui.Selectable(EffectText.Safe(m) + "###fx-m-" + m, vm.Menu == m)) vm.Menu = m;
            }
        }
        ImGui.SameLine();
        if (ImGui.Button(Strings.Effects.RefreshButton)) vm.Refresh();
    }

    private void DrawChange()
    {
        var t = Strings.Effects;
        if (vm.ChangeLine is not { } line) return;
        ImGui.TextColored(vm.Change.Phase is ModUpdate.EffectPhase.Failed or ModUpdate.EffectPhase.Refused ? p.Warn : p.Text, EffectText.Safe(line));
        if (vm.ShowCancel) { ImGui.SameLine(); if (ImGui.SmallButton(t.CancelButton)) vm.Cancel(); }
        if (vm.ShowRetry) { ImGui.SameLine(); if (ImGui.SmallButton(t.RetryButton)) vm.Retry(); }
        if (vm.ShowApplyAnyway)
        {
            ImGui.SameLine();
            if (ImGui.SmallButton(t.ApplyAnywayButton)) vm.ApplyAnyway();
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(EffectText.Safe(vm.OverrideWarning));
        }
        if (vm.ShowDismiss) { ImGui.SameLine(); if (ImGui.SmallButton(t.CloseButton)) vm.Dismiss(); }
        if (vm.KeptLine is { } kept) ImGui.TextColored(p.TextDim, EffectText.Safe(kept));
    }

    /// <summary>Rows of tiles; only the rows on screen are drawn (thousands of game effects stay cheap).</summary>
    private void DrawGrid(IReadOnlyList<EffectTile> tiles)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float tileW = TileWidth * scale, imgH = ImageHeight * scale, spacing = ImGui.GetStyle().ItemSpacing.X;
        float tileH = imgH + ImGui.GetTextLineHeightWithSpacing() * 3 + ImGui.GetFrameHeightWithSpacing() + ImGui.GetStyle().ItemSpacing.Y;
        int columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + spacing) / (tileW + spacing)));
        int rows = (tiles.Count + columns - 1) / columns;
        bool searching = vm.Searching;
        var clipper = ImGui.ImGuiListClipper();
        clipper.Begin(rows, tileH);
        while (clipper.Step())
            for (int row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
            {
                float y = ImGui.GetCursorPosY();
                for (int c = 0; c < columns && row * columns + c < tiles.Count; c++)
                {
                    if (c > 0) ImGui.SameLine();
                    DrawTile(tiles[row * columns + c], tileW, imgH, searching);
                }
                ImGui.SetCursorPosY(y + tileH);   // every row the same height, as the clipper assumes
            }
        clipper.End();
        clipper.Destroy();
    }

    private void DrawTile(EffectTile tile, float w, float imgH, bool searching)
    {
        var t = Strings.Effects;
        ImGui.PushID(tile.OptionId);
        ImGui.BeginGroup();
        var pos = ImGui.GetCursorScreenPos();
        bool hover = ImGui.IsMouseHoveringRect(pos, pos + new Vector2(w, imgH));
        if (hover && hovered != tile.OptionId) { hovered = tile.OptionId; hoverStart = ImGui.GetTime(); }
        else if (!hover && hovered == tile.OptionId) hovered = null;
        DrawImage(tile, w, imgH, hover);
        // the picture is the try button: an invisible button over it, then the cursor back where the picture left it
        var after = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(pos);
        bool imageHovered = false;
        if (tile.Entry != null)
        {
            if (ImGui.InvisibleButton("###fx-try", new Vector2(w, imgH))) vm.ClickPreview(tile);
            imageHovered = ImGui.IsItemHovered();
        }
        if (vm.IsTrying(tile.OptionId))
        {
            var draw = ImGui.GetWindowDrawList();
            draw.AddRect(pos, pos + new Vector2(w, imgH), ImGui.GetColorU32(p.Accent), 4, ImDrawFlags.None, 2 * ImGuiHelpers.GlobalScale);
            var pad = new Vector2(4, 2) * ImGuiHelpers.GlobalScale;
            var size = ImGui.CalcTextSize(t.StateTrying);
            draw.AddRectFilled(pos + pad, pos + pad * 3 + size, ImGui.GetColorU32(p.Accent), 3);
            draw.AddText(pos + pad * 2, ImGui.GetColorU32(p.Background), t.StateTrying);
        }
        ImGui.SetCursorScreenPos(after);
        // one line each, cut to the tile: the row height is fixed for the clipper, so nothing may wrap
        string name = EffectText.Clip(tile.Name, 300);
        string shown = EffectText.Fit(name, w, s => ImGui.CalcTextSize(s).X);
        ImGui.TextUnformatted(shown);
        bool cut = !string.Equals(shown, tile.Name, StringComparison.Ordinal);
        string badge = EffectBrowserViewModel.SectionBadge(tile.Section);
        string sub = EffectText.Fit(EffectText.Clip(tile.Menu, 30) + (badge.Length > 0 ? "  ·  " + badge : ""), w, s => ImGui.CalcTextSize(s).X);
        ImGui.TextColored(tile.Section == EffectSection.Untested ? p.Warn : p.TextDim, sub);
        // the button sits right under its own effect's name; a tile without a state line keeps the row height below it
        bool stateLine = tile.StateText.Length > 0;
        if (stateLine) ImGui.TextColored(p.Accent, tile.StateText);
        bool busy = vm.Busy;
        if (vm.IsChanging(tile.OptionId)) ImGui.TextColored(p.TextDim, "…");
        else if (tile.CanUninstall)
        {
            using (Dalamud.Interface.Utility.Raii.ImRaii.Disabled(busy))
                if (ImGui.Button(Strings.Effects.UninstallButton)) vm.AskUninstall(tile);
        }
        else if (tile.Entry != null && tile.StateText.Length == 0)
        {
            using (Dalamud.Interface.Utility.Raii.ImRaii.Disabled(busy || !tile.CanAdd))
                if (ImGui.Button(Strings.Effects.AddButton)) vm.Add(tile);
            if (tile.Blocked is { } why && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(EffectText.Safe(why));
        }
        else ImGui.Dummy(new Vector2(1, ImGui.GetFrameHeight()));
        if (!stateLine) ImGui.Dummy(new Vector2(1, ImGui.GetTextLineHeight()));
        ImGui.EndGroup();
        string? tryTip = imageHovered ? vm.TryTip(tile) : null;
        if (ImGui.IsItemHovered() && (cut || tile.Description.Length > 0 || tile.Section == EffectSection.Untested || tryTip != null))
        {
            var lines = new List<string>(4);
            if (cut) lines.Add(name);
            if (tile.Description.Length > 0) lines.Add(EffectText.Clip(tile.Description, 300));
            if (tile.Section == EffectSection.Untested) lines.Add(t.UntestedWarning);
            if (tryTip != null) lines.Add(tryTip);   // one tooltip per tile: what clicking the picture does, or why it can't
            ImGui.SetTooltip(EffectText.Safe(string.Join("\n", lines)));
        }
        ImGui.PopID();
    }

    private void DrawImage(EffectTile tile, float w, float h, bool hover)
    {
        var start = ImGui.GetCursorScreenPos();
        if (hover && tile.Entry?.Clip is { } clip && vm.Preview(tile, clip: true) is { } clipPath
            && textures.GetFromFile(clipPath).GetWrapOrDefault() is { } sheet)
        {
            int frame = SpriteSheet.Frame(clip, ImGui.GetTime() - hoverStart);
            var (u0, v0, u1, v1) = SpriteSheet.Uv(clip, frame, sheet.Width, sheet.Height);
            ImGui.Image(sheet.Handle, new Vector2(w, h), new Vector2(u0, v0), new Vector2(u1, v1));
            return;
        }
        if (vm.Preview(tile, clip: false) is { } stillPath && textures.GetFromFile(stillPath).GetWrapOrDefault() is { } still)
        {
            ImGui.Image(still.Handle, new Vector2(w, h));
            return;
        }
        // placeholder
        ImGui.GetWindowDrawList().AddRectFilled(start, start + new Vector2(w, h), ImGui.GetColorU32(p.TextDim with { W = 0.15f }), 4);
        ImGui.Dummy(new Vector2(w, h));
    }

    private void DrawConfirm()
    {
        var t = Strings.Effects;
        if (vm.ConfirmUninstall != null && !ImGui.IsPopupOpen("###fx-confirm")) ImGui.OpenPopup("###fx-confirm");
        bool open = true;
        if (!ImGui.BeginPopupModal(t.Uninstall + "###fx-confirm", ref open, ImGuiWindowFlags.AlwaysAutoResize))
        {
            if (vm.ConfirmUninstall != null && !open) vm.KeepIt();
            return;
        }
        ImGui.PushTextWrapPos(420 * ImGuiHelpers.GlobalScale);
        ImGui.TextUnformatted(EffectText.Safe(vm.ConfirmText));
        ImGui.PopTextWrapPos();
        if (ImGui.Button(Strings.Effects.UninstallButton)) { vm.Confirm(); ImGui.CloseCurrentPopup(); }
        ImGui.SameLine();
        if (ImGui.Button(Strings.Effects.KeepButton) || vm.ConfirmUninstall == null) { vm.KeepIt(); ImGui.CloseCurrentPopup(); }
        ImGui.EndPopup();
    }
}

/// <summary>Catalogue text is the site's (control characters already out): ImGui ids stay ours, lengths capped.</summary>
internal static class EffectText
{
    /// <summary>Text drawn as a label: an id marker in the site's text can't take over the widget id.</summary>
    public static string Safe(string s) => s.Replace("#", "#\u200B", StringComparison.Ordinal);

    public static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

    /// <summary>The longest start of <paramref name="s"/> that fits <paramref name="width"/> (measured), ending in "…" when cut.</summary>
    public static string Fit(string s, float width, Func<string, float> measure)
    {
        if (measure(s) <= width) return s;
        int lo = 0, hi = s.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (measure(s[..mid] + "…") <= width) lo = mid; else hi = mid - 1;
        }
        if (lo > 0 && char.IsHighSurrogate(s[lo - 1])) lo--;   // never half a character
        return s[..lo].TrimEnd() + "…";
    }
}
