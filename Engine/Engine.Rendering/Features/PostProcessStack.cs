using Engine.Scene;

namespace Engine.Rendering;

[InspectorTooltip("Ordered stack of fullscreen post-process effects for this camera. Each effect is a project shader whose header (//#param, //#require, //#stage) describes its parameters.")]
public sealed class PostProcessStack : Component
{
    [InspectorHidden]
    public List<PostProcessStep> Steps { get; set; } = [];

    public static string? ResolveShaderPath(string? projectRoot, string? shader)
    {
        if (string.IsNullOrWhiteSpace(shader))
            return null;
        if (Path.IsPathRooted(shader))
            return Exists(shader) ? Path.GetFullPath(shader) : null;
        if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            string candidate = Path.GetFullPath(Path.Combine(projectRoot, shader.Replace('\\', '/')));
            if (Exists(candidate))
                return candidate;
        }
        string relative = Path.GetFullPath(shader);
        return Exists(relative) ? relative : null;
    }

    private static bool Exists(string path) => Engine.Core.VirtualFileSystem.Exists(path) || File.Exists(path);
}
