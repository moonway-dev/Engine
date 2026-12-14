using Engine.Assets;
using Engine.Backends.Null;
using Engine.Core;
using Engine.Editor;
using Engine.Editor.Commands;
using Engine.Editor.Documents;
using Engine.Editor.DragDrop;
using Engine.Editor.Inspection;
using Engine.Editor.Models;
using Engine.Rendering;
using Engine.Scene;
using Xunit;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Tests.Rendering;

public sealed class ComponentPropertyInspectorTests
{
    private sealed class FloatComponent : Component
    {
        public float Value { get; set; }
    }

    [Fact]
    public void FloatValueConversion_PreservesPropertyType()
    {
        object single = ComponentPropertyInspector.ConvertFloatValue(1.25f, typeof(float));
        object doubleValue = ComponentPropertyInspector.ConvertFloatValue(1.25f, typeof(double));
        FloatComponent component = new() { Value = (float)single };
        typeof(FloatComponent).GetProperty(nameof(FloatComponent.Value))!.SetValue(component, single);

        Assert.IsType<float>(single);
        Assert.IsType<double>(doubleValue);
        Assert.Equal(1.25f, component.Value);
    }
}

public sealed class EditorCommandHistoryTests
{
    [Fact]
    public void ExecuteUndoRedo_TracksSavePoint()
    {
        int value = 0;
        CommandHistory history = new();
        history.Reset();

        history.Execute(new PropertyCommand<int>("Set value", "value", () => value, next => value = next, 0, 1));
        Assert.Equal(1, value);
        Assert.True(history.CanUndo);
        Assert.False(history.IsAtSavePoint);

        Assert.True(history.Undo());
        Assert.Equal(0, value);
        Assert.True(history.IsAtSavePoint);

        Assert.True(history.Redo());
        Assert.Equal(1, value);
        Assert.False(history.IsAtSavePoint);

        history.MarkSavePoint();
        Assert.True(history.IsAtSavePoint);
        Assert.True(history.Undo());
        Assert.False(history.IsAtSavePoint);
    }

    [Fact]
    public void MergeableCommands_MergeUntilBoundaryAndPreserveOriginalBeforeValue()
    {
        int value = 0;
        CommandHistory history = new();
        history.Reset();

        history.Execute(new PropertyCommand<int>("Drag", "value", () => value, next => value = next, value, 1));
        history.Execute(new PropertyCommand<int>("Drag", "value", () => value, next => value = next, value, 2));
        history.Execute(new PropertyCommand<int>("Drag", "value", () => value, next => value = next, value, 3));

        Assert.Equal(1, history.UndoCount);
        Assert.Equal(3, value);
        history.Undo();
        Assert.Equal(0, value);
        history.Redo();
        Assert.Equal(3, value);

        history.EndMergeGroup();
        history.Execute(new PropertyCommand<int>("Drag", "value", () => value, next => value = next, value, 4));
        Assert.Equal(2, history.UndoCount);
    }

    [Fact]
    public void NewCommandAfterUndo_ClearsRedoBranch()
    {
        int value = 0;
        CommandHistory history = new();
        history.Reset();
        history.Execute(new PropertyCommand<int>("First", "first", () => value, next => value = next, value, 1));
        history.Execute(new PropertyCommand<int>("Second", "second", () => value, next => value = next, value, 2));
        history.Undo();
        Assert.True(history.CanRedo);

        history.Execute(new PropertyCommand<int>("Branch", "branch", () => value, next => value = next, value, 9));

        Assert.False(history.CanRedo);
        Assert.Equal(9, value);
    }
}

public sealed class SceneDocumentEditorTests
{
    private sealed class TestEditorObject : IEditorObject
    {
        public string Title => "Test asset";
        public CommandHistory History { get; } = new();
        public int SaveCount { get; private set; }

        public void Save()
        {
            SaveCount++;
            History.MarkSavePoint();
        }
    }

    [Fact]
    public void EditorObjectUsesItsOwnHistoryAndSavesThroughInterface()
    {
        string directory = CreateTempDirectory();
        try
        {
            SceneModel scene = new("Main");
            DelegatingSceneHost host = new(scene);
            using SceneDocument document = new(host, scene);
            using EditorContext context = new(document, directory);
            TestEditorObject asset = new();
            context.SelectEditorObject(asset);
            Assert.Same(asset.History, context.History);
            Assert.Equal(asset.Title, context.ActiveTitle);
            context.SaveActive();

            int value = 0;
            context.History.Execute(new PropertyCommand<int>("Change asset", "value", () => value, next => value = next, 0, 1));
            Assert.True(context.Undo());
            Assert.Equal(0, value);
            Assert.True(context.Redo());
            Assert.Equal(1, value);
            context.SelectScene();
            Assert.Same(document.History, context.History);
            context.SaveAll();
            Assert.Equal(2, asset.SaveCount);
            Assert.True(asset.History.IsAtSavePoint);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void SaveAsEditUndoRedo_UpdatesPathAndDirtyState()
    {
        string directory = CreateTempDirectory();
        try
        {
            SceneModel scene = new("Main");
            GameObject gameObject = scene.CreateObject("Original");
            DelegatingSceneHost host = new(scene);
            using SceneDocument document = new(host, scene);
            string path = Path.Combine(directory, "main.scene");

            document.SaveAs(path);
            Assert.Equal(Path.GetFullPath(path), document.Path);
            Assert.False(document.IsDirty);

            document.Execute(new PropertyCommand<string>(
                "Rename",
                (gameObject.Id, "Name"),
                () => document.Scene.FindById(gameObject.Id)!.Name,
                value => document.Scene.FindById(gameObject.Id)!.Name = value,
                "Original",
                "Changed"));
            Assert.True(document.IsDirty);
            Assert.Equal("Changed", document.Scene.FindById(gameObject.Id)!.Name);

            document.Undo();
            Assert.False(document.IsDirty);
            Assert.Equal("Original", document.Scene.FindById(gameObject.Id)!.Name);

            document.Redo();
            Assert.True(document.IsDirty);
            document.Save();
            Assert.False(document.IsDirty);
            Assert.Equal("Changed", SceneManager.Load(path).FindById(gameObject.Id)!.Name);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void NewAndOpen_ReplaceHostSceneAndResetHistorySelectionAndPath()
    {
        string directory = CreateTempDirectory();
        try
        {
            SceneModel initial = new("Initial");
            GameObject selected = initial.CreateObject("Selected");
            SceneModel stored = new("Stored");
            stored.CreateObject("Loaded");
            string path = Path.Combine(directory, "stored.scene");
            stored.Save(path);
            DelegatingSceneHost host = new(initial);
            using SceneDocument document = new(host, initial);
            document.Select(selected);
            document.Execute(new PropertyCommand<string>("Rename", "name", () => selected.Name, value => selected.Name = value, selected.Name, "Dirty"));

            document.New("Fresh");
            Assert.Same(document.Scene, host.ActiveScene);
            Assert.Equal("Fresh", document.Scene.Name);
            Assert.Null(document.Path);
            Assert.Null(document.SelectedObject);
            Assert.False(document.IsDirty);
            Assert.False(document.History.CanUndo);

            document.Open(path);
            Assert.Same(document.Scene, host.ActiveScene);
            Assert.Equal("Stored", document.Scene.Name);
            Assert.NotNull(document.Scene.FindByName("Loaded"));
            Assert.Equal(Path.GetFullPath(path), document.Path);
            Assert.False(document.IsDirty);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void HierarchyCommands_UndoStructuralOperationsViaSnapshots()
    {
        SceneModel scene = new("Hierarchy");
        DelegatingSceneHost host = new(scene);
        using SceneDocument document = new(host, scene);
        HierarchyCommands hierarchy = new(document);

        GameObject parent = hierarchy.Create("Parent");
        Guid parentId = parent.Id;
        GameObject child = hierarchy.Create("Child", parent);
        Guid childId = child.Id;
        hierarchy.Rename(child, "Renamed");
        hierarchy.Reparent(child, null);

        Assert.Null(document.Scene.FindById(childId)!.Parent);
        document.Undo();
        Assert.Equal(parentId, document.Scene.FindById(childId)!.Parent!.Id);
        document.Undo();
        Assert.Equal("Child", document.Scene.FindById(childId)!.Name);

        GameObject duplicate = hierarchy.Duplicate(document.Scene.FindById(parentId))!;
        Guid duplicateId = duplicate.Id;
        Assert.NotEqual(parentId, duplicateId);
        Assert.NotNull(document.Scene.FindById(duplicateId));
        hierarchy.Delete(document.Scene.FindById(duplicateId));
        Assert.Null(document.Scene.FindById(duplicateId));
        document.Undo();
        Assert.NotNull(document.Scene.FindById(duplicateId));
    }

    [Fact]
    public void HierarchyCreatesAnUndoablePrimitiveWithoutProjectFiles()
    {
        string directory = CreateTempDirectory();
        try
        {
            using NullDevice device = new();
            using AssetDatabase assets = new(device, directory);
            SceneModel scene = new("Primitives");
            scene.ComponentRegistry.Register(() => new MeshRenderer());
            using SceneDocument document = new(new DelegatingSceneHost(scene), scene);
            HierarchyCommands hierarchy = new(document);
            GameObject parent = hierarchy.Create("Parent");
            string key = PrimitiveMeshAssets.EngineKey("unit_box");
            Assert.Equal("engine:primitives/unit_box.obj", key);
            Mesh model = assets.LoadMesh(key);
            Assert.Same(model, assets.LoadMesh("unit_box"));
            Assert.Same(model, assets.LoadMesh("Models/Primitives/unit_box.obj"));
            PhysicsMeshData collision = Assert.IsType<PhysicsMeshData>(assets.RequestPhysicsMesh("unit_box"));
            Assert.Equal(36, collision.Indices.Length);
            Assert.Same(collision, assets.RequestPhysicsMesh(key));

            GameObject created = hierarchy.Create("Cube", parent, item => item.AddComponent<MeshRenderer>().ResourceKey = key);
            Assert.Equal(parent.Id, created.Parent?.Id);
            Assert.Equal(key, created.GetComponent<MeshRenderer>()?.ResourceKey);
            Assert.True(document.Undo());
            Assert.Null(document.Scene.FindById(created.Id));
            Assert.True(document.Redo());
            Assert.Equal(key, document.Scene.FindById(created.Id)?.GetComponent<MeshRenderer>()?.ResourceKey);
            Assert.False(Directory.Exists(Path.Combine(directory, "Models")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void PhysicsMeshForObjectUsesTheRendererOwnMeshInObjectSpace()
    {
        string directory = CreateTempDirectory();
        try
        {
            using NullDevice device = new();
            using AssetDatabase assets = new(device, directory);
            SceneModel scene = new("Mesh");
            scene.ComponentRegistry.Register(() => new MeshRenderer());
            string key = PrimitiveMeshAssets.EngineKey("unit_box");
            assets.LoadMesh(key);
            GameObject box = scene.CreateObject("Box");
            box.Transform.LocalPosition = new Engine.Mathematics.Vector3(4f, 2f, -3f);
            box.AddComponent<MeshRenderer>().ResourceKey = key;

            PhysicsMeshData collision = Assert.IsType<PhysicsMeshData>(assets.RequestPhysicsMesh(box));

            Assert.Equal(36, collision.Indices.Length);
            Assert.All(collision.Vertices, vertex => Assert.InRange(MathF.Abs(vertex.X), 0.49f, 0.51f));
            Assert.All(collision.Vertices, vertex => Assert.InRange(MathF.Abs(vertex.Y), 0.49f, 0.51f));
            Assert.All(collision.Vertices, vertex => Assert.InRange(MathF.Abs(vertex.Z), 0.49f, 0.51f));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static string CreateTempDirectory()
    {
        string path = Path.Combine(Path.GetTempPath(), "EngineEditorTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}

public sealed class PrefabSceneDocumentTests
{
    [Fact]
    public void OpenPrefabEditSaveAndClose_PreservesPrefabIdsAndRestoresSceneHistory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EnginePrefabDocumentTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            SceneModel mainScene = new("Main");
            GameObject selected = mainScene.CreateObject("Selected");
            DelegatingSceneHost host = new(mainScene);
            using SceneDocument document = new(host, mainScene);
            string mainPath = Path.Combine(directory, "main.scene");
            document.SaveAs(mainPath);
            document.Select(selected);
            document.Execute(new PropertyCommand<string>(
                "Rename scene object",
                (selected.Id, nameof(GameObject.Name)),
                () => document.Scene.FindById(selected.Id)!.Name,
                value => document.Scene.FindById(selected.Id)!.Name = value,
                "Selected",
                "Scene selection"));
            document.Save();
            CommandHistory mainHistory = document.History;

            SceneModel prefabSource = new("Prefab Source");
            GameObject prefabRoot = prefabSource.CreateObject("Car");
            GameObject wheel = prefabSource.CreateObject("Wheel", prefabRoot);
            Guid rootId = prefabRoot.Id;
            Guid wheelId = wheel.Id;
            string prefabPath = Path.Combine(directory, "car.prefab");
            PrefabAsset.Capture(prefabRoot, "car").Save(prefabPath);

            document.OpenPrefab(prefabPath);

            Assert.True(document.IsEditingPrefab);
            Assert.NotSame(mainHistory, document.History);
            Assert.Equal(rootId, document.SelectedObject!.Id);
            Assert.Equal(wheelId, document.Scene.FindById(wheelId)!.Id);
            Assert.Equal(SkyboxMode.SolidColor, document.Scene.SkyboxMode);
            Assert.Equal(new Engine.Mathematics.Vector4(0.18f, 0.32f, 0.55f, 1f), document.Scene.SkyColor);

            document.Execute(new PropertyCommand<string>(
                "Rename wheel",
                (wheelId, nameof(GameObject.Name)),
                () => document.Scene.FindById(wheelId)!.Name,
                value => document.Scene.FindById(wheelId)!.Name = value,
                "Wheel",
                "Rear Wheel"));
            Assert.True(document.IsDirty);
            document.Save();
            Assert.False(document.IsDirty);

            SceneModel savedPrefab = PrefabAsset.Load(prefabPath).Snapshot.Restore(CloneIdPolicy.PreserveIds, document.Scene.ComponentRegistry).Scene;
            Assert.Equal(rootId, savedPrefab.FindById(rootId)!.Id);
            Assert.Equal("Rear Wheel", savedPrefab.FindById(wheelId)!.Name);

            document.ClosePrefab();

            Assert.False(document.IsEditingPrefab);
            Assert.Same(mainScene, host.ActiveScene);
            Assert.Equal(Path.GetFullPath(mainPath), document.Path);
            Assert.Equal(selected.Id, document.SelectedObject!.Id);
            Assert.Same(mainHistory, document.History);
            Assert.True(document.History.CanUndo);
            Assert.False(document.IsDirty);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ClosePrefab_RejectsUnsavedEditsAndKeepsPrefabOpen()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EnginePrefabDocumentTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            SceneModel mainScene = new("Main");
            using SceneDocument document = new(new DelegatingSceneHost(mainScene), mainScene);
            SceneModel source = new("Source");
            GameObject root = source.CreateObject("Root");
            string prefabPath = Path.Combine(directory, "root.prefab");
            PrefabAsset.Capture(root, "root").Save(prefabPath);
            document.OpenPrefab(prefabPath);
            Guid rootId = root.Id;
            document.Execute(new PropertyCommand<string>(
                "Rename root",
                (rootId, nameof(GameObject.Name)),
                () => document.Scene.FindById(rootId)!.Name,
                value => document.Scene.FindById(rootId)!.Name = value,
                "Root",
                "Edited"));

            Assert.Throws<InvalidOperationException>(document.ClosePrefab);
            Assert.True(document.IsEditingPrefab);
            Assert.True(document.IsDirty);
            Assert.Equal("Edited", document.Scene.FindById(rootId)!.Name);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}

public sealed class EditorFilterModelTests
{
    [Fact]
    public void ProjectBrowser_RefreshClassifiesAndFiltersAssets()
    {
        string directory = Path.Combine(Path.GetTempPath(), "EngineProjectBrowserTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "Scenes"));
        Directory.CreateDirectory(Path.Combine(directory, "Models"));
        try
        {
            File.WriteAllText(Path.Combine(directory, "Scenes", "main.scene"), "{}");
            File.WriteAllText(Path.Combine(directory, "Models", "cube.obj"), string.Empty);
            File.WriteAllText(Path.Combine(directory, "readme.txt"), string.Empty);
            ProjectBrowserModel model = new(directory);

            model.Refresh();
            Assert.Contains(model.EnumerateVisible(), entry => entry.RelativePath == "Scenes/main.scene" && entry.Kind == AssetKind.Scene);
            Assert.Contains(model.EnumerateVisible(), entry => entry.RelativePath == "Models/cube.obj" && entry.Kind == AssetKind.Mesh);

            model.Filter = "cube";
            AssetEntry entry = Assert.Single(model.EnumerateVisible());
            Assert.Equal(AssetKind.Mesh, entry.Kind);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void ConsoleFilter_AppliesLevelCategoryAndText()
    {
        ConsoleFilterModel filter = new();
        LogEntry info = new(DateTimeOffset.Now, LogLevel.Information, "Renderer", "Frame ready");
        LogEntry error = new(DateTimeOffset.Now, LogLevel.Error, "Assets", "Texture missing");
        filter.SetLevelEnabled(LogLevel.Information, false);
        filter.Category = "asset";
        filter.Text = "missing";

        Assert.False(filter.Matches(info));
        Assert.True(filter.Matches(error));
        filter.SetLevelEnabled(LogLevel.Error, false);
        Assert.False(filter.Matches(error));
    }

    [Fact]
    public void TypedAssetPayload_RoundTripsKindAndRelativePath()
    {
        AssetDragPayload source = new(AssetKind.Texture, "Textures/brick.png");
        Assert.True(AssetDragPayload.TryParse(source.Serialize(), out AssetDragPayload parsed));
        Assert.Equal(source, parsed);
        Assert.False(AssetDragPayload.TryParse("invalid", out _));
    }
}
