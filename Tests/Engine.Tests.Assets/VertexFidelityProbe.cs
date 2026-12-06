using System.Text;
using Engine.Assets;
using Engine.Mathematics;
using Engine.Rendering;
using Xunit;

namespace Engine.Tests.Assets;

public sealed class VertexFidelityProbe
{
    [Fact]
    public void Probe_LeafVertexFidelity()
    {
        string report = Path.Combine(Path.GetTempPath(), "vertex-fidelity.txt");
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        string? model = null;
        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, "Projects", "SimpleVehicle", "Models", "Car.fbx");
            if (File.Exists(candidate))
            {
                model = candidate;
                break;
            }
            directory = directory.Parent;
        }
        if (model is null)
        {
            File.WriteAllText(report, "model not found");
            return;
        }
        ModelData data = AssimpModelLoader.LoadModel(model);
        StringBuilder text = new();
        int checkedParts = 0;
        foreach (ModelPart part in data.Parts)
        {
            (Vertex[] vertices, uint[] indices) = data.ExtractPart(part.Id);
            if (indices.Length < 3 * 2000)
                continue;
            MeshClusterData dag = MeshClusterBuilder.Build(vertices, indices,
                new MeshClusterOptions(TrianglesPerCluster: 256)).Clusters;
            Dictionary<(long, long, long, long, long, long, long), int> source = [];
            foreach (Vertex vertex in vertices)
                source[Key(vertex)] = source.GetValueOrDefault(Key(vertex)) + 1;
            Dictionary<(long, long, long, long, long, long, long), int> built = [];
            int leafVertices = 0;
            foreach (ClusterData cluster in dag.Clusters)
            {
                if (cluster.HasChildren)
                    continue;
                for (int index = 0; index < cluster.VertexCount; index++)
                {
                    Vertex vertex = dag.Vertices[(int)cluster.VertexOffset + index];
                    built[Key(vertex)] = built.GetValueOrDefault(Key(vertex)) + 1;
                    leafVertices++;
                }
            }
            int dropped = 0;
            int invented = 0;
            foreach (((long, long, long, long, long, long, long) key, int count) in source)
            {
                if (!built.TryGetValue(key, out int found))
                    dropped += count;
                else if (found < count)
                    dropped += count - found;
            }
            foreach (((long, long, long, long, long, long, long) key, int count) in built)
            {
                if (!source.TryGetValue(key, out int found))
                    invented += count;
                else if (count > found)
                    invented += count - found;
            }
            text.AppendLine($"  {part.Name}: srcVerts={vertices.Length} leafVerts={leafVertices}"
                + $" uniqueSrc={source.Count} uniqueDag={built.Count}"
                + $" missingInDag={dropped} newInDag={invented} clusters={dag.ClusterCount} levels={dag.Levels}");
            checkedParts++;
            if (checkedParts >= 8)
                break;
        }
        File.WriteAllText(report, text.ToString());
    }

    private static (long, long, long, long, long, long, long) Key(Vertex vertex) => (
        (long)MathF.Round(vertex.Position.X * 10000f),
        (long)MathF.Round(vertex.Position.Y * 10000f),
        (long)MathF.Round(vertex.Position.Z * 10000f),
        (long)MathF.Round(vertex.Normal.X * 1000f),
        (long)MathF.Round(vertex.Normal.Y * 1000f),
        (long)MathF.Round(vertex.Normal.Z * 1000f),
        (long)MathF.Round(vertex.UV.X * 10000f));
}