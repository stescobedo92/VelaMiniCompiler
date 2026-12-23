using Grpc.Core;

namespace Vela.Grpc;

/// <summary>Which sides of a method send many messages.</summary>
public enum GrpcKind
{
    /// <summary>One request and one response.</summary>
    Unary,

    /// <summary>One request and many responses.</summary>
    ServerStream,

    /// <summary>Many requests and one response.</summary>
    ClientStream,

    /// <summary>Many requests and many responses.</summary>
    Duplex
}

/// <summary>
/// The name and the messages of a method. A program creates one for each place that uses a method and keeps it, because
/// the client remembers every description that it has seen.
/// </summary>
public sealed class GrpcEndpoint<TRequest, TResponse> where TRequest : class where TResponse : class
{
    /// <summary>Describes a method such as <c>shop.Orders/Get</c>.</summary>
    public GrpcEndpoint(string name, GrpcKind kind, GrpcCodec<TRequest> request, GrpcCodec<TResponse> response)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(response);
        var slash = name.IndexOf('/');
        if (slash <= 0 || slash == name.Length - 1)
        {
            throw new ArgumentException($"'{name}' is not a method such as 'shop.Orders/Get'.", nameof(name));
        }

        Name = name;
        Kind = kind;
        Request = request;
        Response = response;
        var type = kind switch
        {
            GrpcKind.Unary => MethodType.Unary,
            GrpcKind.ServerStream => MethodType.ServerStreaming,
            GrpcKind.ClientStream => MethodType.ClientStreaming,
            _ => MethodType.DuplexStreaming
        };
        Method = new Method<TRequest, TResponse>(type, name[..slash], name[(slash + 1)..], request.Marshaller, response.Marshaller);
    }

    internal string Name { get; }
    internal GrpcKind Kind { get; }
    internal GrpcCodec<TRequest> Request { get; }
    internal GrpcCodec<TResponse> Response { get; }
    internal Method<TRequest, TResponse> Method { get; }
}
