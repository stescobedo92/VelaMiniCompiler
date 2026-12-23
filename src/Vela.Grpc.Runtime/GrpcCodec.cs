using System.Buffers;
using System.Text;
using Grpc.Core;
using Vela.Grpc.Protobuf;

namespace Vela.Grpc;

/// <summary>The definition of a message or an enum, as it appears in a <c>.proto</c> file.</summary>
/// <param name="definition">The text of the definition.</param>
/// <param name="uses">Returns the types that it mentions. It runs after all of them exist, so types can refer to each other.</param>
public sealed class GrpcDefinition(string definition, Func<GrpcDefinition[]> uses)
{
    internal string Text { get; } = definition;
    internal GrpcDefinition[] Uses => uses();
}

/// <summary>Turns the messages of one type into bytes and back. A message that is not valid throws a <see cref="ProtoException"/>.</summary>
public sealed class GrpcCodec<T> where T : class
{
    internal GrpcCodec(string name, GrpcDefinition definition, Func<T, SerializationContext, int> write, Func<DeserializationContext, T> read)
    {
        Name = name;
        Definition = definition;
        Write = write;
        Read = read;
        Marshaller = new Marshaller<T>(WriteForServer, ReadFromServer);
    }

    internal string Name { get; }
    internal GrpcDefinition Definition { get; }

    /// <summary>Writes a message and returns its size.</summary>
    internal Func<T, SerializationContext, int> Write { get; }
    internal Func<DeserializationContext, T> Read { get; }

    /// <summary>Gets the functions for a client. The ones of a server belong to its methods, which report the errors.</summary>
    internal Marshaller<T> Marshaller { get; }

    private void WriteForServer(T value, SerializationContext context)
    {
        try
        {
            Write(value, context);
        }
        catch (ProtoException exception)
        {
            throw new GrpcRejection(new Status(StatusCode.Internal, exception.Message));
        }
    }

    private T ReadFromServer(DeserializationContext context)
    {
        try
        {
            return Read(context);
        }
        catch (ProtoException exception)
        {
            // INVALID_ARGUMENT would say that the request was wrong.
            throw new GrpcRejection(new Status(StatusCode.Internal, $"The reply is not valid. {exception.Message}"));
        }
    }
}

/// <summary>Creates the codecs of the messages.</summary>
public static class GrpcCodec
{
    /// <summary>Creates the codec of a record.</summary>
    /// <param name="name">The name of the message.</param>
    /// <param name="definition">Its definition.</param>
    public static GrpcCodec<T> Create<TMessage, T>(string name, GrpcDefinition definition)
        where TMessage : struct, IProtoMessage<T> where T : class =>
        new(name, definition, Write<TMessage, T>, Read<TMessage, T>);

    private static int Write<TMessage, T>(T value, SerializationContext context) where TMessage : struct, IProtoMessage<T>
    {
        var writer = new ProtoWriter(512);
        try
        {
            TMessage.Write(ref writer, value);
            var message = writer.Written;
            context.SetPayloadLength(message.Length);
            context.GetBufferWriter().Write(message);
            context.Complete();
            return message.Length;
        }
        catch (EncoderFallbackException)
        {
            throw new ProtoException("A text of the message has an incomplete Unicode character.");
        }
        finally
        {
            writer.Dispose();
        }
    }

    private static T Read<TMessage, T>(DeserializationContext context) where TMessage : struct, IProtoMessage<T>
    {
        var payload = context.PayloadAsReadOnlySequence();
        byte[]? copy = null;
        try
        {
            if (!payload.IsSingleSegment)
            {
                copy = ArrayPool<byte>.Shared.Rent(checked((int)payload.Length));
                payload.CopyTo(copy);
            }

            var reader = new ProtoReader(copy is null ? payload.FirstSpan : copy.AsSpan(0, (int)payload.Length));
            return TMessage.Read(ref reader);
        }
        finally
        {
            if (copy is not null)
            {
                ArrayPool<byte>.Shared.Return(copy);
            }
        }
    }
}
