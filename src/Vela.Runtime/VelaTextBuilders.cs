using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Vela.Runtime;

/// <summary>
/// Keeps some empty text builders for each thread, so that a function that creates one, fills it and returns its text does not
/// need a new one each time. The compiler uses it for the text builders that no other part of the program can have.
/// </summary>
/// <remarks>
/// Functions that call each other can have many texts in use at the same time. The ones that find nothing free, or no place for
/// their text builder, only do the first check of <see cref="Take"/> and <see cref="Give"/>, which is in the code of the function.
/// </remarks>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class VelaTextBuilders
{
    /// <summary>The number of text builders that a thread keeps. A function that fills a text often calls others that create their own.</summary>
    public const int MaximumCount = 4;

    // The memory that a text builder can keep for its next text, in characters.
    private const int MaximumCapacity = 4_096;

    [ThreadStatic]
    private static FreeBuilders? s_free;

    /// <summary>Returns an empty text builder that nobody else has.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static StringBuilder Take() => s_free is { Count: 0, NextCapacity: 0 } ? new StringBuilder() : TakeFree();

    /// <summary>Keeps a text builder for another text of the thread, without its characters.</summary>
    /// <param name="builder">A text builder that nobody uses any more.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Give(StringBuilder builder)
    {
        if (s_free is { Count: < MaximumCount } free)
        {
            Keep(free, builder);
        }
    }

    /// <summary>Returns the text of a text builder that nobody uses after this call.</summary>
    /// <param name="builder">The text builder.</param>
    public static string Finish(StringBuilder builder)
    {
        var text = builder.ToString();
        Give(builder);
        return text;
    }

    /// <summary>Returns the text of a text builder that nobody uses after this call, when only a part of the ways out go through it.</summary>
    /// <param name="builder">The text builder.</param>
    /// <param name="variable">
    /// The new value of its variable, null, which tells the others that they have nothing to give. A reference to the variable
    /// would do the same, but the variable could not stay in a register.
    /// </param>
    public static string Finish(StringBuilder builder, StringBuilder? variable)
    {
        _ = variable;
        return Finish(builder);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StringBuilder TakeFree()
    {
        if (s_free is not { } free)
        {
            s_free = new FreeBuilders();
            return new StringBuilder();
        }

        if (free.Count == 0)
        {
            var capacity = free.NextCapacity;
            free.NextCapacity = 0;
            return new StringBuilder(capacity);
        }

        ref var place = ref free.Builders[--free.Count];
        var builder = place!;
        place = null;
        return builder;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Keep(FreeBuilders free, StringBuilder builder)
    {
        if (builder.Capacity > MaximumCapacity)
        {
            free.NextCapacity = MaximumCapacity;
            return;
        }

        var blocks = builder.GetChunks().GetEnumerator();
        _ = blocks.MoveNext();
        var block = blocks.Current;
        if (blocks.MoveNext())
        {
            // To empty it would create one block for all. That waits until a text needs it.
            free.NextCapacity = builder.Capacity;
            return;
        }

        // The text can be a secret, and the thread can take a long time to need another one.
        MemoryMarshal.AsMemory(block).Span.Clear();
        free.Builders[free.Count++] = builder.Clear();
    }

    // Fields, because .NET calls the methods of the properties of this type from the functions that Take is in.
    private sealed class FreeBuilders
    {
        public readonly StringBuilder?[] Builders = new StringBuilder?[MaximumCount];

        public int Count;

        /// <summary>
        /// The capacity of the next text builder that the thread creates, or zero for the usual one. A text that does not leave
        /// its text builder sets it for one only, so texts of all lengths in turns do not use more memory than before.
        /// </summary>
        public int NextCapacity;
    }
}
