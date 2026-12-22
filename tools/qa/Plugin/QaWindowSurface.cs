using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace PicklesPlayback.Qa;

/// <summary>
/// ImGui and Dalamud's textures, for <see cref="QaScreenshot"/>. A window is copied the way Dalamud's own "Print window"
/// does it: its draw lists go into a private texture, so neither the game nor anything over it can be in the picture. No
/// pointer outlives a call: ImGui moves its windows' and tab bars' memory whenever any plugin adds one.
/// </summary>
internal sealed unsafe class QaWindowSurface(WindowSystem windows, ITextureProvider textures, ITextureReadbackProvider readback) : IQaWindowSurface
{
    private static readonly Guid Png = new("1b7cfaf4-713f-473c-bbcd-6137425faeaf");   // WIC's GUID_ContainerFormatPng
    private static readonly Vector4 Backdrop = new(0.13f, 0.13f, 0.13f, 1);

    private readonly HashSet<uint> othersBars = [];

    public IReadOnlyList<(string Name, bool IsOpen)> Windows() => windows.Windows.Select(w => (w.WindowName, w.IsOpen)).ToList();

    public void SetOpen(string name, bool open)
    {
        foreach (var w in windows.Windows)
            if (QaScreenshot.IdOf(w.WindowName) == QaScreenshot.IdOf(name)) w.IsOpen = open;
    }

    public QaWindowState? Read(string name)
    {
        var w = Window(name);
        if (w == null) return null;
        int frame = ImGui.GetCurrentContext().Handle->FrameCount;
        var viewport = (ImGuiViewport*)w->Viewport;
        bool inside = viewport != null && w->Pos.X >= viewport->Pos.X - 1 && w->Pos.Y >= viewport->Pos.Y - 1
                      && w->Pos.X + w->Size.X <= viewport->Pos.X + viewport->Size.X + 1 && w->Pos.Y + w->Size.Y <= viewport->Pos.Y + viewport->Size.Y + 1;
        var (content, below) = Contents(w);
        return new QaWindowState(w->Pos, w->SizeFull, w->Collapsed != 0, w->Active != 0 && w->Hidden == 0 && w->LastFrameActive == frame, inside, content, below);
    }

    private static (bool Content, bool Below) Contents(ImGuiWindow* w)
    {
        if (w->Active == 0 || w->Hidden != 0) return (false, false);
        bool content = w->DrawList != null && w->DrawList->VtxBuffer.Size > 0, below = w->ScrollMax.Y - w->Scroll.Y > 1;
        for (int i = 0; i < w->DC.ChildWindows.Size; i++)
        {
            var (c, b) = Contents(w->DC.ChildWindows.Data[i]);
            content |= c;
            below |= b;
        }
        return (content, below);
    }

    public void SetPlace(string name, Vector2 pos, Vector2 size)
    {
        ImGui.SetWindowPos(name, pos, ImGuiCond.Always);
        ImGui.SetWindowSize(name, size, ImGuiCond.Always);
    }

    public void SetCollapsed(string name, bool collapsed) => ImGui.SetWindowCollapsed(name, collapsed, ImGuiCond.Always);

    public (Vector2 Pos, Vector2 Size) WorkArea()
    {
        var v = ImGui.GetMainViewport();
        return (v.WorkPos, v.WorkSize);
    }

    public void BeforeWindows()
    {
        othersBars.Clear();
        var context = ImGui.GetCurrentContext().Handle;
        for (int i = 0; i < context->TabBars.Buf.Size; i++)
        {
            var bar = context->TabBars.Buf.Data + i;
            if (bar->CurrFrameVisible == context->FrameCount) othersBars.Add(bar->ID);
        }
    }

    public IReadOnlyList<QaTabBar> TabBars(string name)
    {
        var list = new List<QaTabBar>();
        var w = Window(name);
        if (w == null) return list;
        var context = ImGui.GetCurrentContext().Handle;
        for (int i = 0; i < context->TabBars.Buf.Size; i++)
        {
            var bar = context->TabBars.Buf.Data + i;
            if (bar->ID == 0 || bar->CurrFrameVisible != context->FrameCount || othersBars.Contains(bar->ID)) continue;
            if (!Inside(bar->BarRect, w)) continue;
            bool shared = false;
            foreach (var other in windows.Windows)
            {
                var o = Window(other.WindowName);
                shared |= o != null && o != w && o->Active != 0 && Inside(bar->BarRect, o);
            }
            var tabs = new List<QaTab>();
            for (int t = 0; t < bar->Tabs.Size; t++)
            {
                var tab = bar->Tabs.Data + t;
                if (tab->LastFrameVisible == context->FrameCount) tabs.Add(new QaTab(tab->ID, QaScreenshot.TitleOf(ImGuiP.GetTabName(new ImGuiTabBarPtr(bar), new ImGuiTabItemPtr(tab)))));
            }
            if (tabs.Count > 0) list.Add(new QaTabBar(bar->ID, bar->SelectedTabId, tabs, bar->BarRect.Min, shared));
        }
        return list;
    }

    private static bool Inside(ImRect r, ImGuiWindow* w) =>
        r.Min.X >= w->Pos.X - 1 && r.Min.Y >= w->Pos.Y - 1 && r.Max.X <= w->Pos.X + w->Size.X + 1 && r.Max.Y <= w->Pos.Y + w->Size.Y + 1;

    public void SelectTab(uint id, uint tab)
    {
        var context = ImGui.GetCurrentContext().Handle;
        for (int i = 0; i < context->TabBars.Buf.Size; i++)
        {
            var bar = context->TabBars.Buf.Data + i;
            if (bar->ID == id) { bar->NextSelectedTabId = tab; return; }
        }
    }

    public IQaPicture Draw(string name)
    {
        var texture = textures.CreateDrawListTexture("cue-qa screenshot");
        try
        {
            texture.ClearColor = Backdrop;
            texture.ResizeAndDrawWindow(name.AsSpan(), Vector2.One);
            return new Picture(texture, readback);
        }
        catch
        {
            texture.Dispose();
            throw;
        }
    }

    private static ImGuiWindow* Window(string name) => ImGuiP.FindWindowByName(name).Handle;

    private sealed class Picture(IDrawListTextureWrap texture, ITextureReadbackProvider readback) : IQaPicture
    {
        public int Width { get; } = (int)texture.Size.X;
        public int Height { get; } = (int)texture.Size.Y;

        public Task SaveAsync(string path, CancellationToken token) => readback.SaveToFileAsync(texture, Png, path, null, leaveWrapOpen: false, token);

        public void Dispose() => texture.Dispose();
    }
}
