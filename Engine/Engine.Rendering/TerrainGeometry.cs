using Engine.Mathematics;

namespace Engine.Rendering;

public static partial class TerrainGeometry
{
    public static void BuildChunk(Terrain terrain, int chunkX, int chunkZ, int lod, out Vertex[] vertices, out uint[] indices)
    {
        TerrainData data = terrain.Data ?? throw new InvalidOperationException("Terrain data is not loaded.");
        int span = Math.Clamp(terrain.ChunkResolution, 2, 1024);
        int startX = checked(chunkX * span);
        int startZ = checked(chunkZ * span);
        int endX = Math.Min(startX + span, data.Width - 1);
        int endZ = Math.Min(startZ + span, data.Depth - 1);
        if (startX < 0 || startZ < 0 || startX >= endX || startZ >= endZ)
            throw new ArgumentOutOfRangeException(nameof(chunkX));
        int step = 1 << Math.Clamp(lod, 0, 10);
        int columns = (endX - startX + step - 1) / step + 1;
        int rows = (endZ - startZ + step - 1) / step + 1;
        vertices = new Vertex[checked(columns * rows)];
        indices = new uint[checked((columns - 1) * (rows - 1) * 6)];
        float sx = terrain.SizeX / (data.Width - 1);
        float sz = terrain.SizeZ / (data.Depth - 1);
        for (int z = 0; z < rows; z++)
        {
            int sampleZ = Math.Min(startZ + z * step, endZ);
            for (int x = 0; x < columns; x++)
            {
                int sampleX = Math.Min(startX + x * step, endX);
                int left = sampleX - 1;
                int right = sampleX + 1;
                int back = sampleZ - 1;
                int front = sampleZ + 1;
                float dx = (terrain.SampleHeightWithNeighbors(right, sampleZ, true) - terrain.SampleHeightWithNeighbors(left, sampleZ, true)) * terrain.HeightScale / MathF.Max((right - left) * sx, 1e-6f);
                float dz = (terrain.SampleHeightWithNeighbors(sampleX, front, true) - terrain.SampleHeightWithNeighbors(sampleX, back, true)) * terrain.HeightScale / MathF.Max((front - back) * sz, 1e-6f);
                vertices[z * columns + x] = new Vertex
                {
                    Position = new Vector3(sampleX * sx, data.GetHeight(sampleX, sampleZ) * terrain.HeightScale, sampleZ * sz),
                    Normal = new Vector3(-dx, 1f, -dz).Normalized,
                    UV = new Vector2(((float)(sampleX - startX) / (endX - startX) * 127f + 0.5f) / 128f,
                        ((float)(sampleZ - startZ) / (endZ - startZ) * 127f + 0.5f) / 128f),
                    Tangent = new Vector4(1f, dx, 0f, 1f),
                };
            }
        }
        int index = 0;
        for (int z = 0; z < rows - 1; z++)
        for (int x = 0; x < columns - 1; x++)
        {
            uint a = (uint)(z * columns + x);
            uint b = a + 1;
            uint c = a + (uint)columns;
            uint d = c + 1;
            indices[index++] = a;
            indices[index++] = c;
            indices[index++] = b;
            indices[index++] = b;
            indices[index++] = c;
            indices[index++] = d;
        }
    }
}
