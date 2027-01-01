using System.Text.RegularExpressions;
using Xunit;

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

            public static ref T Element<T>(T[] items, long index)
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

            public static ref T Add<T>(ref T start, nint distance)
            {
                // The element has to be in the array of the reference, and not in another one.
                foreach (var items in t_arrays!.OfType<T[]>().Reverse())
                {
                    var index = System.Runtime.CompilerServices.Unsafe.ByteOffset(ref System.Runtime.InteropServices.MemoryMarshal.GetArrayDataReference(items), ref start)
                        / System.Runtime.CompilerServices.Unsafe.SizeOf<T>();
                    if (index == 0 || (index > 0 && index < items.Length))
                    {
                        return ref items[checked(index + distance)];
                    }
                }

                throw new InvalidOperationException("This is not an element.");
            }
        }
        """;

    /// <summary>Runs an optimized program that tests its elements, and returns how many fast loops it has started.</summary>
    /// <param name="change">Changes the generated code before the tests go into it.</param>
    /// <param name="part">What the condition of a loop has to have for the count.</param>
    public static (string Output, int FastLoops) Run(string source, Func<string, string>? change = null, string part = "unchecked(")
    {
        var output = GeneratedProgram.Prepare(source, optimize: true, generated => Change(change is null ? generated : change(generated), part))();
        var parts = output.Split(FastLoop);
        return (string.Concat(parts), parts.Length - 1);
    }

    /// <summary>Checks that a program does the same with the optimizer, and that it starts as many fast loops as expected.</summary>
    public static string RunBothWays(string source, int fastLoops)
    {
        var expected = GeneratedProgram.RunBothWays(source).ReplaceLineEndings("\n");
        var (actual, count) = Run(source);
        Assert.Equal(expected, actual.ReplaceLineEndings("\n"));
        Assert.Equal(fastLoops, count);
        return expected;
    }

    private static string Change(string generated, string part) => Condition().Replace(
            Row().Replace(generated, "$1 = null!;"),
            condition => condition.Value.Contains(part, StringComparison.Ordinal) ? condition.Result("if ($1Watch.Loop($2))$3") : condition.Value)
        .Replace("VelaLoops.Element(", "Watch.Element(", StringComparison.Ordinal)
        .Replace("global::System.Runtime.CompilerServices.Unsafe.Add(", "Watch.Add(", StringComparison.Ordinal) + Watch;

    [GeneratedRegex(@"if \((!?)(.*\bunchecked\(.*)\)(\r?)$", RegexOptions.Multiline)]
    private static partial Regex Condition();

    // The condition gives a row to this variable. C# does not see that when the condition is an argument.
    [GeneratedRegex(@"^(\s*\S+ __velaLinear[0-9]+Row[0-9]+);", RegexOptions.Multiline)]
    private static partial Regex Row();
}
