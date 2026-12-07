using System.Numerics;
using Engine.Audio;
using Engine.Scripting;
using ImGuiNET;

namespace Engine.Editor.Panels;

internal sealed class AudioMixersPanel(AudioModule audio, PlayModeController? playMode, ProjectSettings projectSettings, string projectPath) : EditorPanel
{
    private string _name = string.Empty;
    private string? _error;
    private bool _savePending;

    public override string Title => "Audio Mixers";

    public override void Draw()
    {
        bool live = playMode is not null && playMode.State != EditorPlayState.Stopped;
        bool starting = playMode?.StartupProgress is not null;
        if (!live && !starting && _savePending && !ImGui.IsMouseDown(ImGuiMouseButton.Left) && _error is null)
            Save();
        if (!IsOpen)
            return;

        bool open = IsOpen;
        ImGui.SetNextWindowSize(new Vector2(420f, 260f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin(Title, ref open))
        {
            ImGui.BeginDisabled(starting);
            if (live)
                ImGui.TextDisabled("Play Mode");
            else
                DrawCreate();

            if (_error is not null)
            {
                ImGui.TextWrapped(_error);
                if (!live && _savePending && ImGui.Button("Retry Save"))
                    Save();
            }

            if (ImGui.BeginTable("Mixers", 2, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp))
            {
                ImGui.TableSetupColumn("Mixer", ImGuiTableColumnFlags.WidthStretch, 1f);
                ImGui.TableSetupColumn("Volume", ImGuiTableColumnFlags.WidthStretch, 2f);
                ImGui.TableHeadersRow();
                foreach (AudioMixer mixer in audio.Mixers)
                {
                    ImGui.PushID(mixer.Id.ToString("N"));
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.AlignTextToFramePadding();
                    ImGui.TextUnformatted(mixer.Name);
                    ImGui.TableNextColumn();
                    ImGui.SetNextItemWidth(-1f);
                    float volume = mixer.Volume * 100f;
                    if (ImGui.SliderFloat("##Volume", ref volume, 0f, 100f, "%.0f%%", ImGuiSliderFlags.AlwaysClamp))
                    {
                        mixer.Volume = volume * 0.01f;
                        _savePending |= !live;
                    }
                    if (!live && _savePending && ImGui.IsItemDeactivatedAfterEdit())
                        Save();
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.EndDisabled();
        }
        ImGui.End();
        IsOpen = open;
    }

    private void DrawCreate()
    {
        ImGui.SetNextItemWidth(-ImGui.CalcTextSize("Add Mixer").X - ImGui.GetStyle().FramePadding.X * 2f - ImGui.GetStyle().ItemSpacing.X);
        bool submitted = ImGui.InputTextWithHint("##MixerName", "Mixer name", ref _name, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        bool empty = string.IsNullOrWhiteSpace(_name);
        ImGui.BeginDisabled(empty);
        submitted |= ImGui.Button("Add Mixer");
        ImGui.EndDisabled();
        if (!submitted || empty)
            return;
        try
        {
            audio.CreateMixer(_name, projectPath);
            projectSettings.AudioMixers = ProjectSettings.CopyMixers(audio.Mixers);
            _name = string.Empty;
            _error = null;
            _savePending = false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            _error = exception.Message;
        }
    }

    private void Save()
    {
        try
        {
            audio.SaveMixers(projectPath);
            projectSettings.AudioMixers = ProjectSettings.CopyMixers(audio.Mixers);
            _savePending = false;
            _error = null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _error = exception.Message;
        }
    }
}
