using Engine.Animation;
using Engine.Assets;
using Engine.Editor.Documents;
using Engine.Editor.Editing;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class AnimationGraphEditingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EngineGraphEditingTests", Guid.NewGuid().ToString("N"));

    public AnimationGraphEditingTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private AnimationLibraryDocument Document()
    {
        AnimationLibraryAssetStore store = new(_root);
        AnimationLibraryAsset asset = new() { Name = "Hero" };
        asset.Graph = new AnimationGraph();
        store.Create("Hero.animlib", asset);
        return new AnimationLibraryDocument(store, new AssetReference("Hero.animlib"));
    }

    [Fact]
    public void NodesCanBeAddedRenamedDuplicatedAndDeleted()
    {
        using AnimationLibraryDocument document = Document();
        AnimationGraphNode idle = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Clip, 40f, 40f);
        Assert.Equal(idle.Name, document.SelectedNode);
        Assert.False(document.Working.Graph!.Nodes.Count == 0);
        AnimationGraphNode blend = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Blend2, 240f, 40f);
        AnimationGraphNode output = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Output, 440f, 40f);
        Assert.Equal(output.Name, document.SelectedNode);

        Assert.Equal(new string[] { "Clip", "Blend2", "Output" }, document.Working.Graph!.Nodes.Select(node => node.Name));
        Assert.Equal("Output", document.Working.Graph.Root);

        AnimationGraphEditing.Connect(document, 0, idle.Name, blend.Name);
        AnimationGraphEditing.Connect(document, 0, blend.Name, output.Name);
        Assert.Equal(idle.Name, document.Working.Graph.Find(blend.Name)!.In);
        Assert.Equal(blend.Name, document.Working.Graph.Find(output.Name)!.In);

        AnimationGraphEditing.RenameNode(document, 0, idle.Name, "Idle");
        Assert.NotNull(document.Working.Graph.Find("Idle"));
        Assert.Equal("Idle", document.Working.Graph.Find(blend.Name)!.In);
        document.SelectedNode = "Idle";

        AnimationGraphEditing.DuplicateNode(document, 0, "Idle");
        Assert.Equal(4, document.Working.Graph.Nodes.Count);

        AnimationGraphEditing.RemoveNode(document, 0, "Idle");
        Assert.Null(document.Working.Graph.Find("Idle"));
        Assert.Equal(string.Empty, document.Working.Graph.Find(blend.Name)!.In);
        Assert.Equal(string.Empty, document.SelectedNode);
    }

    [Fact]
    public void DeletingAStateMachineStateDropsItsTransitions()
    {
        using AnimationLibraryDocument document = Document();
        AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Clip, 0f, 0f);
        AnimationGraphNode machine = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.StateMachine, 240f, 0f);
        AnimationGraphEditing.AddState(document, 0, machine.Name, "Clip");
        Assert.Equal("Clip", document.Working.Graph!.Find(machine.Name)!.StartState);

        AnimationGraphEditing.RemoveState(document, 0, machine.Name, 0);

        AnimationGraphNode updated = document.Working.Graph.Find(machine.Name)!;
        Assert.Empty(updated.Points);
        Assert.Equal(string.Empty, updated.StartState);
        Assert.Empty(updated.Transitions);
    }

    [Fact]
    public void TransitionsAndPointsAreEditedThroughTheDocument()
    {
        using AnimationLibraryDocument document = Document();
        AnimationGraphNode clip = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Clip, 0f, 0f);
        AnimationGraphNode machine = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.StateMachine, 240f, 0f);
        AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Clip, 0f, 120f);
        string second = document.Working.Graph!.Nodes[2].Name;
        AnimationGraphEditing.AddState(document, 0, machine.Name, clip.Name);
        AnimationGraphEditing.AddState(document, 0, machine.Name, second);
        AnimationGraphEditing.SetStartState(document, 0, machine.Name, clip.Name);
        AnimationGraphEditing.AddTransition(document, 0, machine.Name, clip.Name, second);
        AnimationGraphEditing.EditTransition(document, 0, machine.Name, 0, transition =>
        {
            transition.XfadeTime = 0.4f;
            transition.SwitchMode = AnimationNodeStateMachineSwitchMode.Sync;
            transition.AdvanceCondition = "parameters/go";
        });

        AnimationGraphTransition stored = document.Working.Graph.Find(machine.Name)!.Transitions[0];
        Assert.Equal(clip.Name, stored.From);
        Assert.Equal(second, stored.To);
        Assert.Equal(0.4f, stored.XfadeTime, 4);
        Assert.Equal(AnimationNodeStateMachineSwitchMode.Sync, stored.SwitchMode);
        Assert.Equal("parameters/go", stored.AdvanceCondition);

        AnimationGraphEditing.RemoveTransition(document, 0, machine.Name, 0);
        Assert.Empty(document.Working.Graph.Find(machine.Name)!.Transitions);
    }

    [Fact]
    public void LayersCanBeAddedConfiguredAndRemoved()
    {
        using AnimationLibraryDocument document = Document();
        AnimationGraphEditing.AddLayer(document, "Arms", AnimationLayerBlendMode.Override);
        AnimationGraphEditing.AddLayer(document, "Arms", AnimationLayerBlendMode.Additive);

        Assert.Equal(3, document.LayerCount);
        Assert.Equal("Arms", document.Working.Layers[0].Name);
        Assert.Equal("Arms1", document.Working.Layers[1].Name);
        Assert.Equal(AnimationLayerBlendMode.Additive, document.Working.Layers[1].BlendMode);

        AnimationGraphEditing.EditLayer(document, 2, "Layer Weight", layer => layer.Weight = 0.25f);
        AnimationGraphEditing.EditLayer(document, 2, "Layer Mask", layer => layer.MaskJoints = ["Head", "Neck"]);
        Assert.Equal(0.25f, document.Working.Layers[1].Weight, 4);
        Assert.Equal(new string[] { "Head", "Neck" }, document.Working.Layers[1].MaskJoints);

        AnimationLibraryAsset stored = new AnimationLibraryAssetStore(_root).Load(new AssetReference("Hero.animlib"));
        stored.Validate();
        Assert.Equal(string.Empty, stored.Graph?.Validate() ?? "no graph");

        AnimationGraphEditing.RemoveLayer(document, 2);
        Assert.Equal(2, document.LayerCount);
    }

    [Fact]
    public void EditsAreUndoableAndSavingClearsTheDirtyFlag()
    {
        using AnimationLibraryDocument document = Document();
        AnimationGraphNode clip = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Clip, 0f, 0f);
        AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Output, 240f, 0f);

        Assert.True(document.IsDirty);
        Assert.True(document.History.CanUndo);

        document.History.Undo();
        Assert.Single(document.Working.Graph!.Nodes);
        Assert.Equal(clip.Name, document.Working.Graph.Nodes[0].Name);

        document.History.Redo();
        Assert.Equal(2, document.Working.Graph.Nodes.Count);

        document.Save();
        Assert.False(document.IsDirty);

        AnimationLibraryAsset stored = new AnimationLibraryAssetStore(_root).Load(new AssetReference("Hero.animlib"));
        Assert.Equal(2, stored.Graph!.Nodes.Count);
        stored.Validate();
        Assert.Equal(string.Empty, stored.Graph?.Validate() ?? "no graph");
    }

    [Fact]
    public void MovingANodeIsUndoneAsAWholeStep()
    {
        using AnimationLibraryDocument document = Document();
        AnimationGraphNode node = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Clip, 0f, 0f);
        document.Save();
        AnimationLibraryAsset before = document.Snapshot();

        document.Working.Graph!.Find(node.Name)!.X = 120f;
        document.Working.Graph.Find(node.Name)!.Y = 60f;
        document.PushSnapshot("Move Node", before);

        Assert.True(document.IsDirty);
        Assert.Equal(120f, document.Working.Graph.Find(node.Name)!.X, 4);

        document.History.Undo();
        Assert.Equal(0f, document.Working.Graph!.Find(node.Name)!.X, 4);
        Assert.Equal(0f, document.Working.Graph.Find(node.Name)!.Y, 4);
    }

    [Fact]
    public void EditingAnInvalidGraphIsRejected()
    {
        using AnimationLibraryDocument document = Document();
        AnimationGraphNode clip = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Clip, 0f, 0f);
        AnimationGraphNode blend = AnimationGraphEditing.AddNode(document, 0, AnimationGraphNodeType.Blend2, 240f, 0f);
        AnimationGraphEditing.Connect(document, 0, clip.Name, blend.Name);
        document.Save();
        AnimationLibraryAsset before = document.Snapshot();

        document.Working.Graph!.Find(blend.Name)!.In = "Missing";

        Assert.Throws<InvalidDataException>(() =>
        {
            AnimationLibraryAsset candidate = document.Working.Clone();
            candidate.Validate();
        });
        Assert.Equal(clip.Name, before.Graph!.Find(blend.Name)!.In);
    }
}
