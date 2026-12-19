using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Engine.RHI;
using ImGuiNET;

namespace Engine.Editor.Panels;

public sealed class ProfilerPanel : EditorPanel
{
    private const int HistoryLength = 180;
    private readonly float[] _frameHistory = new float[HistoryLength];
    private readonly float[] _cpuHistory = new float[HistoryLength];
    private readonly RendererModule _renderer;
    private readonly IRHI? _rhi;
    private FrameProfileSnapshot? _last;
    private int _historyCount;
    private int _historyNext;
    private bool _paused;
    private bool _scripts;

    public override string Title => "Profiler";

    public ProfilerPanel(RendererModule renderer, IRHI? rhi)
    {
        _renderer = renderer;
        _rhi = rhi;
        IsOpen = false;
    }

    public override void Draw()
    {
        FrameProfiler.Enabled = IsOpen && !_paused;
        FrameProfiler.ProfileScripts = _scripts;
        if (!IsOpen)
            return;
        bool open = IsOpen;
        if (!ImGui.Begin(Title, ref open))
        {
            IsOpen = open;
            FrameProfiler.Enabled = open && !_paused;
            ImGui.End();
            return;
        }
        IsOpen = open;
        if (ImGui.Button(_paused ? "Resume capture" : "Pause capture"))
            _paused = !_paused;
        ImGui.SameLine();
        ImGui.Checkbox("Profile scripts", ref _scripts);
        ImGui.SameLine();
        ImGui.TextDisabled("Detailed script timing adds CPU overhead");
        FrameProfiler.Enabled = IsOpen && !_paused;
        FrameProfiler.ProfileScripts = _scripts;
        FrameProfileSnapshot? frame = FrameProfiler.Latest;
        if (!_paused && frame is not null && !ReferenceEquals(frame, _last))
        {
            _last = frame;
            _frameHistory[_historyNext] = (float)frame.FrameIntervalMilliseconds;
            _cpuHistory[_historyNext] = (float)frame.CpuMilliseconds;
            _historyNext = (_historyNext + 1) % HistoryLength;
            _historyCount = Math.Min(_historyCount + 1, HistoryLength);
        }
        frame = _last;
        if (frame is null)
        {
            ImGui.TextDisabled("Collecting frame data...");
            ImGui.End();
            return;
        }
        ImGui.Spacing();
        double fps = frame.FrameIntervalMilliseconds > 0 ? 1000.0 / frame.FrameIntervalMilliseconds : 0;
        ImGui.TextUnformatted($"{fps:F0} FPS     {frame.FrameIntervalMilliseconds:F2} ms frame     {frame.CpuMilliseconds:F2} ms CPU     {frame.FixedSteps} fixed steps");
        ImGui.TextDisabled("Frame interval includes waits and presentation; CPU is elapsed time inside the engine loop.");
        DrawGraph();
        if (ImGui.BeginTabBar("Profiler sections"))
        {
            if (ImGui.BeginTabItem("CPU systems"))
            {
                ImGui.TextDisabled("Total time per module, including fixed updates. Renderer time is CPU submission and waits.");
                foreach (var item in frame.Modules.OrderByDescending(item => item.Value))
                    DrawBar(item.Key, item.Value, frame.CpuMilliseconds, new Vector4(0.28f, 0.67f, 0.90f, 1f));
                ImGui.Separator();
                ImGui.TextDisabled("Latest renderer detail (included in the renderer module; may be from a later frame)");
                DrawBar("Frame wait", _renderer.FrameWaitMilliseconds, frame.CpuMilliseconds, new Vector4(0.85f, 0.57f, 0.25f, 1f));
                DrawBar("Scene sync", _renderer.SceneSyncMilliseconds, frame.CpuMilliseconds, new Vector4(0.40f, 0.72f, 0.61f, 1f));
                DrawBar("Draw preparation", _renderer.DrawPrepareMilliseconds, frame.CpuMilliseconds, new Vector4(0.40f, 0.72f, 0.61f, 1f));
                DrawBar("Graph execution", _renderer.GraphExecuteMilliseconds, frame.CpuMilliseconds, new Vector4(0.40f, 0.72f, 0.61f, 1f));
                DrawBar("Submit", _renderer.FrameSubmitMilliseconds, frame.CpuMilliseconds, new Vector4(0.40f, 0.72f, 0.61f, 1f));
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("Scripts"))
            {
                ImGui.TextDisabled("Callback time is included in its parent system. Fixed callbacks may run multiple times per frame.");
                if (!_scripts)
                    ImGui.TextDisabled("Enable Profile scripts to collect callback timings.");
                else if (frame.Scripts.Count == 0)
                    ImGui.TextDisabled("No profiled script callbacks in this frame.");
                else if (ImGui.BeginTable("Script timings", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp))
                {
                    ImGui.TableSetupColumn("Script / object");
                    ImGui.TableSetupColumn("Callback");
                    ImGui.TableSetupColumn("Calls");
                    ImGui.TableSetupColumn("Time");
                    ImGui.TableHeadersRow();
                    foreach (var sample in frame.Scripts.OrderByDescending(sample => sample.Milliseconds))
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn(); ImGui.TextUnformatted($"{sample.Script} / {sample.Object}");
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(sample.Method);
                        ImGui.TableNextColumn(); ImGui.TextUnformatted(sample.Calls.ToString());
                        ImGui.TableNextColumn(); ImGui.TextUnformatted($"{sample.Milliseconds:F3} ms");
                    }
                    ImGui.EndTable();
                }
                ImGui.EndTabItem();
            }
            if (ImGui.BeginTabItem("GPU passes"))
            {
                ImGui.TextDisabled("Live GPU timestamps arrive after execution and may describe an earlier frame.");
                if (_rhi?.SupportsGpuTimestamps != true)
                    ImGui.TextDisabled("GPU timestamps are unavailable on this backend.");
                else if (_rhi.LatestGpuFrameTiming is not { } gpu)
                    ImGui.TextDisabled("Waiting for GPU timing data.");
                else
                {
                    ImGui.TextUnformatted($"GPU frame {gpu.FrameNumber}" + (gpu.Incomplete ? "  (incomplete)" : ""));
                    double total = gpu.Passes.Sum(pass => pass.Milliseconds);
                    foreach (var pass in gpu.Passes.OrderByDescending(pass => pass.Milliseconds))
                        DrawBar(pass.Name, pass.Milliseconds, total, new Vector4(0.67f, 0.50f, 0.90f, 1f));
                }
                ImGui.EndTabItem();
            }
            ImGui.EndTabBar();
        }
        ImGui.End();
    }

    private void DrawGraph()
    {
        Vector2 start = ImGui.GetCursorScreenPos();
        Vector2 size = new(Math.Max(100f, ImGui.GetContentRegionAvail().X), 150f);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(new Vector4(0.06f, 0.075f, 0.10f, 1f)), 5f);
        float max = 33.333f;
        for (int i = 0; i < _historyCount; i++)
            max = Math.Max(max, Math.Max(_frameHistory[i], _cpuHistory[i]));
        foreach (float guide in new[] { 16.667f, 33.333f })
        {
            float y = start.Y + size.Y - guide / max * (size.Y - 22f);
            draw.AddLine(new Vector2(start.X, y), new Vector2(start.X + size.X, y), ImGui.GetColorU32(new Vector4(0.35f, 0.39f, 0.45f, 0.45f)));
            draw.AddText(new Vector2(start.X + 5f, y - 15f), ImGui.GetColorU32(new Vector4(0.65f, 0.68f, 0.72f, 1f)), $"{guide:F1} ms");
        }
        for (int i = 1; i < _historyCount; i++)
        {
            int a = (_historyNext - _historyCount + i - 1 + HistoryLength) % HistoryLength;
            int b = (a + 1) % HistoryLength;
            float x0 = start.X + (i - 1) * size.X / (HistoryLength - 1);
            float x1 = start.X + i * size.X / (HistoryLength - 1);
            DrawLine(_frameHistory, a, b, x0, x1, new Vector4(0.33f, 0.74f, 0.97f, 1f));
            DrawLine(_cpuHistory, a, b, x0, x1, new Vector4(0.97f, 0.65f, 0.32f, 1f));
        }
        ImGui.Dummy(size);
        ImGui.TextColored(new Vector4(0.33f, 0.74f, 0.97f, 1f), "Frame interval");
        ImGui.SameLine();
        ImGui.TextColored(new Vector4(0.97f, 0.65f, 0.32f, 1f), "CPU loop");
        void DrawLine(float[] values, int a, int b, float x0, float x1, Vector4 color) =>
            draw.AddLine(new Vector2(x0, start.Y + size.Y - values[a] / max * (size.Y - 22f)), new Vector2(x1, start.Y + size.Y - values[b] / max * (size.Y - 22f)), ImGui.GetColorU32(color), 2f);
    }

    private static void DrawBar(string label, double milliseconds, double total, Vector4 color)
    {
        ImGui.TextUnformatted($"{label}    {milliseconds:F2} ms");
        ImGui.PushStyleColor(ImGuiCol.PlotHistogram, color);
        ImGui.ProgressBar(total > 0 ? (float)Math.Clamp(milliseconds / total, 0, 1) : 0, new Vector2(-1, 7), "");
        ImGui.PopStyleColor();
    }
}
