using System.Numerics;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>Frame timing, renderer and memory information, as a page or a compact side panel.</summary>
sealed class StatsPanel
{
    readonly float[] _frameMs = new float[240];
    int _index;

    public void Record(GameTime time)
    {
        _frameMs[_index] = time.DeltaTime * 1000f;
        _index = (_index + 1) % _frameMs.Length;
    }

    public void DrawPage(EphirGame game, Vector2 viewportPixels)
    {
        W.PageHeader("Stats", "How the game and renderer are doing right now.");
        W.Spacing(10);

        float width = ImGui.GetContentRegionAvail().X;
        bool twoColumns = width > Theme.S(720);
        float gap = Theme.S(16);
        float col = twoColumns ? (width - gap) / 2 : width;

        ImGui.BeginGroup();
        ImGui.PushItemWidth(col);
        FrameRateCard(game, col);
        W.Spacing(8);
        RendererCard(game, viewportPixels, col);
        ImGui.PopItemWidth();
        ImGui.EndGroup();

        if (twoColumns) ImGui.SameLine(0, gap);
        ImGui.BeginGroup();
        FrameTimeCard(col, Theme.S(170));
        W.Spacing(8);
        MemoryCard(col);
        ImGui.EndGroup();
    }

    public void DrawCompact(EphirGame game, Vector2 viewportPixels)
    {
        float w = ImGui.GetContentRegionAvail().X;
        FrameRateCard(game, w);
        W.Spacing(6);
        FrameTimeCard(w, Theme.S(110));
        W.Spacing(6);
        RendererCard(game, viewportPixels, w);
        W.Spacing(6);
        MemoryCard(w);
    }

    void FrameRateCard(EphirGame game, float width)
    {
        Card("##fps", width, () =>
        {
            W.Text("Frame rate", Theme.TextMuted, Theme.Regular);
            W.Text($"{game.Time.Fps:0} fps", Theme.Text, Theme.Display);
            float avg = _frameMs.Average(), max = _frameMs.Max();
            W.Text($"{avg:0.00} ms average · {max:0.00} ms worst", Theme.TextMuted, Theme.Small);
        });
    }

    void FrameTimeCard(float width, float height)
    {
        Card("##frametime", width, () =>
        {
            float avg = _frameMs.Average(), max = _frameMs.Max();
            W.Text("Frame time", Theme.TextMuted, Theme.Regular);
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
            ImGui.PushStyleColor(ImGuiCol.Border, Vector4.Zero);
            ImGui.PlotLines("##ft", ref _frameMs[0], _frameMs.Length, _index, "", 0f, MathF.Max(33.4f, max * 1.1f),
                new Vector2(-1, height - Theme.S(48)));
            ImGui.PopStyleColor(2);
            W.Text($"last 240 frames · {avg:0.0} ms average", Theme.TextMuted, Theme.Small);
        });
    }

    static void RendererCard(EphirGame game, Vector2 viewportPixels, float width)
    {
        var g = game.Graphics;
        Card("##renderer", width, () =>
        {
            W.Text("Renderer", Theme.TextMuted, Theme.Regular);
            W.Spacing(2);
            W.KeyValue("GPU", g.AdapterName);
            W.KeyValue("Present mode", g.PresentMode.ToString());
            W.KeyValue("Window", $"{g.Width} × {g.Height}");
            W.KeyValue("Viewport", $"{viewportPixels.X:0} × {viewportPixels.Y:0}");
            W.KeyValue("GPU errors", g.ErrorCount.ToString());
        });
    }

    static void MemoryCard(float width)
    {
        Card("##memory", width, () =>
        {
            W.Text("Memory", Theme.TextMuted, Theme.Regular);
            W.Spacing(2);
            W.KeyValue("Managed heap", AssetBrowser.FormatBytes(GC.GetTotalMemory(false)));
            W.KeyValue("Collections", $"{GC.CollectionCount(0)} · {GC.CollectionCount(1)} · {GC.CollectionCount(2)}");
        });
    }

    static void Card(string id, float width, Action content)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.D(18), Theme.D(14)));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        ImGui.BeginChild(id, new Vector2(width, 0), ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding | ImGuiChildFlags.AutoResizeY,
            ImGuiWindowFlags.NoScrollbar);
        content();
        ImGui.EndChild();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();
    }
}
