using System.Reflection;
using System.Text.Json;
using Engine.Editor;
using Engine.Scripting;
using Xunit;

namespace Engine.Tests.Rendering;

public sealed class ProjectSwitchPreparationTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("project-switch-prepare-").FullName;

    private string ProjectPath => Path.Combine(_root, "Game.project");

    [Theory]
    [InlineData("{", "{\"version\":2,\"objects\":[]}")]
    [InlineData("{}", "{")]
    [InlineData("{}", "{\"version\":2,\"objects\":{}}")]
    public void InvalidProjectOrSceneJsonIsRejected(string settings, string scene)
    {
        File.WriteAllText(ProjectPath, settings);
        WriteScene(scene);
        using ScriptingModule scripting = NewScripting();

        Assert.ThrowsAny<JsonException>(() => ProjectSwitchPreparation.Prepare(ProjectPath, scripting));
    }

    [Fact]
    public void CandidateScriptCompilationFailureIsRejected()
    {
        File.WriteAllText(ProjectPath, "{}");
        WriteScript("public class Broken : ScriptBehaviour { invalid }");
        using ScriptingModule scripting = NewScripting();

        var error = Assert.Throws<InvalidOperationException>(() => ProjectSwitchPreparation.Prepare(ProjectPath, scripting));
        Assert.Contains("Broken.cs", error.Message);
    }

    [Fact]
    public void CandidateScriptPropertyDeserializationFailureIsRejected()
    {
        File.WriteAllText(ProjectPath, "{}");
        WriteScene("""
            {"version":2,"objects":[{"name":"Actor","components":[{"type":"Broken","properties":{"Count":"not an integer"}}]}]}
            """);
        WriteScript("public class Broken : ScriptBehaviour { public int Count { get; set; } }");
        using ScriptingModule scripting = NewScripting();

        var error = Assert.Throws<InvalidOperationException>(() => ProjectSwitchPreparation.Prepare(ProjectPath, scripting));
        Assert.Contains("Broken.Count", error.Message);
        Assert.IsAssignableFrom<JsonException>(error.InnerException);
    }

    [Fact]
    public void CandidateScriptConstructorFailureIsRejected()
    {
        File.WriteAllText(ProjectPath, "{}");
        WriteScene("""
            {"version":2,"objects":[{"name":"Actor","components":[{"type":"Broken"}]}]}
            """);
        WriteScript("""
            public class Broken : ScriptBehaviour
            {
                public Broken() => throw new InvalidOperationException("candidate constructor");
            }
            """);
        using ScriptingModule scripting = NewScripting();

        var error = Assert.Throws<TargetInvocationException>(() => ProjectSwitchPreparation.Prepare(ProjectPath, scripting));
        Assert.Equal("candidate constructor", Assert.IsType<InvalidOperationException>(error.InnerException).Message);
    }

    private ScriptingModule NewScripting() => new(Path.Combine(_root, "Current", "Scripts"));

    private void WriteScene(string scene) => File.WriteAllText(Path.Combine(_root, "Game.scene"), scene);

    private void WriteScript(string source)
    {
        string scripts = Path.Combine(_root, "Scripts");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "Broken.cs"), source);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
