using Engine.Core;
using Engine.Editor.Models;
using ImGuiNET;

namespace Engine.Editor.Panels;

public sealed class ConsolePanel : EditorPanel
{
    private readonly MemoryLogSink _sink;
    private readonly EditorIcons _icons;
    private readonly ConsoleFilterModel _filter = new();
    private bool _autoScroll = true;
    private int _lastEntryCount;

    public override string Title => "Console";

    public ConsoleFilterModel Filter => _filter;

    public ConsolePanel(MemoryLogSink sink, Func<string, IntPtr>? icons = null)
    {
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _icons = new EditorIcons(icons);
    }

    public LogEntry? LastEntry => _sink.GetLastEntry();

    public override void Draw()
    {
        if (!IsOpen)
            return;
        bool open = IsOpen;
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            ImGui.End();
            return;
        }
        IsOpen = open;
        _icons.Inline("ios-console");
        if (ImGui.Button("Clear"))
        {
            _sink.Clear();
            _lastEntryCount = 0;
        }
        ImGui.SameLine();
        ImGui.Checkbox("Auto-scroll", ref _autoScroll);
        ImGui.SameLine(0f, 12f);
        if (ImGui.SmallButton("All"))
            _filter.EnableAllLevels();
        ImGui.SameLine(0f, 4f);
        DrawLevelToggle("T", LogLevel.Trace);
        ImGui.SameLine(0f, 4f);
        DrawLevelToggle("D", LogLevel.Debug);
        ImGui.SameLine(0f, 4f);
        DrawLevelToggle("I", LogLevel.Information);
        ImGui.SameLine(0f, 4f);
        DrawLevelToggle("W", LogLevel.Warning);
        ImGui.SameLine(0f, 4f);
        DrawLevelToggle("E", LogLevel.Error);
        ImGui.SameLine(0f, 4f);
        DrawLevelToggle("C", LogLevel.Critical);

        string category = _filter.Category;
        ImGui.SetNextItemWidth(140f);
        if (ImGui.InputTextWithHint("##Category", "Category", ref category, 256))
            _filter.Category = category;
        ImGui.SameLine();
        string text = _filter.Text;
        _icons.Inline("ios-search");
        ImGui.SetNextItemWidth(-1f);
        if (ImGui.InputTextWithHint("##ConsoleFilter", "Search", ref text, 512))
            _filter.Text = text;
        ImGui.Separator();

        IReadOnlyList<LogEntry> entries = _sink.GetEntries();
        bool hasNewEntries = entries.Count > _lastEntryCount;
        _lastEntryCount = entries.Count;
        System.Numerics.Vector2 size = ImGui.GetContentRegionAvail();
        ImGuiTableFlags flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable;
        if (ImGui.BeginTable("ConsoleEntries", 3, flags, size))
        {
            ImGui.TableSetupColumn("Time", ImGuiTableColumnFlags.WidthFixed, 98f);
            ImGui.TableSetupColumn("Source", ImGuiTableColumnFlags.WidthFixed, 120f);
            ImGui.TableSetupColumn("Message", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (LogEntry entry in entries)
            {
                if (!_filter.Matches(entry))
                    continue;
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                ImGui.TextDisabled($"{entry.Timestamp:HH:mm:ss.fff}");
                ImGui.TableSetColumnIndex(1);
                ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.LogColor(entry.Level));
                ImGui.TextUnformatted(entry.Category);
                ImGui.PopStyleColor();
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip($"{entry.Level} · {entry.Category}");
                ImGui.TableSetColumnIndex(2);
                ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.LogColor(entry.Level));
                ImGui.PushTextWrapPos(0f);
                ImGui.TextUnformatted(entry.Message);
                if (entry.Exception is not null)
                    ImGui.TextUnformatted(entry.Exception.ToString());
                ImGui.PopTextWrapPos();
                ImGui.PopStyleColor();
            }
            if (_autoScroll && hasNewEntries)
                ImGui.SetScrollHereY(1f);
            ImGui.EndTable();
        }
        ImGui.End();
    }

    private void DrawLevelToggle(string label, LogLevel level)
    {
        bool enabled = _filter.IsLevelEnabled(level);
        System.Numerics.Vector4 color = EditorTheme.LogColor(level);
        EditorTheme.PushSelectedButton(enabled);
        ImGui.PushStyleColor(ImGuiCol.Text, enabled ? EditorTheme.Text : color);
        if (ImGui.SmallButton(label))
            _filter.SetLevelEnabled(level, !enabled);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(level.ToString());
        ImGui.PopStyleColor();
        EditorTheme.PopSelectedButton(enabled);
    }
}
