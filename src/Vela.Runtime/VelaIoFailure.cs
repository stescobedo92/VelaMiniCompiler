namespace Vela.Runtime;

/// <summary>Turns the exceptions of a file, a folder or a stream into a <see cref="VelaIoException"/>.</summary>
internal static class VelaIoFailure
{
    /// <summary>Gives the failure of Vela for <paramref name="error"/>, or null when the error is not one of a file.</summary>
    internal static VelaIoException? Translate(Exception error, string? sourceLocation) => error switch
    {
        ObjectDisposedException => new VelaIoException("The stream is closed.", sourceLocation, error),
        IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException =>
            new VelaIoException(VelaFailure.Explain(error), sourceLocation, error),
        _ => null
    };
}
