using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Engine.Rendering;
using Engine.Mathematics;
using Engine.Scene;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Scripting;

public sealed class HudMinimapTests
{
    [Fact]
    public void RemotePlayersGetMovingBlueMarkersAndRemovedPlayersAreHidden()
    {
        var scene = new Engine.Scene.Scene();
        var local = CreatePlayer(scene, "Local", 1);
        local.Tag = "Player";
        var hud = scene.CreateObject("HUD");
        var document = hud.AddComponent<UIDocument>();
        var backend = new MinimapBackend();
        document.Backend = backend;
        var controller = new HudController { Component = hud.AddComponent<Script>() };
        float previousTime = Time.TotalTime;
        bool previousSuppressed = Input.CursorCaptureSuppressed;
        try
        {
            Input.CursorCaptureSuppressed = true;
            Time.TotalTime = 0;
            controller.OnStart();
            controller.OnUpdate();
            Assert.Empty(backend.Elements);

            var remote = CreatePlayer(scene, "Remote", 2);
            remote.Transform.Position = new Vector3(10, 0, 5);
            Time.TotalTime = 1;
            controller.OnUpdate();
            Assert.Equal(2, backend.Elements.Count);
            Assert.Equal(("MapPlayers", "ellipse"), backend.Elements["MapPlayerDot0"]);
            Assert.Equal(("MapPlayers", "polygon"), backend.Elements["MapPlayerArc0"]);
            Assert.Equal((0.35f, 0.76f, 1f, 1f), backend.Fills["MapPlayerDot0"]);
            Assert.Equal(backend.Fills["MapPlayerDot0"], backend.Fills["MapPlayerArc0"]);
            Assert.Equal((7f, 7f), backend.Sizes["MapPlayerDot0"]);
            Assert.Equal((20f, 20f), backend.Sizes["MapPlayerArc0"]);
            Assert.Equal(68, backend.Points["MapPlayerArc0"].Length);
            Assert.True(backend.Visible["MapPlayerDot0"]);
            Assert.True(backend.Visible["MapPlayerArc0"]);
            var initialPosition = backend.Positions["MapPlayerDot0"];
            float initialRotation = backend.Rotations["MapPlayerArc0"];

            remote.Transform.Position = new Vector3(20, 0, 5);
            remote.Transform.Rotation = Quaternion.FromAxisAngle(Vector3.UnitY, MathF.PI / 2);
            controller.OnUpdate();
            Assert.NotEqual(initialPosition, backend.Positions["MapPlayerDot0"]);
            Assert.NotEqual(initialRotation, backend.Rotations["MapPlayerArc0"]);
            var dot = backend.Positions["MapPlayerDot0"];
            var arc = backend.Positions["MapPlayerArc0"];
            Assert.Equal(dot.Item1 - 6.5f, arc.Item1, 3);
            Assert.Equal(dot.Item2 - 6.5f, arc.Item2, 3);

            remote.Destroy();
            controller.OnUpdate();
            Assert.False(backend.Visible["MapPlayerDot0"]);
            Assert.False(backend.Visible["MapPlayerArc0"]);
            Time.TotalTime = 2;
            controller.OnUpdate();
            Assert.False(backend.Visible["MapPlayerDot0"]);
            Assert.False(backend.Visible["MapPlayerArc0"]);
        }
        finally
        {
            Time.TotalTime = previousTime;
            Input.CursorCaptureSuppressed = previousSuppressed;
        }
    }

    [Fact]
    public void VehicleGeometryAndDescendantsAreExcludedFromMapObjects()
    {
        var scene = new Engine.Scene.Scene();
        var local = CreatePlayer(scene, "Local", 1);
        local.Tag = "Player";
        var remote = CreatePlayer(scene, "Remote", 2);
        var unassigned = CreatePlayer(scene, "Unassigned", 0);
        var mesh = CreateFootprintMesh();
        foreach (var vehicle in new[] { local, remote, unassigned })
        {
            AddGeometry(vehicle, mesh);
            var child = scene.CreateObject("Body", vehicle);
            AddGeometry(child, mesh);
            AddGeometry(scene.CreateObject("Wheel", child), mesh);
        }
        var building = scene.CreateObject("Building");
        building.Transform.Position = new Vector3(15, 0, 0);
        AddGeometry(building, mesh);
        foreach (var gameObject in scene.EnumerateHierarchy().Where(o => o.GetComponent<MeshRenderer>() is not null))
            Assert.True(SceneQuery.TryGetFootprint(gameObject, out _, includeChildren: false));

        var hud = scene.CreateObject("HUD");
        var document = hud.AddComponent<UIDocument>();
        var backend = new MinimapBackend();
        document.Backend = backend;
        var controller = new HudController { Component = hud.AddComponent<Script>() };
        bool previousSuppressed = Input.CursorCaptureSuppressed;
        try
        {
            Input.CursorCaptureSuppressed = true;
            controller.OnStart();
            controller.OnUpdate();
            var shapes = backend.Elements.Where(entry => entry.Value.Item1 == "MapObjects").ToArray();
            var shape = Assert.Single(shapes);
            Assert.Equal("MapShape0", shape.Key);
            Assert.Equal("polygon", shape.Value.Item2);
            Assert.True(backend.Visible[shape.Key]);
            Assert.True(backend.Points[shape.Key].Length >= 6);
            Assert.True(backend.Positions[shape.Key].Item1 > 140f);
        }
        finally
        {
            Input.CursorCaptureSuppressed = previousSuppressed;
        }
    }

    private static Mesh CreateFootprintMesh()
    {
        var mesh = (Mesh)RuntimeHelpers.GetUninitializedObject(typeof(Mesh));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(Mesh).GetField("<BoundsMin>k__BackingField", flags)!.SetValue(mesh, new Vector3(-1, -1, -1));
        typeof(Mesh).GetField("<BoundsMax>k__BackingField", flags)!.SetValue(mesh, new Vector3(1, 1, 1));
        typeof(Mesh).GetField("_hullPoints", flags)!.SetValue(mesh, new[]
        {
            new Vector3(-1, 0, -1), new Vector3(1, 0, -1),
            new Vector3(1, 0, 1), new Vector3(-1, 0, 1)
        });
        return mesh;
    }

    private static void AddGeometry(GameObject owner, Mesh mesh)
    {
        var renderer = owner.AddComponent<MeshRenderer>();
        typeof(MeshRenderer).GetProperty("Mesh", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(renderer, mesh);
    }

    private static GameObject CreatePlayer(Engine.Scene.Scene scene, string name, int ownerId)
    {
        var player = scene.CreateObject(name);
        player.AddComponent<NetworkIdentity>().OwnerId = ownerId;
        player.AddComponent<NetworkTransform>();
        var script = player.AddComponent<Script>();
        typeof(Script).GetProperty(nameof(Script.Instance))!.SetValue(script, new CarController { Component = script });
        return player;
    }

    private sealed class MinimapBackend : IUIDocumentBackend
    {
        public Dictionary<string, (string, string)> Elements { get; } = [];
        public Dictionary<string, (float, float)> Positions { get; } = [];
        public Dictionary<string, (float, float)> Sizes { get; } = [];
        public Dictionary<string, (float, float, float, float)> Fills { get; } = [];
        public Dictionary<string, float[]> Points { get; } = [];
        public Dictionary<string, float> Rotations { get; } = [];
        public Dictionary<string, bool> Visible { get; } = [];
        public bool AddElement(string parentId, string id, string kind) { Elements[id] = (parentId, kind); return true; }
        public void SetPosition(string id, float x, float y) => Positions[id] = (x, y);
        public void SetSize(string id, float width, float height) => Sizes[id] = (width, height);
        public void SetFill(string id, float red, float green, float blue, float alpha) => Fills[id] = (red, green, blue, alpha);
        public void SetPoints(string id, ReadOnlySpan<float> points) => Points[id] = points.ToArray();
        public void SetRotation(string id, float degrees) => Rotations[id] = degrees;
        public void SetVisible(string id, bool visible) => Visible[id] = visible;
        public bool HasElement(string id) => true;
        public string? GetText(string id) => null;
        public void SetText(string id, string value) { }
        public void SetItemsSource(string id, IEnumerable? items) { }
        public bool IsVisible(string id) => Visible.GetValueOrDefault(id);
        public float? GetWidth(string id) => null;
        public float? GetHeight(string id) => null;
        public float? GetActualWidth(string id) => null;
        public float? GetActualHeight(string id) => null;
        public void SetWidth(string id, float width) { }
        public void SetHeight(string id, float height) { }
        public void SetMargin(string id, float left, float top, float right, float bottom) { }
        public float? GetOpacity(string id) => null;
        public void SetOpacity(string id, float opacity) { }
        public bool IsEnabled(string id) => true;
        public void SetEnabled(string id, bool enabled) { }
        public void SetFontSize(string id, float size) { }
        public float? GetValue(string id) => null;
        public void SetValue(string id, float value) { }
        public bool AddImage(string parentId, string id) => false;
        public void SetImageSource(string id, string source) { }
        public bool RemoveElement(string id) => Elements.Remove(id);
        public void SetStroke(string id, float red, float green, float blue, float alpha, float thickness) { }
        public void SetCornerRadius(string id, float radius) { }
        public void SetScale(string id, float scaleX, float scaleY) { }
        public void SetPathData(string id, string data) { }
        public void RequestSmoothFrames(float seconds) { }
        public bool SmoothFramesRequested => false;
        public bool HasPointer => false;
        public float PointerX => 0;
        public float PointerY => 0;
        public bool PointerDown => false;
    }
}
