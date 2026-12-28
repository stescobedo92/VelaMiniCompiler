using System.Text.RegularExpressions;

namespace Vela.Backend.Tests;

/// <summary>
/// Makes a generated program test every element that it uses without a check of the index. A wrong one would read or write
/// the memory of something else, and most of the time nobody would notice. The program also tells when it runs a loop that
/// has checked its indexes before.
/// </summary>
internal static partial class WatchedElements
{
    private const string FastLoop = "[loop without checks]\n";

    private const string Watch = """

        #nullable enable
        internal static class Watch
        {
            [ThreadStatic]
            private static List<Array>? t_arrays;

            public static bool Loop(bool isFast)
            {
                Console.Write(isFast ? "[loop without checks]\n" : "");
                return isFast;
            }

            public static ref T Element<T>(T[] items, long index) where T : struct
            {
                t_arrays ??= [];
                t_arrays.Remove(items);
                t_arrays.Add(items);
                if (index != 0 && (ulong)index >= (ulong)items.Length)
                {
                    throw new InvalidOperationException("This is not an element.");
                }

                return ref VelaLoops.Element(items, index);
            }

            public static ref T Add<T>(ref T start, nint distance) where T : struct
            {
                ref var place = ref System.Runtime.CompilerServices.Unsafe.Add(ref start, distance);
                foreach (var items in t_arrays!.OfType<T[]>().Reverse())
                {
                    var offset = System.Runtime.CompilerServices.Unsafe.ByteOffset(ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(items), ref place);
                    if (offset >= 0 && offset < (nint)items.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<T>())
                    {
                        return ref place;
                    }
                }

                throw new InvalidOperationException("This is not an element.");
            }
        }
        """;

    /// <summary>Runs an optimized program that tests its elements, and returns how many fast loops it has started.</summary>
    public static (string Output, int FastLoops) Run(string source)
    {
        var output = GeneratedProgram.Prepare(source, optimize: true, Change)();
        var parts = output.Split(FastLoop);
        return (string.Concat(parts), parts.Length - 1);
    }

    private static string Change(string generated) => Condition().Replace(generated, "if (Watch.Loop($1))$2")
        .Replace("VelaLoops.Element(", "Watch.Element(", StringComparison.Ordinal)
        .Replace("global::System.Runtime.CompilerServices.Unsafe.Add(", "Watch.Add(", StringComparison.Ordinal) + Watch;

    [GeneratedRegex(@"if \((.*\bunchecked\(.*)\)(\r?)$", RegexOptions.Multiline)]
    private static partial Regex Condition();
}
