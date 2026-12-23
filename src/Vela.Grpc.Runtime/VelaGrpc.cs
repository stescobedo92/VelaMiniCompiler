using Grpc.Net.Client;
using Vela.Grpc.Protocol;

namespace Vela.Grpc;

/// <summary>Static helpers emitted by the Vela gRPC core module.</summary>
public static class VelaGrpc
{
    /// <summary>Creates a gRPC server.</summary>
    public static GrpcServer CreateServer(string host, int port) => GrpcServer.Create(host, port);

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
    public static string ClientCall(string host, int port, string method, string body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        using var channel = GrpcChannel.ForAddress($"http://{host}:{port}");
        var client = new VelaRpc.VelaRpcClient(channel);
        var response = client.Call(new RpcRequest { Method = method, Body = body ?? string.Empty });
        return response.Body;
    }
}
