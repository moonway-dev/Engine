namespace Engine.Tests.Scripting;

using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Engine.Core;
using Engine.Mathematics;
using Engine.Scene;
using SceneModel = Engine.Scene.Scene;
using Engine.Scripting;
using Xunit;

internal sealed record ScriptSceneProbe([property: JsonPropertyName("value")] int Value);

internal sealed class ScriptFieldProbe
{
    public ScriptSceneProbe? Field;
}

[JsonSerializable(typeof(ScriptSceneProbe))]
internal partial class ScriptSceneTestJsonContext : JsonSerializerContext;

public sealed class ScriptCompilerTests : IDisposable
{
    private readonly string _root;

    public ScriptCompilerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "engine-script-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Compile_ReferencesProjectManagedDll()
    {
        string scripts = Path.Combine(_root, "Scripts");
        string plugins = Path.Combine(_root, "Plugins");
        Directory.CreateDirectory(scripts);
        Directory.CreateDirectory(plugins);
        string dll = Path.Combine(plugins, "ExternalProbe.dll");
        var compilation = CSharpCompilation.Create("ExternalProbe", [CSharpSyntaxTree.ParseText("public static class ExternalProbe { public static int Value => 42; }")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emit = compilation.Emit(dll);
        Assert.True(emit.Success, string.Join(" | ", emit.Diagnostics));
        File.WriteAllText(Path.Combine(scripts, "PluginScript.cs"), "public sealed class PluginScript : ScriptBehaviour { public int Value => ExternalProbe.Value; }");
        var result = new ScriptCompiler().Compile(scripts);
        Assert.True(result.Success, string.Join(" | ", result.Errors));
        try
        {
            var registration = Assert.Single(result.Scripts);
            object instance = Activator.CreateInstance(registration.BehaviourType)!;
            Assert.Equal(42, registration.BehaviourType.GetProperty("Value")!.GetValue(instance));
        }
        finally
        {
            result.LoadContext?.Unload();
        }
    }

    [Fact]
    public void GeneratedCatalogRegistersPrivateInheritedRollbackFieldsAndNestedValueClosure()
    {
        File.WriteAllText(Path.Combine(_root, "Probe.cs"), """
            namespace Game;
            public struct NestedState { private InnerState _inner; }
            public struct InnerState { private int _value; }
            public abstract class BaseProbe : ScriptBehaviour
            {
                [RollbackState] private NestedState _state;
            }
            public sealed class Probe : BaseProbe { }
            """);

        var analysis = ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame");
        Assert.Empty(analysis.Errors);
        ScriptClass scriptClass = Assert.Single(analysis.Scripts);
        Assert.Equal("_state", Assert.Single(scriptClass.RollbackFields!).Name);
        using MemoryStream assembly = new();
        ScriptCompilationResult result = new ScriptCompiler().Compile(_root, assembly, []);
        Assert.True(result.Success, string.Join(" | ", result.Errors));
        try
        {
            Type behaviourType = Assert.Single(result.Scripts).BehaviourType;
            Assert.True(ScriptHost.TryGetGeneratedRollbackFields(behaviourType, out FieldInfo[] fields));
            FieldInfo field = Assert.Single(fields);
            Assert.Equal("_state", field.Name);
            Assert.Equal("Game.BaseProbe", field.DeclaringType!.FullName);
            Assert.False(field.IsPublic);
        }
        finally
        {
            result.LoadContext?.Unload();
        }
    }

    [Theory]
    [InlineData("object _state")]
    [InlineData("BadState _state")]
    public void AnalyzeAot_DiagnosesInvalidRollbackFieldTypes(string fieldDeclaration)
    {
        File.WriteAllText(Path.Combine(_root, "Probe.cs"), $"public struct BadState {{ public object Value; }} public class Probe : ScriptBehaviour {{ [RollbackState] private {fieldDeclaration}; }}");
        Assert.Contains(ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame").Errors,
            error => error.Contains("Rollback field 'Probe._state'") && error.Contains("value type without references"));
    }

    [Fact]
    public void CompileAndAotDiscoverTheSameAliasedPartialAndInheritedScripts()
    {
        File.WriteAllText(Path.Combine(_root, "Base.cs"), """
            global using Behaviour = Engine.Scripting.ScriptBehaviour;
            namespace Game.Base;
            [InspectorCategory("Play", Order = 3)]
            public abstract class BaseProbe : Behaviour
            {
                public List<int> Values { get; set; } = [7];
            }
            public abstract class Open<T> : Behaviour { }
            """);
        File.WriteAllText(Path.Combine(_root, "Player.cs"), """
            using Parent = Game.Base.BaseProbe;
            namespace Game.Play;
            public partial class PlayerProbe : Parent
            {
                public PlayerProbe(int value) => Values = [value];
                public PlayerProbe() { }
            }
            public sealed class RenderProbe : Engine.Rendering.RenderFeature
            {
                public override Engine.Rendering.RenderGraphResource Render(Engine.Rendering.RenderFeatureContext context, Engine.Rendering.RenderGraphResource color) => color;
            }
            """);
        File.WriteAllText(Path.Combine(_root, "Player.Partial.cs"), "namespace Game.Play; public partial class PlayerProbe { }");
        File.WriteAllText(Path.Combine(_root, "Unrelated.cs"), "namespace Decoys; public class ScriptBehaviour { } public class PlayerProbe : ScriptBehaviour { }");
        string excluded = Directory.CreateDirectory(Path.Combine(_root, "obj")).FullName;
        File.WriteAllText(Path.Combine(excluded, "Invalid.cs"), "This must not be compiled!");

        var analysis = ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame");
        Assert.Empty(analysis.Errors);
        Assert.Equal(4, analysis.SourceFiles.Count);
        Assert.Contains("global::System.Collections.Generic.List<int>", analysis.SceneTypes);
        using MemoryStream assembly = new();
        var result = new ScriptCompiler().Compile(_root, assembly, []);
        Assert.True(result.Success, string.Join(" | ", result.Errors));
        try
        {
            Assert.Equal(analysis.Scripts.Select(script => script.Key), result.Scripts.Select(script => script.Key));
            ScriptTypeRegistration script = Assert.Single(result.Scripts, script => script.Key == "PlayerProbe");
            Assert.Equal("Game.Play.PlayerProbe", script.BehaviourType.FullName);
            Assert.Equal("PlayerProbe", Assert.IsAssignableFrom<Script>(script.CreateComponent()).Script);
            Assert.Equal("Play", script.Category);
            Assert.Equal(3, script.CategoryOrder);
            Assert.IsAssignableFrom<ScriptBehaviour>(script.CreateBehaviour());
        }
        finally
        {
            result.LoadContext?.Unload();
        }
    }

    [Fact]
    public void CompileAndAotDiscoverNestedArbitraryScriptsAndIgnoreServiceAndGeneratedFiles()
    {
        string nested = Path.Combine(_root, "Arbitrary", "Deep", "NestedProbe.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        File.WriteAllText(nested, "public sealed class NestedProbe : ScriptBehaviour { }");
        foreach (string directory in new[] { "Builds", "Cache", "bin", "obj", ".hidden" })
        {
            string ignored = Path.Combine(_root, directory, "Broken.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(ignored)!);
            File.WriteAllText(ignored, "this is not valid C#");
        }
        string generated = Path.Combine(_root, "GeneratedProbe.g.cs");
        File.WriteAllText(generated, "public sealed class GeneratedProbe : ScriptBehaviour { }");

        AotScriptAnalysis analysis = ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame");
        Assert.Empty(analysis.Errors);
        Assert.Equal("NestedProbe", Assert.Single(analysis.Scripts).Key);
        Assert.Contains(nested, analysis.SourceFiles);
        Assert.DoesNotContain(generated, analysis.SourceFiles);
        foreach (string directory in new[] { "Builds", "Cache", "bin", "obj", ".hidden" })
            Assert.DoesNotContain(analysis.SourceFiles, file => file.Contains($"{Path.DirectorySeparatorChar}{directory}{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));
        using MemoryStream assembly = new();
        ScriptCompilationResult result = new ScriptCompiler().Compile(_root, assembly, []);
        Assert.True(result.Success, string.Join(" | ", result.Errors));
        try
        {
            Assert.Equal("NestedProbe", Assert.Single(result.Scripts).Key);
        }
        finally
        {
            result.LoadContext?.Unload();
        }
    }

    [Theory]
    [InlineData("namespace One { public class Duplicate : ScriptBehaviour { } } namespace Two { public class duplicate : ScriptBehaviour { } }", "Duplicate script component key")]
    [InlineData("public class Broken : ScriptBehaviour { private Broken() { } }", "public parameterless constructor")]
    [InlineData("namespace Other; public class Camera : ScriptBehaviour { }", "conflicts with component 'Engine.Scene.Camera'")]
    public void CompileAndAotDiagnoseInvalidComponentRegistrations(string source, string message)
    {
        string path = Path.Combine(_root, "Probe.cs");
        File.WriteAllText(path, source);
        var result = new ScriptCompiler().Compile(_root, null, []);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, error => error.Contains(path) && error.Contains(message));
        Assert.Contains(ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame").Errors, error => error.Contains(path) && error.Contains(message));
    }

    [Fact]
    public void AnalyzeAot_DiagnosesRuntimeCodeWithoutRejectingOrdinaryReflection()
    {
        string path = Path.Combine(_root, "Probe.cs");
        File.WriteAllText(path, """
            using System.Reflection;
            public class Probe : ScriptBehaviour
            {
                public object Invoke(dynamic value) => value.Run();
                public static Assembly Load() => Assembly.Load("Other");
                public static string Describe() => typeof(Probe).Name;
            }
            """);
        var analysis = ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame");
        Assert.Equal(2, analysis.Errors.Count);
        Assert.Contains(analysis.Errors, error => error.Contains("Probe.cs(4,") && error.Contains("AOTSCRIPT001") && error.Contains("dynamic dispatch"));
        Assert.Contains(analysis.Errors, error => error.Contains("Probe.cs(5,") && error.Contains("AOTSCRIPT001") && error.Contains("Assembly.Load"));
        var result = new ScriptCompiler().Compile(_root, null, []);
        Assert.True(result.Success, string.Join(" | ", result.Errors));
        result.LoadContext?.Unload();
    }

    [Fact]
    public void ClassifyLibraries_RejectsDuplicateManagedAssemblyNamesWithBothPaths()
    {
        string first = Path.Combine(_root, "One.dll");
        string second = Path.Combine(_root, "Two.dll");
        var plugin = CSharpCompilation.Create("DuplicateLibrary", references: [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.True(plugin.Emit(first).Success);
        File.Copy(first, second);
        Assert.Single(ScriptLoadContext.ClassifyLibraries([first, first]));
        string message = Assert.Throws<InvalidOperationException>(() => ScriptLoadContext.ClassifyLibraries([first, second])).Message;
        Assert.Contains(first, message);
        Assert.Contains(second, message);
        Assert.Contains("DuplicateLibrary", message);
    }

    [Fact]
    public void FindAotJsonTypes_FindsMethodGroupsAndConstructedNestedTypesAcrossAssemblies()
    {
        string scripts = Directory.CreateDirectory(Path.Combine(_root, "Scripts")).FullName;
        string dll = Path.Combine(_root, "ContractProbe.dll");
        var compilation = CSharpCompilation.Create("ContractProbe", [CSharpSyntaxTree.ParseText("""
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("PackagedGame")]
            namespace ContractProbe;
            public class Outer<T> { public class Payload { public T Value { get; set; } } }
            internal class FriendPayload { }
            """)], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emit = compilation.Emit(dll);
        Assert.True(emit.Success, string.Join(" | ", emit.Diagnostics));
        File.WriteAllText(Path.Combine(scripts, "Probe.cs"), """
            namespace Game;
            public enum Phase { Waiting }
            public sealed class Probe : ScriptBehaviour
            {
                public List<Phase?> Phases = new();
                public List<AssetReference> Assets = new();
                public Action<int> Bind(NetworkIdentity identity) => identity.SetState;
                public void Use()
                {
                    NetworkData.Serialize(new ContractProbe.Outer<string>.Payload());
                    NetworkData.Serialize(new ContractProbe.FriendPayload());
                }
            }
            """);
        var (networkTypes, sceneTypes) = ScriptCompiler.FindAotJsonTypes(scripts, [dll], "PackagedGame");
        Assert.Equal(["global::ContractProbe.FriendPayload", "global::ContractProbe.Outer<string>.Payload", "int"], networkTypes);
        Assert.Contains("global::System.Collections.Generic.List<global::Game.Phase?>", sceneTypes);
        Assert.Contains("global::System.Collections.Generic.List<global::Engine.Scene.AssetReference>", sceneTypes);
    }

    [Fact]
    public void FindAotJsonTypes_FindsAndDeduplicatesConfigurationSectionTypes()
    {
        File.WriteAllText(Path.Combine(_root, "ConfigProbe.cs"), """
            using Engine.Core;
            namespace Game;
            public sealed class DisplaySection { public string Title { get; set; } = ""; }
            public sealed class AudioSection { public bool Enabled { get; set; } }
            public sealed class ConfigProbe : ScriptBehaviour
            {
                public void Configure(EngineConfiguration config)
                {
                    config.GetSection<DisplaySection>("display");
                    config.SetSection("display", new DisplaySection());
                    config.GetSection<DisplaySection>("again");
                    config.SetSection("audio", new AudioSection());
                }
            }
            """);

        AotScriptAnalysis analysis = ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame");

        Assert.Empty(analysis.Errors);
        Assert.Equal(["global::Game.AudioSection", "global::Game.DisplaySection"], analysis.ConfigurationTypes);
    }

    [Fact]
    public void FindAotJsonTypes_RejectsInaccessibleConfigurationSectionTypes()
    {
        File.WriteAllText(Path.Combine(_root, "ConfigProbe.cs"), """
            using Engine.Core;
            public sealed class ConfigProbe : ScriptBehaviour
            {
                private sealed class HiddenSection { public int Value { get; set; } }
                public void Configure(EngineConfiguration config) => config.SetSection("hidden", new HiddenSection());
            }
            """);

        AotScriptAnalysis analysis = ScriptCompiler.AnalyzeAot(_root, [], "PackagedGame");

        Assert.Empty(analysis.ConfigurationTypes);
        Assert.Contains(analysis.Errors, error => error.Contains("AOTCONFIG001") && error.Contains("HiddenSection"));
    }

    [Fact]
    public void FindAotJsonTypes_IncludesRegisteredSceneTypesAndTheirScriptCollections()
    {
        File.WriteAllText(Path.Combine(_root, "Probe.cs"), """
            public sealed class Station { public List<Track> Tracks { get; set; } = []; }
            public sealed class Track { public string Title { get; set; } = ""; }
            public sealed class Unregistered { }
            public sealed class Probe : ScriptBehaviour
            {
                static Probe()
                {
                    SceneSerializer.RegisterSupportedType(typeof(Station));
                    SceneSerializer.RegisterSupportedType(typeof(Track));
                }
                public List<Station> Stations = [];
                public Track Selected { get; set; } = new();
                public List<Unregistered> Transient = [];
            }
            """);

        var (_, sceneTypes) = ScriptCompiler.FindAotJsonTypes(_root, []);
        Assert.Equal(["global::System.Collections.Generic.List<global::Station>", "global::Track"], sceneTypes);
    }

    [Theory]
    [InlineData("class Probe<T> { void Use() => NetworkData.Serialize(default(T[])); }")]
    [InlineData("class Probe<T> { public class Payload { } void Use() => NetworkData.Serialize(new Payload()); }")]
    [InlineData("class Probe { private class Payload { } void Use() => NetworkData.Serialize(new Payload()); }")]
    public void FindNetworkTypes_DiagnosesPayloadsThatCannotBeGenerated(string source)
    {
        File.WriteAllText(Path.Combine(_root, "Probe.cs"), source);
        Assert.Contains("closed and accessible", Assert.Throws<InvalidOperationException>(() => ScriptCompiler.FindNetworkTypes(_root, [])).Message);
    }

    [Fact]
    public void SceneSerialization_UsesRegisteredMetadataForScriptFields()
    {
        var typeInfo = ScriptSceneTestJsonContext.Default.ScriptSceneProbe;
        SceneSerializer.RegisterSupportedType(typeInfo.Type);
        SceneSerializer.RegisterJsonTypeInfo(typeInfo);
        var script = new Script { Instance = new ScriptFieldProbe { Field = new ScriptSceneProbe(7) } };
        var properties = SceneSerializer.CaptureProperties(script, out _)!;
        Assert.Equal(7, properties[nameof(ScriptFieldProbe.Field)].GetProperty("value").GetInt32());
        var restored = new ScriptFieldProbe();
        SceneSerializer.ApplyInstanceProperties(restored, properties);
        Assert.Equal(new ScriptSceneProbe(7), restored.Field);
    }

    [Fact]
    public void SceneSerialization_HasGeneratedMetadataForPostProcessSteps()
    {
        var stack = new Engine.Rendering.PostProcessStack { Steps = [new PostProcessStep()] };
        var properties = SceneSerializer.CaptureProperties(stack, out _)!;
        Assert.Single(properties[nameof(stack.Steps)].EnumerateArray());
        var restored = new Engine.Rendering.PostProcessStack();
        SceneSerializer.ApplyProperties(restored, properties);
        Assert.Single(restored.Steps);
        Assert.NotNull(SceneSnapshotJsonContext.Snapshot.GetTypeInfo(typeof(List<PostProcessStep>)));
    }

    [Fact]
    public void PrefabRemap_PreservesJsonNumbersAndOnlyRemapsReferenceSlots()
    {
        Guid source = Guid.NewGuid();
        Guid target = Guid.NewGuid();
        const string number = "1.2345678901234567890123456789012345e+999";
        using var document = System.Text.Json.JsonDocument.Parse($$"""["{{source}}", {{number}}, {"id":"{{source}}","untouched":["{{source}}",{{number}}]}]""");
        var remapped = SceneReferenceRemapper.RemapJson(document.RootElement, SceneReferenceKind.Entity, new SceneReferenceMap(new Dictionary<Guid, Guid> { [source] = target }, new Dictionary<Guid, Guid>()));
        Assert.Equal(target, remapped[0].GetGuid());
        Assert.Equal(number, remapped[1].GetRawText());
        Assert.Equal(target, remapped[2].GetProperty("id").GetGuid());
        Assert.Equal(source, remapped[2].GetProperty("untouched")[0].GetGuid());
        Assert.Equal(number, remapped[2].GetProperty("untouched")[1].GetRawText());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CarControllerDestroy_OnlyRemovesEmptyTireMarkGroups(bool emitted)
    {
        SceneModel scene = new("Tire mark cleanup");
        GameObject group = scene.CreateObject("TireMarkTrail");
        GameObject wheel = scene.CreateObject("Wheel", group);
        var trail = wheel.AddComponent<Engine.Rendering.DecalTrail>();
        trail.AddPoint(Vector3.Zero);
        if (emitted)
            trail.AddPoint(Vector3.UnitX);
        global::CarController controller = new();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo field = typeof(global::CarController).GetField("_tireMarkGroup", flags)!;
        FieldInfo trails = typeof(global::CarController).GetField("_tireTrails", flags)!;
        field.SetValue(controller, group);
        trails.SetValue(controller, new[] { trail });

        controller.OnDestroy();

        Assert.Null(field.GetValue(controller));
        Assert.Empty((Engine.Rendering.DecalTrail[])trails.GetValue(controller)!);
        if (!emitted)
        {
            Assert.Null(scene.FindById(group.Id));
            Assert.Null(scene.FindById(wheel.Id));
            Assert.Null(scene.FindComponentById(trail.Id));
            return;
        }
        Assert.Same(group, scene.FindById(group.Id));
        Assert.Same(wheel, scene.FindById(wheel.Id));
        Assert.Same(trail, scene.FindComponentById(trail.Id));
        Assert.Single(trail.Segments);
    }

    private ScriptingModule CreateModule()
    {
        ScriptingModule module = new(_root);
        module.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        return module;
    }

    private static string SpinnerSource(string className, float speed) => $$"""
        using Engine.Mathematics;
        using Engine.Scripting;

        public sealed class {{className}} : ScriptBehaviour
        {
            public float Speed { get; set; } = {{speed.ToString(System.Globalization.CultureInfo.InvariantCulture)}}f;

            public override void OnUpdate()
            {
                Transform.LocalRotation = Quaternion.FromAxisAngle(Vector3.UnitY, Time.TotalTime * Speed);
            }
        }
        """;

    [Fact]
    public void Compile_RegisterAndInstantiateScriptComponent()
    {
        File.WriteAllText(Path.Combine(_root, "SpinTestA.cs"), SpinnerSource("SpinTestA", 2f));
        using ScriptingModule module = CreateModule();
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        Assert.Single(module.Scripts);
        Assert.Equal("SpinTestA", module.Scripts[0].Key);

        SceneModel scene = new("Compile");
        module.AttachScene(scene);
        GameObject gameObject = scene.CreateObject("Spinner");
        Component component = gameObject.AddComponent("SpinTestA");
        Script script = Assert.IsAssignableFrom<Script>(component);
        Assert.True(script.HasInstance);
        Assert.IsAssignableFrom<ScriptBehaviour>(script.Instance);
        object instance = script.Instance!;
        PropertyInfo speed = instance.GetType().GetProperty("Speed")!;
        Assert.Equal(2f, (float)speed.GetValue(instance)!);
        speed.SetValue(instance, 5f);
        Assert.Equal(5f, (float)speed.GetValue(instance)!);
    }

    [Fact]
    public void ForProjectRootCompilesScriptInArbitraryNestedFolder()
    {
        string nested = Path.Combine(_root, "Arbitrary", "Nested", "RootProbe.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        File.WriteAllText(nested, SpinnerSource("RootProbe", 2f));
        using ScriptingModule module = ScriptingModule.ForProjectRoot(_root);
        module.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);

        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        Assert.Equal("RootProbe", Assert.Single(module.Scripts).Key);
    }

    [Fact]
    public void PrepareProjectCompilesScriptInArbitraryNestedFolder()
    {
        string nested = Path.Combine(_root, "Arbitrary", "Deep", "CandidateProbe.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        File.WriteAllText(nested, """
            public sealed class CandidateProbe : ScriptBehaviour
            {
                public string Origin { get; set; } = "arbitrary";
            }
            """);
        string scenePath = Path.Combine(_root, "Candidate.scene");
        File.WriteAllText(scenePath, """
            {"version":2,"name":"Candidate","objects":[{"name":"Actor","components":[{"type":"CandidateProbe"}]}]}
            """);
        using ScriptingModule module = new(Path.Combine(_root, "Scripts"));
        using var change = module.PrepareProject(_root);
        SceneModel scene = change.LoadScene(scenePath);
        Script script = Assert.Single(scene.AllComponents.OfType<Script>());
        Assert.True(script.HasInstance);
        Assert.Equal("arbitrary", script.Instance!.GetType().GetProperty("Origin")!.GetValue(script.Instance));
    }

    [Fact]
    public void Compile_ReadsInspectorCategoryFromTheBehaviour()
    {
        File.WriteAllText(Path.Combine(_root, "UntaggedProbe.cs"), SpinnerSource("UntaggedProbe", 1f));
        File.WriteAllText(Path.Combine(_root, "TaggedProbe.cs"),
            """
            using Engine.Scene;
            using Engine.Scripting;

            [InspectorCategory("Vehicles", Order = 5)]
            public sealed class TaggedProbe : ScriptBehaviour
            {
                public override void OnUpdate()
                {
                }
            }
            """);
        using ScriptingModule module = CreateModule();
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));

        IReadOnlyList<ScriptDescription> scripts = ScriptHost.AvailableScripts;
        Assert.Equal(string.Empty, scripts.First(script => script.Key == "UntaggedProbe").Category);
        Assert.Equal("Vehicles", scripts.First(script => script.Key == "TaggedProbe").Category);
    }

    [Fact]
    public void Compile_ResolvesAudioComponentsAndMixers()
    {
        File.WriteAllText(Path.Combine(_root, "AudioProbe.cs"),
            """
            using Engine.Scripting;

            public sealed class AudioProbe : ScriptBehaviour
            {
                public override void OnStart()
                {
                    var source = GetComponent<Engine.Audio.AudioSource>();
                    if (source is not null && Audio.FindMixer("Music") is AudioMixer mixer)
                    {
                        source.MixerId = mixer.Id;
                        mixer.Volume = 0.5f;
                        source.Play();
                    }
                }
            }
            """);
        using ScriptingModule module = CreateModule();
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        Assert.Single(module.Scripts);
    }

    [Fact]
    public void Compile_ResolvesQualityApi()
    {
        File.WriteAllText(Path.Combine(_root, "QualityProbe.cs"),
            """
            using Engine.Scripting;

            public sealed class QualityProbe : ScriptBehaviour
            {
                public override void OnStart()
                {
                    Quality.RayTracingEnabled = false;
                    Quality.ShadowMode = QualityShadowMode.Cascaded;
                    Quality.GiMode = QualityGiMode.ScreenSpace;
                    Quality.Antialiasing = QualityAntialiasing.Taa;
                    Quality.SmaaQuality = QualitySmaaQuality.High;
                    Quality.ApplyPreset(QualityPreset.Medium);
                }
            }
            """);
        using ScriptingModule module = CreateModule();
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        Assert.Single(module.Scripts);
    }

    [Fact]
    public void Serialize_RoundTripPreservesScriptAndInstanceProperties()
    {
        File.WriteAllText(Path.Combine(_root, "SpinTestB.cs"), SpinnerSource("SpinTestB", 1.5f));
        using ScriptingModule module = CreateModule();
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        SceneModel scene = new("RoundTrip");
        module.AttachScene(scene);
        GameObject gameObject = scene.CreateObject("Spinner");
        Script script = (Script)gameObject.AddComponent("SpinTestB");
        ((ScriptBehaviour)script.Instance!).GetType().GetProperty("Speed")!.SetValue(script.Instance, 4.25f);

        string path = Path.Combine(_root, "scene.json");
        scene.Save(path);
        SceneModel loaded = Engine.Scene.SceneManager.Load(path);
        GameObject loadedObject = loaded.FindByName("Spinner")!;
        Script loadedScript = loadedObject.GetComponent<Script>()!;
        Assert.Equal("SpinTestB", loadedScript.Script);
        Assert.True(loadedScript.HasInstance);
        Assert.Equal(4.25f, (float)loadedScript.Instance!.GetType().GetProperty("Speed")!.GetValue(loadedScript.Instance)!);
    }

    [Fact]
    public void DirectReferencesSurviveSceneLoadAndRecompile()
    {
        File.WriteAllText(Path.Combine(_root, "LinkTest.cs"), """
            public sealed class LinkTest : ScriptBehaviour
            {
                public GameObject Target;
                public Transform Anchor;
                public LinkTest Peer;
                public LinkTest[] Peers;
            }
            """);
        using ScriptingModule module = CreateModule();
        SceneModel scene = new("References");
        module.AttachScene(scene);
        GameObject source = scene.CreateObject("Source");
        GameObject target = scene.CreateObject("Target");
        Script first = (Script)source.AddComponent("LinkTest");
        Script second = (Script)target.AddComponent("LinkTest");
        Type type = first.Instance!.GetType();
        type.GetField("Target")!.SetValue(first.Instance, target);
        type.GetField("Anchor")!.SetValue(first.Instance, target.Transform);
        type.GetField("Peer")!.SetValue(first.Instance, second.Instance);
        Array peers = Array.CreateInstance(type, 2);
        peers.SetValue(second.Instance, 1);
        type.GetField("Peers")!.SetValue(first.Instance, peers);

        SceneModel loaded = SceneManager.FromJson(scene.ToJson());
        Script loadedFirst = loaded.FindByName("Source")!.GetComponent<Script>()!;
        Script loadedSecond = loaded.FindByName("Target")!.GetComponent<Script>()!;
        Assert.Same(loadedSecond.Owner, type.GetField("Target")!.GetValue(loadedFirst.Instance));
        Assert.Same(loadedSecond.Transform, type.GetField("Anchor")!.GetValue(loadedFirst.Instance));
        Assert.Same(loadedSecond.Instance, type.GetField("Peer")!.GetValue(loadedFirst.Instance));
        Assert.Same(loadedSecond.Instance, ((Array)type.GetField("Peers")!.GetValue(loadedFirst.Instance)!).GetValue(1));

        module.Recompile();
        Type reloadedType = first.Instance!.GetType();
        Assert.Same(target, reloadedType.GetField("Target")!.GetValue(first.Instance));
        Assert.Same(target.Transform, reloadedType.GetField("Anchor")!.GetValue(first.Instance));
        Assert.Same(second.Instance, reloadedType.GetField("Peer")!.GetValue(first.Instance));
        Assert.Same(second.Instance, ((Array)reloadedType.GetField("Peers")!.GetValue(first.Instance)!).GetValue(1));
    }

    [Fact]
    public void Recompile_HotReloadReplacesInstancesAndPreservesValues()
    {
        File.WriteAllText(Path.Combine(_root, "SpinTestC.cs"), SpinnerSource("SpinTestC", 1f));
        using ScriptingModule module = CreateModule();
        SceneModel scene = new("Reload");
        module.AttachScene(scene);
        GameObject gameObject = scene.CreateObject("Spinner");
        Script script = (Script)gameObject.AddComponent("SpinTestC");
        ScriptBehaviour first = Assert.IsAssignableFrom<ScriptBehaviour>(script.Instance!);
        script.Instance!.GetType().GetProperty("Speed")!.SetValue(script.Instance, 7f);

        File.WriteAllText(Path.Combine(_root, "SpinTestC.cs"), SpinnerSource("SpinTestC", 3f));
        module.Recompile();

        Assert.True(script.HasInstance);
        Assert.NotSame(first, script.Instance);
        Assert.Equal(7f, (float)script.Instance!.GetType().GetProperty("Speed")!.GetValue(script.Instance)!);
    }

    [Fact]
    public void Compile_ReportErrorsForBrokenScript()
    {
        File.WriteAllText(Path.Combine(_root, "SpinTestD.cs"), "public sealed class Broken { this is not valid C# }");
        using ScriptingModule module = CreateModule();
        Assert.False(module.LastCompileSuccessful);
        Assert.NotEmpty(module.LastErrors);
        Assert.Empty(module.Scripts);
    }

    [Fact]
    public void Serialize_PublicFieldsRoundTripAndHotReload()
    {
        File.WriteAllText(Path.Combine(_root, "FieldScript.cs"), $$"""
            public sealed class FieldScript : ScriptBehaviour
            {
                public float Speed = 2f;
                public Vector3 Offset = new(1f, 2f, 3f);
                private int Secret;

                public override void OnUpdate()
                {
                    Transform.Position += Offset * Time.DeltaTime * Speed;
                }
            }
            """);
        using ScriptingModule module = CreateModule();
        Assert.True(module.LastCompileSuccessful, string.Join(" | ", module.LastErrors));
        SceneModel scene = new("Fields");
        module.AttachScene(scene);
        GameObject gameObject = scene.CreateObject("Actor");
        Script script = Assert.IsAssignableFrom<Script>(gameObject.AddComponent("FieldScript"));
        script.Instance!.GetType().GetField("Speed")!.SetValue(script.Instance, 5f);
        script.Instance!.GetType().GetField("Offset")!.SetValue(script.Instance, new Vector3(0f, 7f, 0f));

        SceneModel loaded = SceneManager.FromJson(scene.ToJson());
        Script loadedScript = loaded.FindByName("Actor")!.GetComponent<Script>()!;
        Assert.Equal(5f, (float)loadedScript.Instance!.GetType().GetField("Speed")!.GetValue(loadedScript.Instance)!);
        Assert.Equal(new Vector3(0f, 7f, 0f), (Vector3)loadedScript.Instance!.GetType().GetField("Offset")!.GetValue(loadedScript.Instance)!);

        File.WriteAllText(Path.Combine(_root, "FieldScript.cs"), $$"""
            public sealed class FieldScript : ScriptBehaviour
            {
                public float Speed = 1f;
                public Vector3 Offset = new(1f, 1f, 1f);

                public override void OnUpdate()
                {
                    Transform.Position += Offset * Time.DeltaTime * Speed;
                }
            }
            """);
        module.Recompile();
        Assert.Equal(5f, (float)script.Instance!.GetType().GetField("Speed")!.GetValue(script.Instance)!);
        Assert.Equal(new Vector3(0f, 7f, 0f), (Vector3)script.Instance!.GetType().GetField("Offset")!.GetValue(script.Instance)!);
        Assert.False(script.Instance.GetType().GetField("Secret") is not null);
    }

    [Fact]
    public void SceneLoad_RestoresInstanceValuesAfterLoad()
    {
        File.WriteAllText(Path.Combine(_root, "SpinTestE.cs"), SpinnerSource("SpinTestE", 2f));
        using ScriptingModule module = CreateModule();
        SceneModel scene = new("Pending");
        module.AttachScene(scene);
        GameObject gameObject = scene.CreateObject("Spinner");
        Script script = (Script)gameObject.AddComponent("SpinTestE");
        script.Instance!.GetType().GetProperty("Speed")!.SetValue(script.Instance, 9f);
        string json = scene.ToJson();

        SceneModel loaded = Engine.Scene.SceneManager.FromJson(json);
        Script pending = loaded.FindByName("Spinner")!.GetComponent<Script>()!;
        Assert.Equal("SpinTestE", pending.Script);

        ScriptingModule other = new(_root);
        other.Initialize(ApplicationBuilder.Create().AddLoggerSink(new MemoryLogSink()).Build().Context);
        other.AttachScene(loaded);
        Assert.True(pending.HasInstance);
        Assert.Equal(9f, (float)pending.Instance!.GetType().GetProperty("Speed")!.GetValue(pending.Instance)!);
        other.Shutdown();
    }
}
