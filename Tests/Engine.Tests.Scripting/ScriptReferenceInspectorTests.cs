using System.Text.Json.Serialization;
using Engine.Editor;
using Engine.Editor.Documents;
using Engine.Editor.Inspection;
using Engine.Scene;
using Engine.Scripting;
using Xunit;
using SceneModel = Engine.Scene.Scene;

namespace Engine.Tests.Scripting;

public sealed class ScriptReferenceInspectorTests
{
    private sealed class Marker : Component { }

    private sealed class Links : ScriptBehaviour
    {
        public GameObject? Destination = null;
        public Transform? Anchor { get; set; }
        public Marker? Item { get; set; }
        public Links? Peer { get; set; }
        public Marker?[]? Items = null;
        public List<Links?>? Peers { get; set; }
        public GameObject? InternalSetter { get; internal set; }
        public GameObject? PrivateGetter { private get; set; }
        public readonly Transform? ReadOnly = null;
        [InspectorHidden] public Marker? Hidden { get; set; }
        [SceneIgnore] public Links? Ignored { get; set; }
        [JsonIgnore] public GameObject? JsonIgnored = null;
    }

    private sealed class ReloadedLinks : ScriptBehaviour
    {
        public GameObject? Destination { get; set; }
    }

    private static Script CreateLinks()
    {
        Script script = new();
        script.Instance = new Links { Component = script };
        return script;
    }

    [Fact]
    public void DiscoveryIncludesOnlyEditableReferencesAndLabelsTheirDeclaredTypes()
    {
        var members = ScriptComponentInspector.GetInstanceMembers(typeof(Links));
        var labels = members.ToDictionary(member => member.Name,
            member => ScriptReferenceInspector.TypeLabel(ComponentPropertyInspector.MemberType(member)));
        Assert.Equal(6, labels.Count);
        Assert.Equal("GameObject", labels[nameof(Links.Destination)]);
        Assert.Equal("Transform", labels[nameof(Links.Anchor)]);
        Assert.Equal("Marker", labels[nameof(Links.Item)]);
        Assert.Equal("Links", labels[nameof(Links.Peer)]);
        Assert.Equal("Marker[]", labels[nameof(Links.Items)]);
        Assert.Equal("List<Links>", labels[nameof(Links.Peers)]);
        Assert.DoesNotContain(nameof(ScriptBehaviour.Component), labels.Keys);
        Assert.True(ComponentPropertyInspector.IsSupportedType(typeof(List<Transform>)));
        Assert.True(ComponentPropertyInspector.IsSupportedType(typeof(GameObject[])));
        Assert.True(ComponentPropertyInspector.IsSupportedType(typeof(ScriptBehaviour[])));
        Assert.False(ComponentPropertyInspector.IsSupportedType(typeof(List<List<Links>>)));
    }

    [Fact]
    public void HierarchyDropOffersOnlyAssignableComponentsOrLoadedInstancesInOrder()
    {
        SceneModel scene = new();
        GameObject owner = scene.CreateObject("Candidates");
        Marker marker = owner.AddComponent<Marker>();
        Script first = CreateLinks();
        Script second = CreateLinks();
        owner.AddComponent(first);
        owner.AddComponent<Script>();
        owner.AddComponent(second);
        Assert.Same(owner, Assert.Single(ScriptReferenceInspector.Candidates(owner, typeof(GameObject))));
        Assert.Same(owner.Transform, Assert.Single(ScriptReferenceInspector.Candidates(owner, typeof(Transform))));
        Assert.Same(marker, Assert.Single(ScriptReferenceInspector.Candidates(owner, typeof(Marker))));
        Assert.Equal(new object[] { first.Instance!, second.Instance! }, ScriptReferenceInspector.Candidates(owner, typeof(Links)));
        Assert.Empty(ScriptReferenceInspector.Candidates(owner, typeof(ReloadedLinks)));
        Assert.Equal(4, ScriptReferenceInspector.Candidates(owner, typeof(Component)).Length);
    }

    [Fact]
    public void ComponentDropUsesOnlyTheDraggedComponentAndReturnsTheCorrectIdKind()
    {
        GameObject owner = new SceneModel().CreateObject("Source");
        Marker marker = owner.AddComponent<Marker>();
        Script script = owner.AddComponent(CreateLinks());
        Assert.Equal(owner.Id, ScriptReferenceInspector.ComponentDrop(marker, typeof(GameObject)));
        Assert.Equal(owner.Id, ScriptReferenceInspector.ComponentDrop(script, typeof(Transform)));
        Assert.Equal(marker.Id, ScriptReferenceInspector.ComponentDrop(marker, typeof(Marker)));
        Assert.Equal(script.Id, ScriptReferenceInspector.ComponentDrop(script, typeof(Links)));
        Assert.Null(ScriptReferenceInspector.ComponentDrop(marker, typeof(Links)));
        Assert.Null(ScriptReferenceInspector.ComponentDrop(script, typeof(Marker)));
    }

    [Fact]
    public void HistoryResolvesCurrentMembersAndReferencesAfterSceneRestoreAndScriptReplacement()
    {
        SceneModel scene = new();
        scene.ComponentRegistry.Register(CreateLinks);
        scene.ComponentRegistry.Register(() => new Marker());
        GameObject source = scene.CreateObject("Source");
        GameObject target = scene.CreateObject("Target");
        Script script = CreateLinks();
        Script peer = CreateLinks();
        source.AddComponent(script);
        target.AddComponent(peer);
        Marker marker = target.AddComponent<Marker>();
        Links original = Assert.IsType<Links>(script.Instance);
        original.Destination = source;
        original.Peers = [original, null];
        string directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using EditorContext context = new(new SceneDocument(new DelegatingSceneHost(scene)), directory);
            ComponentPropertyInspector.SetScriptReference(context, script.Id, nameof(Links.Destination), [target.Id]);
            ComponentPropertyInspector.SetScriptReference(context, script.Id, nameof(Links.Peers), [Guid.Empty, peer.Id, peer.Id]);
            ComponentPropertyInspector.SetScriptReference(context, script.Id, nameof(Links.Items), [marker.Id, Guid.Empty]);
            Assert.Same(target, original.Destination);
            Assert.Same(peer.Instance, original.Peers![1]);
            Assert.Same(marker, original.Items![0]);
            original.Peers.Clear();
            context.Document.CaptureSnapshot().Restore();
            SceneModel restored = context.Document.Scene;
            Script current = Assert.IsType<Script>(restored.FindComponentById(script.Id));
            Links links = Assert.IsType<Links>(current.Instance);
            Assert.NotSame(original, links);
            Assert.True(context.Undo());
            Assert.Null(links.Items);
            Assert.True(context.Undo());
            Assert.Same(links, links.Peers![0]);
            Assert.Null(links.Peers[1]);
            Assert.True(context.Redo());
            Links restoredPeer = Assert.IsType<Links>(Assert.IsType<Script>(restored.FindComponentById(peer.Id)).Instance);
            Assert.NotSame(peer.Instance, restoredPeer);
            Assert.Equal(new Links?[] { null, restoredPeer, restoredPeer }, links.Peers);
            Assert.True(context.Redo());
            Assert.Same(restored.FindComponentById(marker.Id), links.Items![0]);
            Assert.NotSame(marker, links.Items[0]);
            Assert.Null(links.Items[1]);
            Assert.True(context.Undo());
            Assert.True(context.Undo());
            ReloadedLinks replacement = new() { Component = current };
            current.Instance = replacement;
            Assert.True(context.Undo());
            Assert.Same(restored.FindById(source.Id), replacement.Destination);
            Assert.True(context.Redo());
            Assert.Same(restored.FindById(target.Id), replacement.Destination);
            ComponentPropertyInspector.SetScriptReference(context, script.Id, nameof(Links.Destination), [Guid.Empty]);
            Assert.Null(replacement.Destination);
            Assert.True(context.Undo());
            Assert.Same(restored.FindById(target.Id), replacement.Destination);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
