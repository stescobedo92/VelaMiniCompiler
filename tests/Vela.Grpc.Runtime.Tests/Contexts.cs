using System.Buffers;
using Grpc.Core;

namespace Vela.Grpc.Runtime.Tests;

/// <summary>Receives a message in memory, as gRPC does.</summary>
internal sealed class Buffered : SerializationContext
{
    private readonly ArrayBufferWriter<byte> _writer = new(1024);
    private int _expected = -1;

    public byte[] Written
    {
        get
        {
            Xunit.Assert.Equal(_expected, _writer.WrittenCount);
            return _writer.WrittenSpan.ToArray();
        }
    }

    public void Clear() => _writer.ResetWrittenCount();

    public override IBufferWriter<byte> GetBufferWriter() => _writer;

    public override void SetPayloadLength(int payloadLength) => _expected = payloadLength;

    public override void Complete()
    {
    }
}

/// <summary>Gives a message in two pieces when it can be split, since the network does not respect the limits of a message.</summary>
internal sealed class Payload(byte[] bytes) : DeserializationContext
{
    public override int PayloadLength => bytes.Length;

    public override byte[] PayloadAsNewBuffer() => bytes;

    public override ReadOnlySequence<byte> PayloadAsReadOnlySequence()
    {
        if (bytes.Length % 2 == 0)
        {
            return new ReadOnlySequence<byte>(bytes);
        }

        var first = new Segment(bytes.AsMemory(0, bytes.Length / 2), 0);
        var second = new Segment(bytes.AsMemory(bytes.Length / 2), bytes.Length / 2);
        first.Follow(second);
        return new ReadOnlySequence<byte>(first, 0, second, second.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long index) => (Memory, RunningIndex) = (memory, index);

        public void Follow(Segment next) => Next = next;
    }
}
