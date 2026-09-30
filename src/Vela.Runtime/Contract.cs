using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// The exception thrown when a Vela contract or assertion is violated at runtime.
/// </summary>
/// <param name="message">What was violated.</param>
/// <param name="location">The Vela source location as <c>file:line:column</c>, when known.</param>
public sealed class VelaContractException(string message, string? location = null)
    : Exception(location is null ? message : $"{message} (at {location})")
{
    /// <summary>Gets the Vela source location of the violated assertion, when known.</summary>
    public string? Location { get; } = location;
}

/// <summary>
/// Provides runtime checks emitted by the Vela compiler.
/// </summary>
public static class Contract
{
    /// <summary>
    /// Throws <see cref="VelaContractException"/> when <paramref name="condition"/> is false.
    /// </summary>
    /// <param name="condition">The condition that must hold.</param>
    /// <param name="message">The diagnostic message to use when the contract is violated.</param>
    public static void Require(bool condition, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (!condition)
        {
            throw new VelaContractException(message);
        }
    }

    /// <summary>
    /// Throws <see cref="VelaContractException"/> for a failed <c>assert</c>. The compiler emits
    /// <c>if (!condition) Contract.Fail(message, location);</c>, so a passing assertion never builds its message.
    /// </summary>
    /// <param name="message">The assertion message.</param>
    /// <param name="location">The Vela source location of the assertion.</param>
    [DoesNotReturn]
    [StackTraceHidden]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fail(string message, string location) => throw new VelaContractException(message, location);

    /// <summary>
    /// Returns a non-null reference or throws <see cref="ArgumentNullException"/>.
    /// </summary>
    /// <typeparam name="T">The reference type.</typeparam>
    /// <param name="value">The value that must not be null.</param>
    /// <param name="parameterName">The name to include in the exception when the value is null.</param>
    /// <returns><paramref name="value"/> when it is not null.</returns>
    public static T NotNull<T>(T? value, [CallerArgumentExpression(nameof(value))] string? parameterName = null)
        where T : class
    {
        return value ?? throw new ArgumentNullException(parameterName);
    }

    /// <summary>
    /// Throws <see cref="ArgumentOutOfRangeException"/> when an index is outside a collection length.
    /// </summary>
    /// <param name="index">The zero-based index to validate.</param>
    /// <param name="length">The collection length.</param>
    /// <param name="parameterName">The name to include in the exception when the index is invalid.</param>
    public static void RequireIndex(int index, int length, string parameterName = "index")
    {
        if ((uint)index >= (uint)length)
        {
            throw new ArgumentOutOfRangeException(parameterName, index, "Index must identify an element in the collection.");
        }
    }
}
