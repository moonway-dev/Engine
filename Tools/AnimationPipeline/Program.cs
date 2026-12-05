using Engine.Animation;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Scene;

namespace Engine.Tools.AnimationPipeline;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--probe")
        {
            Probe(args[1]);
            return 0;
        }
        if (args.Length < 3)
        {
            Console.WriteLine("usage: AnimationPipeline <sourceAnimationFolder> <targetModelFbx> <projectFolder>");
            Console.WriteLine("       [--only a,b,c] [--scale 0.01] [--library Character]");
            return 1;
        }

        string sourceFolder = args[0];
        string targetModel = args[1];
        string projectFolder = args[2];
        string? only = null;
        float? forcedScale = null;
        string libraryName = "Character";
        for (int index = 3; index < args.Length - 1; index++)
        {
            switch (args[index])
            {
                case "--only":
                    only = args[index + 1];
                    break;
                case "--scale":
                    forcedScale = float.Parse(args[index + 1], System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "--library":
                    libraryName = args[index + 1];
                    break;
            }
        }

        if (!File.Exists(targetModel))
        {
            Console.Error.WriteLine($"target model not found: {targetModel}");
            return 2;
        }
        if (!Directory.Exists(sourceFolder))
        {
            Console.Error.WriteLine($"source folder not found: {sourceFolder}");
            return 2;
        }

        ModelData target = AssimpModelLoader.LoadModel(targetModel);
        Skeleton? targetSkeleton = target.Skeleton;
        if (targetSkeleton is null || targetSkeleton.JointCount == 0)
        {
            Console.Error.WriteLine("target model has no skeleton");
            return 3;
        }
        Console.WriteLine($"target rig: {targetSkeleton.JointCount} joints, {target.Parts.Length} parts");

        HashSet<string> allowed = only is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(only.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
        bool filter = only is not null;

        string animationFolder = Path.Combine(projectFolder, "Animation");
        Directory.CreateDirectory(animationFolder);
        AssetCatalog catalog = new(projectFolder);
        AnimationClipAssetStore clips = new(catalog);
        List<string> diagnostics = [];
        clips.Diagnostic += message =>
        {
            diagnostics.Add(message);
            Console.Error.WriteLine($"  ! {message}");
        };

        List<AssetReference> written = [];
        List<string> names = [];
        int failures = 0;
        foreach (string file in Directory.EnumerateFiles(sourceFolder, "*.fbx").OrderBy(value => value, StringComparer.Ordinal))
        {
            string clipName = Path.GetFileNameWithoutExtension(file);
            if (filter && !allowed.Contains(clipName))
                continue;
            if (clipName.StartsWith("crouch_", StringComparison.Ordinal) || clipName.StartsWith("turn_", StringComparison.Ordinal) ||
                clipName == "direction_change_sharp")
                continue;
            ModelData source;
            try
            {
                source = AssimpModelLoader.LoadAnimationModel(file);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine($"{clipName}: import failed - {exception.Message}");
                failures++;
                continue;
            }
            if (source.Skeleton is null || source.Skeleton.JointCount == 0 || source.Clips.Length == 0)
            {
                Console.Error.WriteLine($"{clipName}: no skeleton or no clips");
                failures++;
                continue;
            }

            AnimationClip sourceClip = SelectSourceClip(source);
            AnimationRetargetMap map = SkeletonRetarget.BuildMap(source.Skeleton, targetSkeleton);
            map.Scale = forcedScale ?? SkeletonRetarget.PositionScale(source.Skeleton, targetSkeleton);
            AnimationClip merged = LocomotionBake.Prepare(
                SkeletonRetarget.Apply(sourceClip, source.Skeleton, targetSkeleton, map), targetSkeleton, clipName,
                out float begin, out float end);
            AnimationCurveAsset[] features = MotionFeatures.Bake(sourceClip, source.Skeleton, merged, targetSkeleton, begin, end, map.Scale);
            try
            {
                AnimationClipAsset asset = AnimationClipAsset.FromClip(merged, targetSkeleton);
                asset.Name = clipName;
                asset.Curves = [.. BuildCurves(clipName, merged.Duration), .. features];
                string relative = $"Animation/{clipName}.anim";
                if (clips.Exists(relative))
                    clips.Save(clips.GetReference(relative), asset);
                else
                    clips.Create(relative, asset);
                written.Add(new AssetReference(relative));
                names.Add(clipName);
                Console.WriteLine($"{clipName}: {merged.AnimatedJointCount}/{targetSkeleton.JointCount} joints, {merged.Duration:0.00}s, {map.Count} bones mapped, scale {map.Scale:0.###}");
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"{clipName}: write failed - {exception.Message}");
                failures++;
            }
        }

        if (written.Count == 0)
        {
            Console.Error.WriteLine("no clips were written");
            return 4;
        }

        AnimationLibraryAsset library = BuildLibrary(libraryName, written, names);
        string libraryPath = $"Animation/{libraryName}.animlib";
        AnimationLibraryAssetStore libraries = new(catalog);
        libraries.Diagnostic += message => Console.Error.WriteLine($"  ! {message}");
        if (libraries.Exists(libraryPath))
            libraries.Save(new AssetReference(libraryPath), library);
        else
            libraries.Create(libraryPath, library);

        Console.WriteLine();
        Console.WriteLine($"library: {libraryPath} ({library.Clips.Length} clips, {library.Graph?.Nodes.Count ?? 0} nodes, {library.Layers.Length} layers)");
        Console.WriteLine($"failures: {failures}");
        return failures == 0 ? 0 : 5;
    }

    private static void Probe(string file)
    {
        if (file.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.ChangeExtension(file, ".probe")))
        {
        }
        ModelData? model = null;
        try
        {
            model = AssimpModelLoader.LoadModel(file);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            Console.WriteLine($"model load: {exception.Message}");
        }
        if (model is not null)
        {
            Console.WriteLine($"parts: {string.Join(", ", model.Parts.Select(part => part.Id))}");
            Console.WriteLine($"nodes: {model.Nodes.Length} materials: {model.Materials.Length} skinned: {model.IsSkinned} joints: {model.Skeleton?.JointCount ?? 0}");
            if (model.Vertices.Length > 0)
            {
                float minX = float.MaxValue, minY = float.MaxValue, minZ = float.MaxValue;
                float maxX = float.MinValue, maxY = float.MinValue, maxZ = float.MinValue;
                foreach (var vertex in model.Vertices)
                {
                    minX = MathF.Min(minX, vertex.Position.X); maxX = MathF.Max(maxX, vertex.Position.X);
                    minY = MathF.Min(minY, vertex.Position.Y); maxY = MathF.Max(maxY, vertex.Position.Y);
                    minZ = MathF.Min(minZ, vertex.Position.Z); maxZ = MathF.Max(maxZ, vertex.Position.Z);
                }
                Console.WriteLine($"bounds X[{minX:0.##},{maxX:0.##}] Y[{minY:0.##},{maxY:0.##}] Z[{minZ:0.##},{maxZ:0.##}]");
                for (int part = 0; part < model.Parts.Length; part++)
                    Console.WriteLine($"  part {model.Parts[part].Id}: {model.Parts[part].IndexCount} indices local={model.Parts[part].LocalId}");
                if (model.Skeleton is { } sk)
                    Console.WriteLine($"  hips rest Y: {sk.RestPose[sk.IndexOf("pelvis")].Translation.Y:0.###}");
            }
        }
        using Assimp.AssimpContext context = new();
        Assimp.Scene scene = context.ImportFile(file, Assimp.PostProcessSteps.Triangulate);
        Console.WriteLine($"file: {Path.GetFileName(file)}  meshes={scene.MeshCount} animations={scene.AnimationCount} root={scene.RootNode?.Name}");
        List<string> nodes = [];
        void Visit(Assimp.Node node, int depth)
        {
            if (depth < 3)
                nodes.Add(new string(' ', depth * 2) + node.Name);
            foreach (Assimp.Node child in node.Children)
                Visit(child, depth + 1);
        }
        if (scene.RootNode is { } root)
            Visit(root, 0);
        Console.WriteLine("nodes (first 24):");
        foreach (string line in nodes.Take(24))
            Console.WriteLine("  " + line);
        for (int index = 0; index < scene.AnimationCount && index < 2; index++)
        {
            Assimp.Animation animation = scene.Animations[index];
            Console.WriteLine($"animation '{animation.Name}': channels={animation.NodeAnimationChannelCount}");
            for (int channel = 0; channel < animation.NodeAnimationChannelCount && channel < 12; channel++)
                Console.WriteLine("   ch " + animation.NodeAnimationChannels[channel].NodeName);
        }
    }

    private static IEnumerable<AnimationCurveAsset> BuildCurves(string clipName, float duration)
    {
        float length = duration <= 0f ? 1f : duration;
        float time = length;
        yield return new AnimationCurveAsset { Name = "GaitWeight", Times = [0f, time], Values = [GaitWeight(clipName), GaitWeight(clipName)] };
        yield return new AnimationCurveAsset { Name = "Enable_FootIK", Times = [0f, time], Values = [EnableFootIk(clipName) ? 1f : 0f, EnableFootIk(clipName) ? 1f : 0f] };
        yield return new AnimationCurveAsset { Name = "StrideScale", Times = [0f, time], Values = [StrideScale(clipName), StrideScale(clipName)] };
        yield return new AnimationCurveAsset { Name = "AimOffsetWeight", Times = [0f, time], Values = [AimOffsetWeight(clipName), AimOffsetWeight(clipName)] };
    }

    private static float GaitWeight(string clipName) => clipName switch
    {
        "idle_neutral" or "idle_alert" => 0f,
        "walk_forward" or "walk_backward" or "walk_strafe_left" or "walk_strafe_right" or "walk_carrying_heavy" or "walk_cautious" or "walk_confident" or "walk_tired" or "tiptoe_walk" => 0.45f,
        "run_jog" or "run_strafe_left" or "run_strafe_right" or "start_sprint" or "stop_from_run" => 0.8f,
        "run_sprint" or "run_panic" => 1f,
        _ => 0.5f,
    };

    private static float StrideScale(string clipName) => clipName switch
    {
        "run_sprint" => 1.25f,
        "run_jog" => 1.05f,
        "walk_forward" or "walk_backward" => 0.95f,
        "tiptoe_walk" or "walk_cautious" => 0.8f,
        _ => 1f,
    };

    private static bool EnableFootIk(string clipName) => clipName switch
    {
        "jump_running" or "jump_standing" or "jump_long_distance" or "land_soft" or "land_hard_roll" or "roll_forward" or "climb_ledge" or "vault_obstacle" => false,
        _ => true,
    };

    private static float AimOffsetWeight(string clipName) => clipName switch
    {
        "army_crawl" or "land_hard_roll" or "roll_forward" or "climb_ledge" => 0f,
        _ => 1f,
    };

    private static AnimationClip SelectSourceClip(ModelData source)
    {
        AnimationClip clip = source.Clips[0];
        for (int index = 1; index < source.Clips.Length; index++)
        {
            if (source.Clips[index].Duration > clip.Duration)
                clip = source.Clips[index];
        }
        return clip;
    }

    private static AnimationLibraryAsset BuildLibrary(string name, IReadOnlyList<AssetReference> clips, IReadOnlyList<string> names)
    {
        AnimationLibraryAsset library = new() { Name = name };
        for (int index = 0; index < clips.Count; index++)
            library.AddClip(names[index], clips[index].Key);

        AnimationGraph graph = new() { Root = "Output" };
        AnimationGraphNode output = new() { Name = "Output", Type = AnimationGraphNodeType.Output, In = "Locomotion", X = 760f, Y = 160f };
        AnimationGraphNode machine = new()
        {
            Name = "Locomotion",
            Type = AnimationGraphNodeType.StateMachine,
            StartState = "Grounded",
            DefaultCrossFadeTime = 0.2f,
            X = 520f,
            Y = 160f,
        };
        AnimationGraphNode grounded = new()
        {
            Name = "GroundedBlend",
            Type = AnimationGraphNodeType.BlendSpace1D,
            Parameter = "parameters/speed",
            MinSpace = 0f,
            MaxSpace = 6.2f,
            X = 200f,
            Y = 40f,
            Points =
            [
                new AnimationGraphPoint { Node = "Idle", Position = 0f },
                new AnimationGraphPoint { Node = "Walk", Position = 1.9f },
                new AnimationGraphPoint { Node = "Jog", Position = 3.8f },
                new AnimationGraphPoint { Node = "Sprint", Position = 6.2f },
            ],
        };
        AnimationGraphNode groundedPhase = PhaseNode("Grounded", grounded.Name, 370f, 40f);
        AnimationGraphNode airborne = new()
        {
            Name = "Airborne",
            Loop = false,
            Type = AnimationGraphNodeType.BlendSpace1D,
            Parameter = "parameters/speed",
            MinSpace = 0f,
            MaxSpace = 5f,
            X = 200f,
            Y = 460f,
            Points =
            [
                new AnimationGraphPoint { Node = "JumpStanding", Position = 0f },
                new AnimationGraphPoint { Node = "JumpRunning", Position = 4f },
            ],
        };
        AnimationGraphNode jumpStanding = ClipNode("JumpStanding", "jump_standing", 40f, 640f);
        jumpStanding.Loop = false;
        AnimationGraphNode jumpRunning = ClipNode("JumpRunning", "jump_running", 40f, 740f);
        jumpRunning.Loop = false;
        AnimationGraphNode landSoft = ClipNode("Land", "land_soft", 40f, 840f);
        landSoft.Loop = false;
        AnimationGraphNode idle = ClipNode("Idle", "idle_neutral", 40f, 40f);
        AnimationGraphNode walk = ClipNode("Walk", "walk_forward", 40f, 140f);
        AnimationGraphNode jog = ClipNode("Jog", "run_jog", 40f, 240f);
        AnimationGraphNode sprint = ClipNode("Sprint", "run_sprint", 40f, 340f);

        machine.Points =
        [
            new AnimationGraphPoint { Node = "Grounded" },
            new AnimationGraphPoint { Node = "Airborne" },
            new AnimationGraphPoint { Node = "Land" },
        ];
        AnimationGraphTransition landEnd = Condition("Land", "Grounded", "", 0.12f);
        landEnd.AdvanceMode = AnimationNodeStateMachineAdvanceMode.Auto;
        machine.Transitions.AddRange(
        [
            Condition("Grounded", "Airborne", "parameters/airborne", 0.1f),
            Condition("Airborne", "Land", "parameters/landed", 0.07f),
            Condition("Airborne", "Grounded", "parameters/grounded", 0.15f),
            Condition("Land", "Airborne", "parameters/airborne", 0.1f),
            landEnd,
        ]);

        graph.Nodes.AddRange([idle, walk, jog, sprint, jumpStanding, jumpRunning, landSoft, grounded, groundedPhase, airborne, machine, output]);

        library.Graph = graph;

        AnimationGraph strafe = new() { Root = "StrafeOutput" };
        AnimationGraphNode strafeOutput = new() { Name = "StrafeOutput", Type = AnimationGraphNodeType.Output, In = "StrafePhase", X = 560f, Y = 120f };
        AnimationGraphNode strafeSpace = new()
        {
            Name = "Strafe",
            Type = AnimationGraphNodeType.BlendSpace2D,
            Parameter = "parameters/aim_direction",
            X = 220f,
            Y = 120f,
            Points =
            [
                new AnimationGraphPoint { Node = "StrafeForward", Position2D = new Vector2(0f, 1f) },
                new AnimationGraphPoint { Node = "StrafeLeft", Position2D = new Vector2(-1f, 0f) },
                new AnimationGraphPoint { Node = "StrafeBack", Position2D = new Vector2(0f, -1f) },
                new AnimationGraphPoint { Node = "StrafeRight", Position2D = new Vector2(1f, 0f) },
            ],
        };
        strafe.Nodes.AddRange(
        [
            ClipNode("StrafeLeft", "walk_strafe_left", 40f, 40f),
            ClipNode("StrafeRight", "walk_strafe_right", 40f, 140f),
            ClipNode("StrafeForward", "walk_forward", 40f, 240f),
            ClipNode("StrafeBack", "walk_backward", 40f, 340f),
            strafeSpace,
            PhaseNode("StrafePhase", strafeSpace.Name, 390f, 120f),
            strafeOutput,
        ]);
        library.Layers =
        [
            new AnimationLibraryLayer
            {
                Name = "AimStrafe",
                Weight = 0f,
                BlendMode = AnimationLayerBlendMode.Override,
                MaskJoints = ["thigh_l", "calf_l", "foot_l", "ball_l", "thigh_r", "calf_r", "foot_r", "ball_r"],
                Graph = strafe,
            },
        ];
        return library;
    }

    private static AnimationGraphNode PhaseNode(string name, string child, float x, float y) => new()
    {
        Name = name,
        Type = AnimationGraphNodeType.TimeSeek,
        In = child,
        Parameter = "parameters/gait_phase",
        Value = -1f,
        X = x,
        Y = y,
    };

    private static AnimationGraphNode ClipNode(string name, string clip, float x, float y) => new()
    {
        Name = name,
        Type = AnimationGraphNodeType.Clip,
        Animation = clip,
        X = x,
        Y = y,
    };

    private static AnimationGraphTransition Condition(string from, string to, string parameter, float fade) => new()
    {
        From = from,
        To = to,
        XfadeTime = fade,
        SwitchMode = AnimationNodeStateMachineSwitchMode.Immediate,
        AdvanceMode = AnimationNodeStateMachineAdvanceMode.Enabled,
        AdvanceCondition = parameter,
        Reset = true,
    };
}
