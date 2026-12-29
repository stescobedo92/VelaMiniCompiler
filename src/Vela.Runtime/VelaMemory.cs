using System.Runtime.CompilerServices;

namespace Vela.Runtime;

/// <summary>Decides where .NET stores the variables of a program.</summary>
public static class VelaMemory
{
    /// <summary>
    /// Keeps a variable in memory as a whole, because a method that .NET does not expand takes its address. It does nothing
    /// else. Without it, .NET can split a large value into its fields, and a call that takes the value waits for them.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Keep<T>(ref T variable)
    {
    }
}
