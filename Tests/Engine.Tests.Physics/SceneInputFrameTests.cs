using System.Buffers.Binary;
using Engine.Physics.Networking;
using Xunit;

namespace Engine.Tests.Physics;

public sealed class SceneInputFrameTests
{
    [Fact]
    public void EncodeSortsCommandsAndCopiesPayloads()
    {
        byte[] firstInput = [3, 4];
        byte[] secondInput = [1, 2];
        byte[] thirdInput = [5];
        SceneInputCommand[] commands =
        [
            new(2, 4, firstInput),
            new(1, 5, secondInput),
            new(2, 1, thirdInput),
        ];

        byte[] encoded = SceneInputFrame.Encode(commands, 16, 128);
        firstInput[0] = 99;
        secondInput[0] = 99;
        IReadOnlyList<SceneInputCommand> decoded = SceneInputFrame.Decode(encoded, 16);

        Assert.Collection(decoded,
            command =>
            {
                Assert.Equal(1, command.PlayerId);
                Assert.Equal(5, command.EntityId);
                Assert.Equal(new byte[] { 1, 2 }, command.Input.ToArray());
            },
            command =>
            {
                Assert.Equal(2, command.PlayerId);
                Assert.Equal(1, command.EntityId);
                Assert.Equal(new byte[] { 5 }, command.Input.ToArray());
            },
            command =>
            {
                Assert.Equal(2, command.PlayerId);
                Assert.Equal(4, command.EntityId);
                Assert.Equal(new byte[] { 3, 4 }, command.Input.ToArray());
            });
    }

    [Fact]
    public void EncodeRejectsInvalidIdsDuplicatesCountAndLimits()
    {
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Encode([new(0, 1, new byte[] { 1 })], 16, 128));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Encode([new(1, 0, new byte[] { 1 })], 16, 128));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Encode(
            [new(1, 2, new byte[] { 1 }), new(1, 2, new byte[] { 2 })], 16, 128));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Encode(
            Enumerable.Range(1, 257).Select(index => new SceneInputCommand(index, index, ReadOnlyMemory<byte>.Empty)).ToArray(), 16, 4096));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Encode([new(1, 2, new byte[] { 1, 2 })], 1, 128));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Encode([new(1, 2, new byte[] { 1, 2 })], 16, 10));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Encode([], 16, 1));
    }

    [Fact]
    public void DecodeRejectsMalformedFramesAndConfiguredLimitViolations()
    {
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(ReadOnlyMemory<byte>.Empty, 16));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(new byte[] { 1, 0, 1 }, 16));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(BuildSingleCommand(1, 2, 2, [7]), 16));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(new byte[] { 0, 0, 7 }, 16));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(new byte[] { 1, 1 }, 16));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(BuildSingleCommand(1, 2, 2, [7, 8]), 1));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(BuildSingleCommand(0, 2, 0, []), 16));
        Assert.Throws<InvalidDataException>(() => SceneInputFrame.Decode(BuildDuplicateCommands(), 16));
    }

    private static byte[] BuildSingleCommand(int player, int entity, ushort length, byte[] input)
    {
        byte[] payload = new byte[sizeof(ushort) + sizeof(int) * 2 + sizeof(ushort) + input.Length];
        Span<byte> destination = payload;
        BinaryPrimitives.WriteUInt16LittleEndian(destination, 1);
        BinaryPrimitives.WriteInt32LittleEndian(destination[sizeof(ushort)..], player);
        BinaryPrimitives.WriteInt32LittleEndian(destination[(sizeof(ushort) + sizeof(int))..], entity);
        BinaryPrimitives.WriteUInt16LittleEndian(destination[(sizeof(ushort) + sizeof(int) * 2)..], length);
        input.CopyTo(destination[(sizeof(ushort) + sizeof(int) * 2 + sizeof(ushort))..]);
        return payload;
    }

    private static byte[] BuildDuplicateCommands()
    {
        byte[] payload = new byte[sizeof(ushort) + 2 * (sizeof(int) * 2 + sizeof(ushort))];
        Span<byte> destination = payload;
        BinaryPrimitives.WriteUInt16LittleEndian(destination, 2);
        for (int i = 0; i < 2; i++)
        {
            Span<byte> record = destination[(sizeof(ushort) + i * (sizeof(int) * 2 + sizeof(ushort)))..];
            BinaryPrimitives.WriteInt32LittleEndian(record, 1);
            BinaryPrimitives.WriteInt32LittleEndian(record[sizeof(int)..], 2);
            BinaryPrimitives.WriteUInt16LittleEndian(record[(sizeof(int) * 2)..], 0);
        }
        return payload;
    }
}
