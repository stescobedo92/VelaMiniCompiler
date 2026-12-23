using System.Collections.Concurrent;
using Vela.Grpc.Protobuf;
using Vela.Runtime;

namespace Vela.Grpc;

internal sealed record GrpcHealthRequest(string Service);

internal sealed record GrpcHealthResponse(int Status);

/// <summary>The standard service <c>grpc.health.v1.Health</c>, which Kubernetes and load balancers call.</summary>
internal sealed class GrpcHealth
{
    private const int Serving = 1;
    private const int NotServing = 2;

    private static readonly GrpcDefinition None = new("", static () => []);
    private readonly ConcurrentDictionary<string, bool> _services = new(StringComparer.Ordinal) { [""] = true };

    public static GrpcCodec<GrpcHealthRequest> Request { get; } = GrpcCodec.Create<RequestFields, GrpcHealthRequest>("HealthCheckRequest", None);
    public static GrpcCodec<GrpcHealthResponse> Response { get; } = GrpcCodec.Create<ResponseFields, GrpcHealthResponse>("HealthCheckResponse", None);

    public void Set(string service, bool isServing) => _services[service] = isServing;

    public ValueTask<Result<GrpcHealthResponse, GrpcError>> CheckAsync(string service) => new(_services.TryGetValue(service, out var isServing)
        ? Result.Ok<GrpcHealthResponse, GrpcError>(new GrpcHealthResponse(isServing ? Serving : NotServing))
        : Result.Fail<GrpcHealthResponse, GrpcError>(new GrpcError("NOT_FOUND", "Unknown service.")));

    private readonly struct RequestFields : IProtoMessage<GrpcHealthRequest>
    {
        public static void Write(ref ProtoWriter writer, GrpcHealthRequest value) => writer.Field<ProtoText, string>(1, value.Service);

        public static GrpcHealthRequest Read(ref ProtoReader reader)
        {
            var service = "";
            while (reader.Next(out var number))
            {
                if (number == 1)
                {
                    service = reader.Value<ProtoText, string>();
                }
                else
                {
                    reader.Skip();
                }
            }

            return new GrpcHealthRequest(service);
        }
    }

    private readonly struct ResponseFields : IProtoMessage<GrpcHealthResponse>
    {
        public static void Write(ref ProtoWriter writer, GrpcHealthResponse value) => writer.Field<ProtoInt, int>(1, value.Status);

        public static GrpcHealthResponse Read(ref ProtoReader reader)
        {
            var status = 0;
            while (reader.Next(out var number))
            {
                if (number == 1)
                {
                    status = reader.Value<ProtoInt, int>();
                }
                else
                {
                    reader.Skip();
                }
            }

            return new GrpcHealthResponse(status);
        }
    }
}
