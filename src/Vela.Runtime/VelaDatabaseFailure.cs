using System.Data.Common;

namespace Vela.Runtime;

/// <summary>Turns the exceptions of a database provider into failures that a Vela program can catch.</summary>
public static class VelaDatabaseFailure
{
    /// <summary>
    /// Creates the Vela failure for <paramref name="error"/>. It is called from the filter of a catch, so an operation
    /// that succeeds does no extra work.
    /// </summary>
    /// <param name="error">The exception that left the provider.</param>
    /// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
    /// <param name="classify">Reads the kind and the code from an exception of the engine.</param>
    /// <param name="fallback">The kind of an error that does not come from the engine, such as a wrong argument.</param>
    /// <returns>The failure to throw, or null when the exception must continue as it is.</returns>
    public static VelaRuntimeException? Translate(Exception error, string? sourceLocation,
        Func<DbException, (string Kind, string Code)> classify, string fallback = VelaDatabaseException.Other)
    {
        ArgumentNullException.ThrowIfNull(classify);
        switch (error)
        {
            // The shared code reads rows and scripts without knowing where the program called it.
            case VelaIoException { SourceLocation: null } when sourceLocation is not null:
                return new VelaIoException(error.Message, sourceLocation, error);
            case VelaDatabaseException { SourceLocation: null } known when sourceLocation is not null:
                return new VelaDatabaseException(known.Message, known.Kind, known.Code, sourceLocation, known);
            case VelaRuntimeException:
                return null;
            case OperationCanceledException:
                return new VelaCancellationException(sourceLocation, error);
            case DbException failure:
                var (kind, code) = classify(failure);
                return new VelaDatabaseException(failure.Message.TrimEnd(), kind, code, sourceLocation, failure);
            case TimeoutException:
                return new VelaDatabaseException(error.Message, VelaDatabaseException.Unavailable, "", sourceLocation, error);
            case IOException or UnauthorizedAccessException:
                return new VelaIoException(error.Message, sourceLocation, error);
            case InvalidOperationException or ArgumentException or FormatException or NotSupportedException or InvalidCastException or OverflowException:
                return new VelaDatabaseException(VelaFailure.Explain(error), fallback, "", sourceLocation, error);
            default:
                return null;
        }
    }

    /// <summary>Creates the failure of an operation on a closed database.</summary>
    public static VelaDatabaseException Closed(string engine) => new($"The {engine} database is closed.", VelaDatabaseException.Unavailable, "");

    /// <summary>Creates the failure of a transaction that starts inside another one.</summary>
    public static VelaDatabaseException Nested() => new("Nested transactions are not supported.", VelaDatabaseException.Other, "");

    /// <summary>Creates the failure of a commit or a rollback without a transaction.</summary>
    public static VelaDatabaseException NoTransaction() => new("No active transaction.", VelaDatabaseException.Other, "");

    /// <summary>Creates the failure of a migration inside a transaction.</summary>
    public static VelaDatabaseException MigrationInTransaction() => new("Migrations cannot run inside a transaction.", VelaDatabaseException.Other, "");
}
