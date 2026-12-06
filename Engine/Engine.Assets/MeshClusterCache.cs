using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Engine.Animation;
using Engine.Rendering;

namespace Engine.Assets;

public static class MeshClusterCache
{
    private const int Version = 10;
    private const int Magic = 0x4743564D;

    public static MeshClusterBuildResult? TryLoad(
        string sourcePath,
        string partId,
        MeshClusterOptions options,
        string directory,
        CancellationToken cancellationToken = default,
        bool skinned = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        (long Length, long Stamp)? stamp = Core.VirtualFileSystem.TryGetStamp(sourcePath);
        if (stamp is null)
            return null;
        string path = CachePath(sourcePath, partId, options, directory, skinned);
        try
        {
            using FileStream stream = File.OpenRead(path);
            using BinaryReader reader = new(stream, Encoding.UTF8, true);
            if (reader.ReadInt32() != Magic || reader.ReadInt32() != Version
                || reader.ReadInt32() != Marshal.SizeOf<Vertex>()
                || reader.ReadInt32() != ClusterData.SizeInBytes
                || reader.ReadInt32() != ClusterGroup.SizeInBytes)
                return null;
            if (reader.ReadBoolean() != skinned)
                return null;
            if (reader.ReadInt64() != stamp.Value.Length || reader.ReadInt64() != stamp.Value.Stamp)
                return null;
            byte[] sourceHash = reader.ReadBytes(32);
            if (sourceHash.Length != 32
                || !CryptographicOperations.FixedTimeEquals(sourceHash, HashSource(sourcePath, cancellationToken)))
                return null;
            byte[] payloadHash = reader.ReadBytes(32);
            if (payloadHash.Length != 32)
                return null;
            if (reader.ReadString() != options.SettingsKey)
                return null;
            int levels = reader.ReadInt32();
            int sourceTriangles = reader.ReadInt32();
            int vertexCount = reader.ReadInt32();
            int indexCount = reader.ReadInt32();
            int clusterCount = reader.ReadInt32();
            int groupCount = reader.ReadInt32();
            bool hasSkin = reader.ReadBoolean();
            bool hasProxy = reader.ReadBoolean();
            if (levels <= 0 || vertexCount <= 0 || indexCount <= 0 || clusterCount <= 0 || groupCount <= 0
                || indexCount % 3 != 0 || hasSkin != skinned)
                return null;
            Vertex[] vertices = new Vertex[vertexCount];
            uint[] indices = new uint[indexCount];
            ClusterData[] clusters = new ClusterData[clusterCount];
            ClusterGroup[] groups = new ClusterGroup[groupCount];
            ReadBlocks(stream, MemoryMarshal.AsBytes(vertices.AsSpan()), cancellationToken);
            ReadBlocks(stream, MemoryMarshal.AsBytes(indices.AsSpan()), cancellationToken);
            ReadBlocks(stream, MemoryMarshal.AsBytes(clusters.AsSpan()), cancellationToken);
            ReadBlocks(stream, MemoryMarshal.AsBytes(groups.AsSpan()), cancellationToken);
            for (int index = 0; index < indices.Length; index++)
            {
                if ((index & 65535) == 0)
                    cancellationToken.ThrowIfCancellationRequested();
                if (indices[index] >= vertexCount)
                    return null;
            }
            SkinWeights? skin = null;
            if (hasSkin)
            {
                ushort[] joints = new ushort[vertexCount * SkinWeights.InfluencesPerVertex];
                float[] weights = new float[joints.Length];
                ReadBlocks(stream, MemoryMarshal.AsBytes(joints.AsSpan()), cancellationToken);
                ReadBlocks(stream, MemoryMarshal.AsBytes(weights.AsSpan()), cancellationToken);
                skin = new SkinWeights(joints, weights);
            }
            SimplifiedMesh? proxy = null;
            if (hasProxy)
                proxy = ReadProxy(stream, skinned, cancellationToken);
            if (stream.Position != stream.Length)
                return null;
            if (!IsConsistent(vertices.Length, indices.Length, clusters, groups))
                return null;
            byte[] actual = HashPayload(vertices, indices, clusters, groups, skin, proxy, cancellationToken);
            if (!CryptographicOperations.FixedTimeEquals(payloadHash, actual))
                return null;
            cancellationToken.ThrowIfCancellationRequested();
            return new MeshClusterBuildResult(new MeshClusterData
            {
                Vertices = vertices,
                Indices = indices,
                Clusters = clusters,
                Groups = groups,
                Skin = skin,
                Levels = levels,
                SourceTriangleCount = sourceTriangles,
            }, proxy);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException
            or UnauthorizedAccessException or ArgumentException or OverflowException or EndOfStreamException)
        {
            return null;
        }
    }

    public static void Save(
        string sourcePath,
        string partId,
        MeshClusterOptions options,
        string directory,
        MeshClusterBuildResult result,
        CancellationToken cancellationToken = default,
        bool skinned = false)
    {
        ArgumentNullException.ThrowIfNull(result);
        MeshClusterData data = result.Clusters;
        cancellationToken.ThrowIfCancellationRequested();
        (long Length, long Stamp)? stamp = Core.VirtualFileSystem.TryGetStamp(sourcePath);
        if (stamp is null || data.IsEmpty)
            return;
        string path = CachePath(sourcePath, partId, options, directory, skinned);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] sourceHash = HashSource(sourcePath, cancellationToken);
            Directory.CreateDirectory(directory);
            using (FileStream stream = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (BinaryWriter writer = new(stream, Encoding.UTF8, true))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(Marshal.SizeOf<Vertex>());
                writer.Write(ClusterData.SizeInBytes);
                writer.Write(ClusterGroup.SizeInBytes);
                writer.Write(skinned);
                writer.Write(stamp.Value.Length);
                writer.Write(stamp.Value.Stamp);
                writer.Write(sourceHash);
                writer.Write(HashPayload(data.Vertices, data.Indices, data.Clusters, data.Groups, data.Skin,
                    result.Proxy, cancellationToken));
                writer.Write(options.SettingsKey);
                writer.Write(data.Levels);
                writer.Write(data.SourceTriangleCount);
                writer.Write(data.Vertices.Length);
                writer.Write(data.Indices.Length);
                writer.Write(data.Clusters.Length);
                writer.Write(data.Groups.Length);
                writer.Write(data.IsSkinned);
                writer.Write(result.Proxy is not null);
                WriteBlocks(stream, MemoryMarshal.AsBytes(data.Vertices.AsSpan()), cancellationToken);
                WriteBlocks(stream, MemoryMarshal.AsBytes(data.Indices.AsSpan()), cancellationToken);
                WriteBlocks(stream, MemoryMarshal.AsBytes(data.Clusters.AsSpan()), cancellationToken);
                WriteBlocks(stream, MemoryMarshal.AsBytes(data.Groups.AsSpan()), cancellationToken);
                if (data.Skin is { } skin)
                {
                    WriteBlocks(stream, MemoryMarshal.AsBytes(skin.JointIndices), cancellationToken);
                    WriteBlocks(stream, MemoryMarshal.AsBytes(skin.Weights), cancellationToken);
                }
                if (result.Proxy is { } proxy)
                    WriteProxy(stream, proxy, cancellationToken);
                stream.Flush(true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            (long Length, long Stamp)? current = Core.VirtualFileSystem.TryGetStamp(sourcePath);
            if (current is null || current.Value.Length != stamp.Value.Length || current.Value.Stamp != stamp.Value.Stamp
                || !CryptographicOperations.FixedTimeEquals(sourceHash, HashSource(sourcePath, cancellationToken)))
                return;
            File.Move(temporary, path, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static SimplifiedMesh ReadProxy(Stream stream, bool skinned, CancellationToken cancellationToken)
    {
        using BinaryReader reader = new(stream, Encoding.UTF8, true);
        int vertexCount = reader.ReadInt32();
        int indexCount = reader.ReadInt32();
        float error = reader.ReadSingle();
        if (vertexCount <= 0 || indexCount <= 0 || indexCount % 3 != 0)
            throw new InvalidDataException("Invalid proxy mesh.");
        Vertex[] vertices = new Vertex[vertexCount];
        uint[] indices = new uint[indexCount];
        ReadBlocks(stream, MemoryMarshal.AsBytes(vertices.AsSpan()), cancellationToken);
        ReadBlocks(stream, MemoryMarshal.AsBytes(indices.AsSpan()), cancellationToken);
        SkinWeights? skin = null;
        if (skinned)
        {
            ushort[] joints = new ushort[vertexCount * SkinWeights.InfluencesPerVertex];
            float[] weights = new float[joints.Length];
            ReadBlocks(stream, MemoryMarshal.AsBytes(joints.AsSpan()), cancellationToken);
            ReadBlocks(stream, MemoryMarshal.AsBytes(weights.AsSpan()), cancellationToken);
            skin = new SkinWeights(joints, weights);
        }
        return new SimplifiedMesh(vertices, indices, error, skin);
    }

    private static void WriteProxy(Stream stream, SimplifiedMesh proxy, CancellationToken cancellationToken)
    {
        using BinaryWriter writer = new(stream, Encoding.UTF8, true);
        writer.Write(proxy.Vertices.Length);
        writer.Write(proxy.Indices.Length);
        writer.Write(proxy.Error);
        WriteBlocks(stream, MemoryMarshal.AsBytes(proxy.Vertices.AsSpan()), cancellationToken);
        WriteBlocks(stream, MemoryMarshal.AsBytes(proxy.Indices.AsSpan()), cancellationToken);
        if (proxy.Skin is { } skin)
        {
            WriteBlocks(stream, MemoryMarshal.AsBytes(skin.JointIndices), cancellationToken);
            WriteBlocks(stream, MemoryMarshal.AsBytes(skin.Weights), cancellationToken);
        }
    }

    private static bool IsConsistent(int vertexCount, int indexCount, ClusterData[] clusters, ClusterGroup[] groups)
    {
        foreach (ClusterData cluster in clusters)
        {
            if (cluster.VertexCount == 0 || cluster.IndexCount == 0
                || cluster.VertexOffset + cluster.VertexCount > vertexCount
                || cluster.IndexOffset + cluster.IndexCount > indexCount
                || cluster.GroupIndex >= groups.Length
                || cluster.ChildGroup >= groups.Length
                || !float.IsFinite(cluster.Error) || !float.IsFinite(cluster.BoundsRadius))
                return false;
        }
        for (int index = 0; index < groups.Length; index++)
        {
            ClusterGroup group = groups[index];
            if (group.ClusterCount == 0 || group.FirstCluster + group.ClusterCount > clusters.Length
                || group.ParentCluster >= clusters.Length
                || !float.IsFinite(group.Error) || !float.IsFinite(group.BoundsRadius))
                return false;
            for (uint offset = 0; offset < group.ClusterCount; offset++)
            {
                if (clusters[group.FirstCluster + offset].GroupIndex != (uint)index)
                    return false;
            }
        }
        return groups[0].ParentCluster < 0;
    }

    private static byte[] HashPayload(
        Vertex[] vertices,
        uint[] indices,
        ClusterData[] clusters,
        ClusterGroup[] groups,
        SkinWeights? skin,
        SimplifiedMesh? proxy,
        CancellationToken cancellationToken)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(MemoryMarshal.AsBytes(vertices.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(indices.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(clusters.AsSpan()));
        hash.AppendData(MemoryMarshal.AsBytes(groups.AsSpan()));
        if (skin is { } skinWeights)
        {
            hash.AppendData(MemoryMarshal.AsBytes(skinWeights.JointIndices));
            hash.AppendData(MemoryMarshal.AsBytes(skinWeights.Weights));
        }
        if (proxy is { } proxyMesh)
        {
            hash.AppendData(MemoryMarshal.AsBytes(proxyMesh.Vertices.AsSpan()));
            hash.AppendData(MemoryMarshal.AsBytes(proxyMesh.Indices.AsSpan()));
            if (proxyMesh.Skin is { } proxySkin)
            {
                hash.AppendData(MemoryMarshal.AsBytes(proxySkin.JointIndices));
                hash.AppendData(MemoryMarshal.AsBytes(proxySkin.Weights));
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return hash.GetHashAndReset();
    }

    private static byte[] HashSource(string sourcePath, CancellationToken cancellationToken)
    {
        using Stream stream = Core.VirtualFileSystem.OpenRead(sourcePath);
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[1024 * 1024];
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hash.AppendData(buffer, 0, read);
        }
        return hash.GetHashAndReset();
    }

    private static string CachePath(string sourcePath, string partId, MeshClusterOptions options, string directory,
        bool skinned)
    {
        string key = string.Join('|', Path.GetFullPath(sourcePath), partId, options.SettingsKey, skinned ? "skinned" : "static");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(directory, hash + ".clusters");
    }

    private static void ReadBlocks(Stream stream, Span<byte> bytes, CancellationToken token)
    {
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(bytes.Length, 1024 * 1024);
            stream.ReadExactly(bytes[..count]);
            bytes = bytes[count..];
        }
    }

    private static void WriteBlocks(Stream stream, ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(bytes.Length, 1024 * 1024);
            stream.Write(bytes[..count]);
            bytes = bytes[count..];
        }
    }
}
