using Engine.Editor.Models;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class ProjectAssetImporterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EngineImportTests", Guid.NewGuid().ToString("N"));

    public ProjectAssetImporterTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void FilesAreCopiedWithoutOverwritingAndKeepTheirSource()
    {
        string source = Path.Combine(_root, "source");
        string destination = Path.Combine(_root, "destination");
        Directory.CreateDirectory(source);
        Directory.CreateDirectory(destination);
        string input = Path.Combine(source, "image.png");
        File.WriteAllText(input, "imported");
        File.WriteAllText(Path.Combine(destination, "image.png"), "existing");
        Directory.CreateDirectory(Path.Combine(destination, "image (1).png"));

        string output = ProjectAssetImporter.Import(input, destination);

        Assert.Equal("image (2).png", Path.GetFileName(output));
        Assert.Equal("imported", File.ReadAllText(output));
        Assert.Equal("imported", File.ReadAllText(input));
        Assert.Equal("existing", File.ReadAllText(Path.Combine(destination, "image.png")));
    }

    [Fact]
    public void DirectoryIsCopiedRecursivelyUnderUniqueName()
    {
        string source = Path.Combine(_root, "assets");
        string destination = Path.Combine(_root, "destination");
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        Directory.CreateDirectory(Path.Combine(destination, "assets"));
        File.WriteAllText(Path.Combine(source, "nested", "data.txt"), "content");
        File.WriteAllText(Path.Combine(destination, "assets", "existing.txt"), "untouched");

        string output = ProjectAssetImporter.Import(source, destination);

        Assert.Equal("assets (1)", Path.GetFileName(output));
        Assert.Equal("content", File.ReadAllText(Path.Combine(output, "nested", "data.txt")));
        Assert.True(File.Exists(Path.Combine(source, "nested", "data.txt")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(destination, "assets", "existing.txt")));
    }

    [Fact]
    public void RejectsDirectoryCopiedIntoItselfOrDescendant()
    {
        string source = Path.Combine(_root, "assets");
        string nested = Path.Combine(source, "nested");
        Directory.CreateDirectory(nested);
        Assert.Throws<IOException>(() => ProjectAssetImporter.Import(source, source));
        Assert.Throws<IOException>(() => ProjectAssetImporter.Import(source, nested));
        Assert.Empty(Directory.GetFileSystemEntries(nested));
    }

    [Fact]
    public void MissingSourceReportsErrorWithoutCreatingOutput()
    {
        string destination = Path.Combine(_root, "destination");
        Directory.CreateDirectory(destination);
        Assert.Throws<FileNotFoundException>(() => ProjectAssetImporter.Import(Path.Combine(_root, "missing.txt"), destination));
        Assert.Empty(Directory.GetFileSystemEntries(destination));
    }
}
