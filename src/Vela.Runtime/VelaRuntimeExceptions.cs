namespace Vela.Runtime;

/// <summary>Base class for deterministic runtime failures raised by generated Vela programs.</summary>
public abstract class VelaRuntimeException : Exception
{
    /// <summary>Initializes a Vela runtime failure with optional source and inner-exception context.</summary>
    protected VelaRuntimeException(string message, string? sourceLocation = null, Exception? innerException = null)
        : base(FormatMessage(message, sourceLocation), innerException)
    {
        SourceLocation = sourceLocation;
    }

    /// <summary>Gets the original Vela source location when supplied by generated code.</summary>
    public string? SourceLocation { get; }

    private static string FormatMessage(string message, string? sourceLocation) => string.IsNullOrWhiteSpace(sourceLocation)
        ? message
        : $"{message} ({sourceLocation})";
}

/// <summary>Thrown when a checked Vela arithmetic operation exceeds its type range.</summary>
public sealed class VelaOverflowException(string operation, string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException($"Arithmetic overflow during '{operation}'.", sourceLocation, innerException);

/// <summary>Thrown when a Vela arithmetic operation has no permitted finite result.</summary>
public sealed class VelaArithmeticException(string operation, string? sourceLocation = null)
    : VelaRuntimeException($"Invalid arithmetic operation '{operation}'.", sourceLocation);

/// <summary>Thrown when generated Vela code dereferences a null reference.</summary>
public sealed class VelaNullReferenceException(string? sourceLocation = null)
    : VelaRuntimeException("Cannot dereference a null value.", sourceLocation);

/// <summary>Thrown when an array or vector index is outside its permitted bounds.</summary>
public sealed class VelaIndexOutOfRangeException(int index, int length, string? sourceLocation = null)
    : VelaRuntimeException($"Index {index} is outside the valid range [0, {Math.Max(0, length - 1)}] for length {length}.", sourceLocation)
{
    /// <summary>Gets the requested zero-based index.</summary>
    public int Index { get; } = index;

    /// <summary>Gets the collection length at the failed access.</summary>
    public int Length { get; } = length;
}

/// <summary>Thrown when a map is read with a key it does not contain.</summary>
public sealed class VelaKeyNotFoundException(string key, string? sourceLocation = null)
    : VelaRuntimeException($"Key '{key}' was not found in the map.", sourceLocation)
{
    /// <summary>Gets a bounded, culture-invariant rendering of the missing key.</summary>
    public string Key { get; } = key;
}

/// <summary>Thrown when a boxed Vela value cannot be converted to the requested type.</summary>
public sealed class VelaInvalidCastException(string expectedType, string actualType, string? sourceLocation = null)
    : VelaRuntimeException($"Cannot unbox value of type '{actualType}' as '{expectedType}'.", sourceLocation);

/// <summary>Thrown when text or structured input is malformed.</summary>
public sealed class VelaFormatException(string message, string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException(message, sourceLocation, innerException);

/// <summary>Thrown when an explicit Vela file operation fails.</summary>
public sealed class VelaIoException(string message, string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException(message, sourceLocation, innerException);

/// <summary>Thrown when an explicit Vela network operation fails.</summary>
public sealed class VelaNetworkException(string message, string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException(message, sourceLocation, innerException);

/// <summary>Thrown when an <c>assert</c> does not hold.</summary>
public sealed class VelaAssertionException(string message, string? sourceLocation = null)
    : VelaRuntimeException(message, sourceLocation);

/// <summary>Thrown when a SQL engine rejects an operation or cannot be reached.</summary>
/// <param name="message">The text of the engine.</param>
/// <param name="kind">One of the constants of this class. It means the same for every engine.</param>
/// <param name="code">The code that the engine gives to the error, or an empty text when it has none.</param>
/// <param name="sourceLocation">The Vela source location as <c>file:line:column</c>, when known.</param>
/// <param name="innerException">The exception of the database provider.</param>
public sealed class VelaDatabaseException(string message, string kind, string code, string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException(message, sourceLocation, innerException)
{
    /// <summary>A row with the same primary key or unique value exists.</summary>
    public const string Unique = "unique";

    /// <summary>A row refers to another row that does not exist, or that cannot be deleted.</summary>
    public const string ForeignKey = "foreign_key";

    /// <summary>A required column has no value.</summary>
    public const string NotNull = "not_null";

    /// <summary>A CHECK condition or a strict column type does not hold.</summary>
    public const string Check = "check";

    /// <summary>Another connection holds the data. The same transaction can succeed later.</summary>
    public const string Busy = "busy";

    /// <summary>The database cannot be opened or reached, or the connection is closed.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>The engine does not accept the statement, for example because a table does not exist.</summary>
    public const string Syntax = "syntax";

    /// <summary>Any other failure. <see cref="Code"/> says more.</summary>
    public const string Other = "other";

    /// <summary>Gets what happened, in a form that does not depend on the engine.</summary>
    public string Kind { get; } = kind;

    /// <summary>Gets the code of the engine: a SQLSTATE in PostgreSQL, a number in SQLite, and a class of errors in DuckDB.</summary>
    public string Code { get; } = code;
}

/// <summary>Thrown when a bounded child-process operation cannot be completed.</summary>
public sealed class VelaProcessException(string message, string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException(message, sourceLocation, innerException);

/// <summary>Thrown when a Vela concurrency primitive is used after completion or in an unbalanced way.</summary>
public sealed class VelaConcurrencyException(string message, string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException(message, sourceLocation, innerException);

/// <summary>Thrown when a Vela operation observes explicitly requested cancellation.</summary>
public sealed class VelaCancellationException(string? sourceLocation = null, Exception? innerException = null)
    : VelaRuntimeException("The operation was cancelled.", sourceLocation, innerException);

/// <summary>Thrown when deferred cleanup fails while another failure is already propagating.</summary>
public sealed class VelaCleanupException : VelaRuntimeException
{
    /// <summary>Initializes a failure that preserves both primary and cleanup exceptions.</summary>
    public VelaCleanupException(Exception primaryException, IReadOnlyList<Exception> cleanupExceptions)
        : base(
            "Deferred cleanup failed while another operation was failing.",
            (primaryException as VelaRuntimeException)?.SourceLocation,
            primaryException)
    {
        ArgumentNullException.ThrowIfNull(primaryException);
        ArgumentNullException.ThrowIfNull(cleanupExceptions);
        PrimaryException = primaryException;
        CleanupExceptions = cleanupExceptions;
    }

    /// <summary>Gets the original exception that was propagating before cleanup.</summary>
    public Exception PrimaryException { get; }

    /// <summary>Gets every cleanup exception in reverse deferred registration order.</summary>
    public IReadOnlyList<Exception> CleanupExceptions { get; }
}
