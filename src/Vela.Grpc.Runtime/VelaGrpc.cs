using Grpc.Core;
using Grpc.Net.Client;
using Vela.Grpc.Protocol;
using Vela.Runtime;

namespace Vela.Grpc;

/// <summary>Static helpers emitted by the Vela gRPC core module.</summary>
public static class VelaGrpc
{
    /// <summary>Creates a gRPC server.</summary>
    public static GrpcServer CreateServer(string host, int port, string? sourceLocation = null) => GrpcServer.Create(host, port, sourceLocation);

    /// <summary>Maps a unary method handler.</summary>
    public static void Map(GrpcServer server, string method, Func<string, string> handler)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Map(method, handler);
    }

    /// <summary>Starts the server and returns the bound port.</summary>
    public static int Start(GrpcServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.Start();
    }

    /// <summary>Runs until shutdown.</summary>
    public static int Run(GrpcServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return server.Run();
    }

    /// <summary>Stops the server.</summary>
    public static void Stop(GrpcServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        server.Stop();
    }

    /// <summary>Calls a method registered with <see cref="Map"/> on a running Vela gRPC server.</summary>
    /// <exception cref="VelaNetworkException">The server did not answer or rejected the call. The text starts with the code of gRPC.</exception>
    public static string ClientCall(string host, int port, string method, string body, string? sourceLocation = null)
    {
        VelaNetworkFailure.RequireText(host, "address of the server", sourceLocation);
        VelaNetworkFailure.RequireText(method, "name of the method", sourceLocation);
        try
        {
            using var channel = GrpcChannel.ForAddress($"http://{host}:{port}");
            var client = new VelaRpc.VelaRpcClient(channel);
            var response = client.Call(new RpcRequest { Method = method, Body = body ?? string.Empty });
            return response.Body;
        }
        catch (RpcException error)
        {
            var reason = GrpcError.From(error.Status);
            throw new VelaNetworkException($"{reason.Code}: {reason.Message}", sourceLocation, error);
        }
        catch (Exception error) when (VelaNetworkFailure.Translate(error, sourceLocation) is { } failure)
        {
            throw failure;
        }
    }
}
