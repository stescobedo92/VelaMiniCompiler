using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>
/// Marks the generated value types that contain a record. Their default value is not one that the program created, so an
/// array has to know which of its elements are filled.
/// </summary>
[SuppressMessage("Design", "CA1040", Justification = "A generic type can ask for it without creating a value.")]
public interface IVelaNeedsValue;

/// <summary>
/// A variable with a small record that another task can read while it changes. The record is in an object that never
/// changes, so a reader gets all the fields of one of the writes.
/// </summary>
/// <typeparam name="T">The record.</typeparam>
[SuppressMessage("Performance", "CA1815", Justification = "The generated code never compares variables.")]
public struct VelaShared<T>(T value) where T : struct
{
    private Content _content = new(value);

    /// <summary>Gets or sets the record.</summary>
    public T Value
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        readonly get => _content.Value;
        set => _content = new Content(value);
    }

    private sealed class Content(T value)
    {
        public readonly T Value = value;
    }
}

/// <summary>Tells which types of elements an array has to follow.</summary>
internal static class VelaElementValues<T>
{
    /// <summary>Whether an element of a new array is not a value of the program yet. The default of an optional value is none.</summary>
    public static readonly bool AreNeeded = typeof(T).IsValueType
        && !(typeof(T).IsGenericType && typeof(T).GetGenericTypeDefinition() == typeof(Option<>))
        && (RuntimeHelpers.IsReferenceOrContainsReferences<T>() || VelaElementValues.Contain(default(T)));
}

internal static class VelaElementValues
{
    /// <summary>Whether a value has a record inside. It looks at a default value, because reflection makes every program larger.</summary>
    internal static bool Contain(object? value)
    {
        if (value is IVelaNeedsValue || value is IVelaContent { HasRecord: true })
        {
            return true;
        }

        for (var index = 0; value is ITuple fields && index < fields.Length; index++)
        {
            if (Contain(fields[index]))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>A value of the runtime with others inside.</summary>
internal interface IVelaContent
{
    /// <summary>Gets whether one of them has a record.</summary>
    bool HasRecord { get; }
}
