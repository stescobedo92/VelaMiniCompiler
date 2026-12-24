using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>Supports the calls that the compiler generates.</summary>
public static class VelaCalls
{
    /// <summary>
    /// Passes an argument and keeps it in a variable, so the default value of a later parameter can read it without evaluating
    /// the argument again.
    /// </summary>
    /// <typeparam name="T">The type of the parameter.</typeparam>
    /// <param name="value">The argument.</param>
    /// <param name="kept">The variable that keeps the argument.</param>
    /// <returns>The argument.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static T Keep<T>(T value, out T kept)
    {
        kept = value;
        return value;
    }
}
