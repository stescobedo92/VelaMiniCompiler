using System.Globalization;

namespace Vela.Backend;

/// <summary>What the rest of the program has to know about the code of a body, without the place of the code. It never changes.</summary>
/// <param name="Declaration">The places in the declaration that <see cref="WrittenBody.Declaration"/> describes.</param>
/// <param name="Calls">The bodies that the code can run, with the function or the lambda that runs each one.</param>
/// <param name="Methods">The function and its lambdas, if they have calls to choose or if others can expand the function.</param>
internal sealed record BodySummary(
    (int Start, int Name, int End)? Declaration, (string Caller, string Target, bool IsInLoop)[] Calls, MethodSummary[] Methods)
{
    public static BodySummary Empty { get; } = new(null, [], []);

    /// <summary>Returns a text from which <see cref="Read"/> gets the same summary. It has no null character.</summary>
    public string Write()
    {
        var lines = new List<string>(Calls.Length + (2 * Methods.Length) + 1)
        {
            Declaration is { } place ? string.Create(CultureInfo.InvariantCulture, $"{place.Start}\t{place.Name}\t{place.End}") : string.Empty
        };
        foreach (var (caller, target, isInLoop) in Calls)
        {
            lines.Add($"{(isInLoop ? '*' : '-')}{caller}\t{target}");
        }

        foreach (var method in Methods)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"m{method.Name}\t{method.Size}\t{(method.HasLoops ? 1 : 0)}\t{(int)method.Work}\t{method.DepthToKeep}"));
            lines.AddRange(method.AlwaysExpanded.Select(static call => string.Create(CultureInfo.InvariantCulture, $"a{call.Target}\t{call.Count}\t{call.Loops.Deepest}\t{call.Loops.WithoutSites}")));
            lines.AddRange(method.Sites.Select(static site => string.Create(CultureInfo.InvariantCulture, $"s{site.Target}\t{site.Index}\t{site.Depth}\t{site.Count}")));
        }

        return string.Join('\n', lines);
    }

    public static BodySummary Read(ReadOnlySpan<char> text)
    {
        (int, int, int)? declaration = null;
        var calls = new List<(string, string, bool)>();
        var methods = new List<MethodSummary>();
        var expanded = new List<(string, int, LoopDepths)>();
        var sites = new List<ExpansionSite>();
        foreach (var range in text.Split('\n'))
        {
            var line = text[range];
            if (line.IsEmpty)
            {
                continue;
            }

            var kind = line[0];
            if (char.IsAsciiDigit(kind))
            {
                declaration = (Number(ref line), Number(ref line), Number(ref line));
                continue;
            }

            line = line[1..];
            var name = Next(ref line).ToString();
            switch (kind)
            {
                case 'm':
                    CloseMethod();
                    methods.Add(new MethodSummary(name, Number(ref line), Number(ref line) == 1, (LoopWork)Number(ref line), Number(ref line), [], []));
                    break;
                case 'a':
                    expanded.Add((name, Number(ref line), new LoopDepths(Number(ref line), Number(ref line))));
                    break;
                case 's':
                    sites.Add(new ExpansionSite(Number(ref line), name, Number(ref line), Number(ref line)));
                    break;
                default:
                    calls.Add((name, line.ToString(), kind == '*'));
                    break;
            }
        }

        CloseMethod();
        return new BodySummary(declaration, [.. calls], [.. methods]);

        void CloseMethod()
        {
            if (methods.Count > 0)
            {
                methods[^1] = methods[^1] with { AlwaysExpanded = [.. expanded], Sites = [.. sites] };
                expanded.Clear();
                sites.Clear();
            }
        }
    }

    private static int Number(ref ReadOnlySpan<char> line) => int.Parse(Next(ref line), CultureInfo.InvariantCulture);

    /// <summary>Returns the next value of a line, and moves after it.</summary>
    private static ReadOnlySpan<char> Next(ref ReadOnlySpan<char> line)
    {
        var end = line.IndexOf('\t');
        var value = end < 0 ? line : line[..end];
        line = end < 0 ? [] : line[(end + 1)..];
        return value;
    }
}

/// <summary>A method of .NET, which is the code of a function without its lambdas or the code of one lambda.</summary>
/// <param name="Name">The name of the function or the lambda in the call graph.</param>
/// <param name="Size">The size of its own code, without the bodies that .NET expands in it.</param>
/// <param name="Work">What its own code does.</param>
/// <param name="DepthToKeep">The depth of the deepest calls that stay as they are because of its other loops, or a negative number.</param>
/// <param name="AlwaysExpanded">The functions that .NET expands in every call, with the number of calls and the loops that have them.</param>
internal sealed record MethodSummary(
    string Name, int Size, bool HasLoops, LoopWork Work, int DepthToKeep, (string Target, int Count, LoopDepths Loops)[] AlwaysExpanded, ExpansionSite[] Sites);

/// <summary>What a loop does that .NET does worse in a method with expansions.</summary>
[Flags]
internal enum LoopWork
{
    None = 0,

    /// <summary>It reads elements, whose checks .NET removes. Its own expansions save more than that.</summary>
    ReadsElements = 1,

    /// <summary>It uses a queue or a stack of .NET, which only expands their operations in a method with few variables.</summary>
    UsesQueues = 2
}

/// <summary>How deep the loops with a kind of work are: the deepest one, and the deepest one without calls to choose, or zero.</summary>
internal readonly record struct LoopDepths(int Deepest, int WithoutSites)
{
    /// <summary>
    /// Returns the depth of the deepest calls that stay as they are, because their expansion would make one of the loops slower. A
    /// loop without calls to choose always matters more than the ones around it.
    /// </summary>
    public int DepthToKeep(LoopWork work) => work.HasFlag(LoopWork.UsesQueues) ? Deepest
        : work.HasFlag(LoopWork.ReadsElements) && WithoutSites > 0 ? WithoutSites : WithoutSites - 1;
}

/// <summary>A call that can use the copy of a function.</summary>
/// <param name="Index">The number that the code has in the place of the choice.</param>
/// <param name="Depth">How many loops of its method run the call. A lambda counts as one.</param>
/// <param name="Count">How many times the code has the call, because a loop can be written in several ways.</param>
internal sealed record ExpansionSite(int Index, string Target, int Depth, int Count);
