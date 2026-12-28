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
            Declaration is { } place ? string.Create(CultureInfo.InvariantCulture, $"{place.Start} {place.Name} {place.End}") : string.Empty
        };
        foreach (var (caller, target, isInLoop) in Calls)
        {
            lines.Add($"{(isInLoop ? '*' : '-')}{caller}\t{target}");
        }

        foreach (var method in Methods)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"m{method.Name}\t{method.Size}\t{(method.HasLoops ? 1 : 0)}\t{(method.ReadsElements ? 1 : 0)}\t{method.DepthOfOtherWork}"));
            lines.AddRange(method.AlwaysExpanded.Select(static call => string.Create(CultureInfo.InvariantCulture, $"a{call.Target}\t{call.Count}\t{call.DepthOfOtherWork}")));
            lines.AddRange(method.Sites.Select(static site => string.Create(CultureInfo.InvariantCulture, $"s{site.Target}\t{site.Index}\t{site.Depth}\t{site.Count}")));
        }

        return string.Join('\n', lines);
    }

    public static BodySummary Read(string text)
    {
        (int, int, int)? declaration = null;
        var calls = new List<(string, string, bool)>();
        var methods = new List<MethodSummary>();
        var expanded = new List<(string, int, int)>();
        var sites = new List<ExpansionSite>();
        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split('\t');
            var name = line.Length == 0 ? string.Empty : parts[0][1..];
            switch (line)
            {
                case ['*' or '-', ..]:
                    calls.Add((name, parts[1], line[0] == '*'));
                    break;
                case ['m', ..]:
                    CloseMethod();
                    methods.Add(new MethodSummary(name, Number(parts[1]), parts[2] == "1", parts[3] == "1", Number(parts[4]), [], []));
                    break;
                case ['a', ..]:
                    expanded.Add((name, Number(parts[1]), Number(parts[2])));
                    break;
                case ['s', ..]:
                    sites.Add(new ExpansionSite(Number(parts[1]), name, Number(parts[2]), Number(parts[3])));
                    break;
                case [_, ..]:
                    var places = line.Split(' ');
                    declaration = (Number(places[0]), Number(places[1]), Number(places[2]));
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

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);
}

/// <summary>A method of .NET, which is the code of a function without its lambdas or the code of one lambda.</summary>
/// <param name="Name">The name of the function or the lambda in the call graph.</param>
/// <param name="Size">The size of its own code, without the bodies that .NET expands in it.</param>
/// <param name="ReadsElements">Whether its own code reads elements.</param>
/// <param name="DepthOfOtherWork">The depth of the deepest loop that reads elements and has no call to choose, or zero.</param>
/// <param name="AlwaysExpanded">
/// The functions that .NET expands in every call, with the number of calls and the depth of the deepest loop that has one of them
/// and no call to choose, or zero.
/// </param>
internal sealed record MethodSummary(
    string Name, int Size, bool HasLoops, bool ReadsElements, int DepthOfOtherWork,
    (string Target, int Count, int DepthOfOtherWork)[] AlwaysExpanded, ExpansionSite[] Sites);

/// <summary>A call that can use the copy of a function.</summary>
/// <param name="Index">The number that the code has in the place of the choice.</param>
/// <param name="Depth">How many loops of its method run the call. A lambda counts as one.</param>
/// <param name="Count">How many times the code has the call, because a loop can be written in several ways.</param>
internal sealed record ExpansionSite(int Index, string Target, int Depth, int Count);
