using Grpc.Core;
using Vela.Runtime;

namespace Vela.Grpc;

/// <summary>
/// An error that the server chose for its client. Another <see cref="RpcException"/>, such as the one of a call to a second
/// service, describes the inside of this server.
/// </summary>
internal sealed class GrpcRejection(Status status) : RpcException(status);

/// <summary>Why a call failed: one of the 16 codes of gRPC and a text for the other side.</summary>
public sealed record GrpcError(string Code, string Message)
{
    // In the order of their numbers.
    private static readonly string[] Codes =
    [
        "OK", "CANCELLED", "UNKNOWN", "INVALID_ARGUMENT", "DEADLINE_EXCEEDED", "NOT_FOUND", "ALREADY_EXISTS", "PERMISSION_DENIED",
        "RESOURCE_EXHAUSTED", "FAILED_PRECONDITION", "ABORTED", "OUT_OF_RANGE", "UNIMPLEMENTED", "INTERNAL", "UNAVAILABLE", "DATA_LOSS",
        "UNAUTHENTICATED"
    ];

    /// <summary>Creates an error with a code such as <c>NOT_FOUND</c>.</summary>
    public static GrpcError Create(string code, string message, string? sourceLocation = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        return IsCode(code) ? new GrpcError(code, message) : throw new VelaNetworkException($"'{code}' is not an error code of gRPC.", sourceLocation);
    }

    /// <summary>Returns whether a text is the code of an error.</summary>
    public static bool IsCode(string code) => Array.IndexOf(Codes, code) > 0;

    internal GrpcRejection ToException() => new(new Status((StatusCode)Array.IndexOf(Codes, Code), Message));

    internal static GrpcError From(Status status) =>
        // The number comes from the other side and can also be negative.
        new((uint)status.StatusCode < (uint)Codes.Length ? Codes[(int)status.StatusCode] : "UNKNOWN", status.Detail);
}
