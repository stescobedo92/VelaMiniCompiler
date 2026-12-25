using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Vela.Runtime;

// A function that receives another one runs much faster when it knows which one it is. The compiler writes each function
// value as a struct that implements one of these interfaces, and .NET then compiles a copy of the receiver for it, in
// which the call can be expanded.

/// <summary>A function value with no arguments, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaFunction<TResult>
{
    /// <summary>Gets whether every result is a whole number that fits in 32 bits.</summary>
    static virtual bool IsSmall => false;

    /// <summary>Calls the function.</summary>
    TResult Invoke();
}

/// <summary>A delegate with no arguments in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaFunction<TResult>(Func<TResult> function) : IVelaFunction<TResult>
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TResult Invoke() => function();
}

/// <summary>A function value with one argument, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaFunction<T1, TResult> : IVelaWholes
{
    /// <summary>Gets whether every result is a whole number that fits in 32 bits.</summary>
    static virtual bool IsSmall => false;

    /// <summary>Calls the function.</summary>
    TResult Invoke(T1 argument1);
}

/// <summary>A delegate with one argument in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaFunction<T1, TResult>(Func<T1, TResult> function) : IVelaFunction<T1, TResult>
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TResult Invoke(T1 argument1) => function(argument1);
}

/// <summary>A function value with two arguments, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaFunction<T1, T2, TResult>
{
    /// <summary>Gets whether every result is a whole number that fits in 32 bits.</summary>
    static virtual bool IsSmall => false;

    /// <summary>Calls the function.</summary>
    TResult Invoke(T1 argument1, T2 argument2);
}

/// <summary>A delegate with two arguments in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaFunction<T1, T2, TResult>(Func<T1, T2, TResult> function) : IVelaFunction<T1, T2, TResult>
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TResult Invoke(T1 argument1, T2 argument2) => function(argument1, argument2);
}

/// <summary>A function value with three arguments, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaFunction<T1, T2, T3, TResult>
{
    /// <summary>Gets whether every result is a whole number that fits in 32 bits.</summary>
    static virtual bool IsSmall => false;

    /// <summary>Calls the function.</summary>
    TResult Invoke(T1 argument1, T2 argument2, T3 argument3);
}

/// <summary>A delegate with three arguments in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaFunction<T1, T2, T3, TResult>(Func<T1, T2, T3, TResult> function) : IVelaFunction<T1, T2, T3, TResult>
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public TResult Invoke(T1 argument1, T2 argument2, T3 argument3) => function(argument1, argument2, argument3);
}

/// <summary>A function value with no arguments and no result, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaAction
{
    /// <summary>Calls the function.</summary>
    void Invoke();
}

/// <summary>A delegate with no arguments in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaAction(Action function) : IVelaAction
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Invoke() => function();
}

/// <summary>A function value with one argument and no result, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaAction<T1>
{
    /// <summary>Calls the function.</summary>
    void Invoke(T1 argument1);
}

/// <summary>A delegate with one argument in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaAction<T1>(Action<T1> function) : IVelaAction<T1>
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Invoke(T1 argument1) => function(argument1);
}

/// <summary>A function value with two arguments and no result, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaAction<T1, T2>
{
    /// <summary>Calls the function.</summary>
    void Invoke(T1 argument1, T2 argument2);
}

/// <summary>A delegate with two arguments in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaAction<T1, T2>(Action<T1, T2> function) : IVelaAction<T1, T2>
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Invoke(T1 argument1, T2 argument2) => function(argument1, argument2);
}

/// <summary>A function value with three arguments and no result, for generated code.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IVelaAction<T1, T2, T3>
{
    /// <summary>Calls the function.</summary>
    void Invoke(T1 argument1, T2 argument2, T3 argument3);
}

/// <summary>A delegate with three arguments in a place that expects a struct.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly struct VelaAction<T1, T2, T3>(Action<T1, T2, T3> function) : IVelaAction<T1, T2, T3>
{
    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Invoke(T1 argument1, T2 argument2, T3 argument3) => function(argument1, argument2, argument3);
}
