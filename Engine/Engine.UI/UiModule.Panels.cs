using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Engine.Assets;
using Engine.Core;
using Engine.Mathematics;
using Engine.Rendering;
using Engine.Scene;

namespace Engine.UI;

public sealed partial class UiModule
{
    private readonly Dictionary<AssetReference, UiPanelSettings> _panelSettings = [];
    private readonly List<WorldUiPanel> _worldPanels = [];
    private AssetCatalog? _panelCatalog;

    private UiPanelSettings ResolvePanelSettings(AssetReference reference)
    {
        if (reference.IsEmpty)
            return UiPanelSettings.Default;
        if (_panelSettings.TryGetValue(reference, out UiPanelSettings? settings))
            return settings;
        try
        {
            string path = reference.Key.StartsWith("guid:", StringComparison.OrdinalIgnoreCase)
                ? (_panelCatalog ??= new AssetCatalog(_projectRoot)).ResolvePath(reference)
                : ProjectPaths.Resolve(_projectRoot, reference.Key);
            if (!path.EndsWith(UiPanelSettings.Extension, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The asset is not a Panel Settings file.");
            settings = UiPanelSettings.Load(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or JsonException)
        {
            _log?.Warning($"Panel Settings '{reference.Key}' could not be loaded: {exception.Message}");
            settings = UiPanelSettings.Default;
        }
        _panelSettings.Add(reference, settings);
        return settings;
    }

    private void InvalidatePanels()
    {
        _panelSettings.Clear();
        _panelCatalog = null;
        _worldPanels.Clear();
    }

    private void AttachView(DocumentEntry entry, int index)
    {
        UiPanelSettings settings = entry.Settings;
        bool fixedScreen = entry.Surface is null && settings.UsesFixedResolution;
        entry.View.ConfigureLayout(settings.Scale, fixedScreen ? settings.Width : 0, fixedScreen ? settings.Height : 0);
        (entry.Surface ?? _system)!.InsertView(entry.View,
            entry.Surface is null ? _documents.Take(index).Count(other => other.Surface is null) : 0);
        entry.NeedsCapture = true;
    }

    private void UpdateWorldPanels(float deltaTime)
    {
        _worldPanels.Clear();
        foreach (DocumentEntry entry in _documents)
        {
            if (entry.Surface is not { } surface || entry.Layer is not { } layer || entry.Document.Owner is not { } owner)
                continue;
            bool active = entry.Document.IsActiveInHierarchy;
            if (layer.Visible != active)
                entry.NeedsCapture = true;
            layer.Visible = active;
            if (entry.View.Visible != active)
                entry.View.Visible = active;
            if (!active)
                continue;
            surface.ConsumeLatestFrame(layer.SetFrame);
            entry.Cooldown -= MathF.Max(deltaTime, 0f);
            if (!surface.FramePending && (entry.NeedsCapture || layer.NeedsFrame || entry.Backend.Dirty)
                && (entry.NeedsCapture || entry.Cooldown <= 0f || entry.Backend.SmoothFramesRequested))
            {
                surface.RequestFrame();
                entry.NeedsCapture = false;
                entry.Backend.Dirty = false;
                entry.Cooldown = CaptureInterval;
            }
            _worldPanels.Add(new WorldUiPanel(layer, owner.Transform.WorldMatrix, PanelWorldSize(entry.Settings), entry.Document.SortOrder));
        }
    }

    private (TopLevel Target, Point Point)? MapWorldPointer(Vector2 position)
    {
        if (_worldPanels.Count == 0 || MapPointer(position) is not { } screen || _layer is null)
            return null;
        (uint width, uint height) = _layer.CurrentSize;
        Vector2 ndc = new((float)(2.0 * screen.X / width - 1.0), (float)(2.0 * screen.Y / height - 1.0));
        Matrix4x4 inverse = _renderer.Camera.ViewProjection.Invert();
        if (!TryUnproject(inverse, ndc, 0f, out Vector3 near) || !TryUnproject(inverse, ndc, 1f, out Vector3 far))
            return null;
        (TopLevel Target, Point Point)? hit = null;
        float nearest = float.PositiveInfinity;
        int order = int.MinValue;
        foreach (DocumentEntry entry in _documents)
        {
            if (entry.Surface?.Target is not { } target || entry.Layer is not { Visible: true, HasContent: true }
                || entry.Document.Owner is not { } owner
                || !TryProjectToPanel(owner.Transform.WorldMatrix, PanelWorldSize(entry.Settings), near, far, out Vector2 uv, out float depth)
                || depth > nearest || depth == nearest && order > entry.Document.SortOrder)
                continue;
            hit = (target, new Point(uv.X * entry.Settings.Width, uv.Y * entry.Settings.Height));
            nearest = depth;
            order = entry.Document.SortOrder;
        }
        if (hit is not null && _layer.Visible && _system?.Target is { } screenTarget
            && UiDispatcher.Invoke(() => screenTarget.InputHitTest(screen) is Control element && !ReferenceEquals(element, screenTarget)))
            return null;
        return hit;
    }

    private static Vector2 PanelWorldSize(UiPanelSettings settings) => new(settings.Width / settings.PixelsPerUnit, settings.Height / settings.PixelsPerUnit);

    internal static bool TryProjectToPanel(Matrix4x4 transform, Vector2 size, Vector3 near, Vector3 far, out Vector2 uv, out float depth)
    {
        Matrix4x4 inverse = transform.Invert();
        Vector3 origin = Vector3.TransformPoint(near, inverse);
        Vector3 direction = Vector3.TransformDirection(far - near, inverse);
        depth = -origin.Z / direction.Z;
        uv = default;
        if (MathF.Abs(direction.Z) < 1e-6f || !(depth >= 0f && depth <= 1f))
            return false;
        Vector3 point = origin + direction * depth;
        uv = new(point.X / size.X + 0.5f, 0.5f - point.Y / size.Y);
        return uv.X is >= 0f and <= 1f && uv.Y is >= 0f and <= 1f;
    }

    private static bool TryUnproject(in Matrix4x4 inverse, Vector2 ndc, float depth, out Vector3 point)
    {
        Vector4 position = Vector4.Transform(new Vector4(ndc.X, ndc.Y, depth, 1f), inverse);
        point = new Vector3(position.X, position.Y, position.Z) / position.W;
        return float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
    }
}
