using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Provides runtime checks emitted by the Vela compiler.
/// </summary>
public static class Contract
{
    /// <summary>
    /// Throws <see cref="VelaAssertionException"/> when <paramref name="condition"/> is false.
    /// </summary>
    /// <param name="condition">The condition that must hold.</param>
    /// <param name="message">The diagnostic message to use when the contract is violated.</param>
    public static void Require(bool condition, string message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (!condition)
        {
            throw new VelaAssertionException(message);
        }
    }

    /// <summary>
    /// Throws <see cref="VelaAssertionException"/> for a failed <c>assert</c>. The compiler emits
    /// <c>if (!condition) Contract.Fail(message, location);</c>, so a passing assertion never builds its message.
    /// </summary>
    /// <param name="message">The assertion message.</param>
    /// <param name="location">The Vela source location of the assertion.</param>
    [DoesNotReturn]
    [StackTraceHidden]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fail(string message, string location) => throw new VelaAssertionException(message, location);

    /// <summary>Checks the capacity that a program gives to a collection.</summary>
    /// <param name="value">The capacity.</param>
    /// <param name="minimum">The smallest capacity of this collection.</param>
    /// <param name="location">The Vela source location.</param>
    /// <returns>The capacity.</returns>
    public static int Capacity(long value, int minimum, string location) =>
        value >= minimum && value <= Array.MaxLength ? (int)value : throw WrongCapacity(value, minimum, location);

    private static VelaFormatException WrongCapacity(long value, int minimum, string location) => new(
        value < minimum
            ? string.Create(CultureInfo.InvariantCulture, $"A capacity cannot be less than {minimum}, but received {value}.")
            : string.Create(CultureInfo.InvariantCulture, $"A capacity cannot be more than {Array.MaxLength}, but received {value}."),
        location);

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
