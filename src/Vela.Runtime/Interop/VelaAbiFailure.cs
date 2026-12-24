using System.Text;

namespace Vela.Runtime.Interop;

/// <summary>Moves a failure across the boundary of a native library, which can only return a status.</summary>
public static class VelaAbiFailure
{
    /// <summary>Gives the status that an exported function returns for a failure.</summary>
    /// <param name="error">The failure.</param>
    public static int StatusOf(Exception error) => (int)(error switch
    {
        DecoderFallbackException => VelaAbiStatus.InvalidUtf8,
        ArgumentException => VelaAbiStatus.InvalidArgument,
        OperationCanceledException or VelaCancellationException => VelaAbiStatus.Cancelled,
        // A module that reports its own time limit keeps the cancellation of .NET as the inner exception.
        TimeoutException or VelaRuntimeException { InnerException: TimeoutException or OperationCanceledException } => VelaAbiStatus.TimedOut,
        _ => VelaAbiStatus.InternalError
    });

    /// <summary>Gives the failure of a program that called an imported function.</summary>
    /// <param name="status">The status that the library returned.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    public static VelaRuntimeException Create(int status, string sourceLocation) => (VelaAbiStatus)status == VelaAbiStatus.Cancelled
        ? new VelaCancellationException(sourceLocation)
        : new VelaIoException($"The native library reported the status {status} ({(VelaAbiStatus)status}).", sourceLocation);
}
