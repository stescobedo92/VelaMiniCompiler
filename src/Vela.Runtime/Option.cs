using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

#pragma warning disable CA1716 // Option is an intentional language-level API name.

/// <summary>
/// Represents an optional value without using <see langword="null"/> as a control-flow signal.
/// </summary>
/// <typeparam name="T">The type of the optional value.</typeparam>
public readonly struct Option<T> : IEquatable<Option<T>>, IVelaContent
{
    private readonly T? _value;

    bool IVelaContent.HasRecord => VelaElementValues.Contain(default(T));

    // An empty option holds the default value of its type.
    internal T? ValueOrDefault => _value;

    internal Option(T value)
    {
        _value = value;
        HasValue = true;
    }

    /// <summary>
    /// Gets a value indicating whether the option contains a value.
    /// </summary>
    public bool HasValue { get; }

    /// <summary>
    /// Gets a value indicating whether the option is empty.
    /// </summary>
    public bool IsNone => !HasValue;

    /// <summary>
    /// Gets the contained value.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when the option is empty.</exception>
    public T Value => HasValue
        ? _value!
        : throw new InvalidOperationException("Option does not contain a value.");

    /// <summary>
    /// Returns the contained value or <paramref name="defaultValue"/> when the option is empty.
    /// </summary>
    /// <param name="defaultValue">The value to return for an empty option.</param>
    /// <returns>The contained value or <paramref name="defaultValue"/>.</returns>
    public T GetValueOrDefault(T defaultValue) => HasValue ? _value! : defaultValue;

    /// <summary>
    /// Attempts to get the contained value.
    /// </summary>
    /// <param name="value">The contained value when this method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the option contains a value; otherwise, <see langword="false"/>.</returns>
    public bool TryGetValue([MaybeNullWhen(false)] out T value)
    {
        value = _value!;
        return HasValue;
    }

    /// <summary>
    /// Projects the option to a value by applying one of two functions.
    /// </summary>
    /// <typeparam name="TResult">The result type.</typeparam>
    /// <param name="whenSome">The function to invoke for a contained value.</param>
    /// <param name="whenNone">The function to invoke for an empty option.</param>
    /// <returns>The value returned by the selected function.</returns>
    public TResult Match<TResult>(Func<T, TResult> whenSome, Func<TResult> whenNone)
    {
        ArgumentNullException.ThrowIfNull(whenSome);
        ArgumentNullException.ThrowIfNull(whenNone);

        return HasValue ? whenSome(_value!) : whenNone();
    }

    /// <summary>
    /// Executes one of two actions according to whether the option contains a value.
    /// </summary>
    /// <param name="whenSome">The action to invoke for a contained value.</param>
    /// <param name="whenNone">The action to invoke for an empty option.</param>
    public void Match(Action<T> whenSome, Action whenNone)
    {
        ArgumentNullException.ThrowIfNull(whenSome);
        ArgumentNullException.ThrowIfNull(whenNone);

        if (HasValue)
        {
            whenSome(_value!);
            return;
        }

        whenNone();
    }

    /// <summary>
    /// Determines whether both options are empty or both contain equal values.
    /// </summary>
    /// <param name="other">The option to compare with this option.</param>
    /// <returns><see langword="true"/> when the options are equal; otherwise, <see langword="false"/>.</returns>
    public bool Equals(Option<T> other) => HasValue == other.HasValue
        && (!HasValue || EqualityComparer<T>.Default.Equals(_value!, other._value!));

    /// <inheritdoc />
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is Option<T> other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HasValue ? VelaHash.Combine(1, VelaHash.Hash(_value)) : 0;

    /// <inheritdoc />
    public override string ToString() => HasValue ? $"Some({_value})" : "None";

    /// <summary>Determines whether two options are equal.</summary>
    /// <param name="left">The first option.</param>
    /// <param name="right">The second option.</param>
    /// <returns><see langword="true"/> when the options are equal; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(Option<T> left, Option<T> right) => left.Equals(right);

    /// <summary>Determines whether two options differ.</summary>
    /// <param name="left">The first option.</param>
    /// <param name="right">The second option.</param>
    /// <returns><see langword="true"/> when the options differ; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(Option<T> left, Option<T> right) => !left.Equals(right);
}

/// <summary>
/// Provides type-inferred factory methods for <see cref="Option{T}"/>.
/// </summary>
public static class Option
{
    /// <summary>
    /// Creates an option that contains <paramref name="value"/>.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value to contain.</param>
    /// <returns>An option that contains <paramref name="value"/>.</returns>
    public static Option<T> Some<T>(T value) => new(value);

    /// <summary>
    /// Creates an empty option.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <returns>An empty option.</returns>
    public static Option<T> None<T>() => default;

    /// <summary>
    /// Converts a nullable reference to an option, treating null as an empty option.
    /// </summary>
    /// <typeparam name="T">The reference type.</typeparam>
    /// <param name="value">The nullable reference to convert.</param>
    /// <returns>An empty option when <paramref name="value"/> is null; otherwise, an option that contains it.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Option<T> FromNullable<T>(T? value)
        where T : class => value is null ? default : new Option<T>(value);

    /// <summary>
    /// Converts an option to a nullable reference, giving null for an empty option.
    /// </summary>
    /// <typeparam name="T">The reference type.</typeparam>
    /// <param name="option">The option to convert.</param>
    /// <returns>The contained value, or null when <paramref name="option"/> is empty.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T? ToNullable<T>(Option<T> option)
        where T : class => option.ValueOrDefault;
}

#pragma warning restore CA1716
