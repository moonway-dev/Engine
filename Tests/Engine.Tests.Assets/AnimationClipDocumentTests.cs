using Engine.Animation;
using Engine.Assets;
using Engine.Editor.Documents;
using Engine.Mathematics;
using Engine.Scene;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class AnimationClipDocumentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EngineClipDocumentTests", Guid.NewGuid().ToString("N"));

    public AnimationClipDocumentTests()
    {
        Directory.CreateDirectory(_root);
    }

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

    private (AnimationClipAssetStore Store, AnimationClipDocument Document) Open()
    {
        AnimationClipAssetStore store = new(_root);
        AnimationClipAsset asset = new()
        {
            Name = "Hop",
            Times = [0f, 1f],
            Tracks =
            [
                new AnimationTrackAsset
                {
                    Joint = 0,
                    JointName = "Root",
                    Translations = [Vector3.Zero, new Vector3(0f, 2f, 0f)],
                    Rotations = [Quaternion.Identity, Quaternion.Identity],
                    Scales = [Vector3.One, Vector3.One],
                },
            ],
        };
        AssetReference reference = store.Create(Path.Combine(_root, "hop.anim"), asset);
        return (store, new AnimationClipDocument(store, reference));
    }

    [Fact]
    public void EditTracksDirtyStateAndUndo()
    {
        (AnimationClipAssetStore store, AnimationClipDocument document) = Open();
        using (document)
        {
            Assert.False(document.IsDirty);
            Assert.Equal(2, document.Working.KeyCount);

            document.Edit("Insert Key", value => value.InsertTime(0.5f), false);
            Assert.True(document.IsDirty);
            Assert.Equal(3, document.Working.KeyCount);
            Assert.True(document.History.CanUndo);

            Assert.True(document.History.Undo());
            Assert.Equal(2, document.Working.KeyCount);
            Assert.False(document.IsDirty);

            Assert.True(document.History.Redo());
            Assert.Equal(3, document.Working.KeyCount);

            document.Save();
            Assert.False(document.IsDirty);
            Assert.Equal(3, store.Load(document.Reference).KeyCount);
        }
    }

    [Fact]
    public void EditIgnoresNoOpsAndInvalidStates()
    {
        (_, AnimationClipDocument document) = Open();
        using (document)
        {
            document.Edit("Move Key", value => value.MoveTime(0, 0f), false);
            Assert.False(document.IsDirty);

            document.Edit("Delete Key", value => value.RemoveTime(1), false);
            Assert.True(document.IsDirty);
            Assert.Single(document.Working.Times);
        }
    }

    [Fact]
    public void PreviewSamplesTheEditedClip()
    {
        (_, AnimationClipDocument document) = Open();
        using (document)
        {
            Skeleton skeleton = new(
                "Rig",
                ["Root", "Tip"],
                [-1, 0],
                [
                    new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One),
                    new JointRestPose(new Vector3(0f, 1f, 0f), Quaternion.Identity, Vector3.One),
                ]);
            document.BindSkeleton(skeleton);
            document.PreviewTime = 0.5f;

            AnimationClip clip = document.PreviewClip();

            Assert.Equal(2, clip.JointCount);
            AnimationPose pose = new(skeleton);
            AnimationSampler.Sample(clip, document.PreviewTime, pose);
            Assert.Equal(1f, pose.Translations[0].Y, 4);
        }
    }

    [Fact]
    public void PreviewClipRefreshesAfterEdits()
    {
        (_, AnimationClipDocument document) = Open();
        using (document)
        {
            document.PreviewTime = 1f;
            AnimationClip before = document.PreviewClip();
            document.Edit("Set Key", value => value.SetKey(0, 1, new Vector3(0f, 8f, 0f), Quaternion.Identity, Vector3.One), false);

            AnimationClip after = document.PreviewClip();

            Assert.NotSame(before, after);
            Skeleton skeleton = new(
                "Rig",
                ["Root"],
                [-1],
                [new JointRestPose(Vector3.Zero, Quaternion.Identity, Vector3.One)]);
            AnimationPose pose = new(skeleton);
            AnimationSampler.Sample(after, 0.5f, pose);
            Assert.Equal(4f, pose.Translations[0].Y, 4);
        }
    }

    [Fact]
    public void AdvanceRespectsLoopAndPlaybackState()
    {
        (_, AnimationClipDocument document) = Open();
        using (document)
        {
            document.Advance(0.5f);
            Assert.Equal(0f, document.PreviewTime, 4);

            document.Playing = true;
            document.Advance(0.25f);
            Assert.Equal(0.25f, document.PreviewTime, 4);
            document.Advance(0.25f);
            Assert.Equal(0.5f, document.PreviewTime, 4);
            document.Advance(0.75f);
            Assert.Equal(0.25f, document.PreviewTime, 4);

            document.Loop = false;
            document.Advance(5f);
            Assert.Equal(1f, document.PreviewTime, 4);
        }
    }
}
