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
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"m{method.Name}\t{method.Size}"));
            foreach (var loop in method.Loops)
            {
                lines.Add(string.Create(CultureInfo.InvariantCulture, $"l{loop.Depth}\t{(int)loop.Work}"));
                lines.AddRange(loop.AlwaysExpanded.Select(static call => string.Create(CultureInfo.InvariantCulture, $"a{call.Target}\t{call.Count}")));
                lines.AddRange(loop.Sites.Select(static site => string.Create(CultureInfo.InvariantCulture, $"s{site.Target}\t{site.Index}\t{site.Count}")));
            }
        }

        return string.Join('\n', lines);
    }

    public static BodySummary Read(ReadOnlySpan<char> text)
    {
        (int, int, int)? declaration = null;
        var calls = new List<(string, string, bool)>();
        var methods = new List<MethodSummary>();
        var loops = new List<LoopSummary>();
        var expanded = new List<(string, int)>();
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
            switch (kind)
            {
                case 'm':
                    CloseMethod();
                    methods.Add(new MethodSummary(Next(ref line).ToString(), Number(ref line), []));
                    break;
                case 'l':
                    CloseLoop();
                    loops.Add(new LoopSummary(Number(ref line), (LoopWork)Number(ref line), [], []));
                    break;
                case 'a':
                    expanded.Add((Next(ref line).ToString(), Number(ref line)));
                    break;
                case 's':
                    var target = Next(ref line).ToString();
                    sites.Add(new ExpansionSite(Number(ref line), target, Number(ref line)));
                    break;
                default:
                    calls.Add((Next(ref line).ToString(), line.ToString(), kind == '*'));
                    break;
            }
        }

        CloseMethod();
        return new BodySummary(declaration, [.. calls], [.. methods]);

        void CloseMethod()
        {
            CloseLoop();
            if (methods.Count > 0)
            {
                methods[^1] = methods[^1] with { Loops = [.. loops] };
                loops.Clear();
            }
        }

        void CloseLoop()
        {
            if (loops.Count > 0)
            {
                loops[^1] = loops[^1] with { AlwaysExpanded = [.. expanded], Sites = [.. sites] };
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
/// <param name="Loops">The code outside its loops and, after it, each loop without the ones inside it.</param>
internal sealed record MethodSummary(string Name, int Size, LoopSummary[] Loops)
{
    public bool HasLoops => Loops.Length > 1;

    public bool HasSites => Loops.Any(static loop => loop.Sites.Length > 0);
}

/// <summary>What a loop does, or the code of a method outside its loops.</summary>
/// <param name="Depth">How many loops of its method run it, with itself. A lambda counts as one.</param>
/// <param name="Work">What its own code does.</param>
/// <param name="AlwaysExpanded">The functions that .NET expands in every call, with the number of calls.</param>
/// <param name="Sites">The calls that can use the copy of a function.</param>
internal sealed record LoopSummary(int Depth, LoopWork Work, (string Target, int Count)[] AlwaysExpanded, ExpansionSite[] Sites);

/// <summary>What some code does that .NET does worse in a method with expansions, or in a loop.</summary>
[Flags]
internal enum LoopWork
{
    None = 0,

    /// <summary>
    /// It reads elements, whose checks .NET removes, or uses variables that .NET keeps in registers. Its own expansions save
    /// more than that.
    /// </summary>
    ReadsElements = 1,

    /// <summary>It uses a queue or a stack of .NET, which only expands their operations in a method with few variables.</summary>
    UsesQueues = 2,

    /// <summary>It chooses between two values. .NET only does it without a jump outside loops.</summary>
    Chooses = 4,

    /// <summary>It uses another collection, such as a list. It can take a little longer, because .NET has fewer registers for it.</summary>
    UsesCollections = 8
}

/// <summary>A call that can use the copy of a function.</summary>
/// <param name="Index">The number that the code has in the place of the choice.</param>
/// <param name="Count">How many times the code has the call, because a loop can be written in several ways.</param>
internal sealed record ExpansionSite(int Index, string Target, int Count);
