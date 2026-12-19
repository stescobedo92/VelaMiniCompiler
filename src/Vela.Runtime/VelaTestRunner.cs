using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace Vela.Runtime;

/// <summary>A test function found by the compiler: its name, where it is declared, and its body.</summary>
/// <param name="Name">The Vela function name.</param>
/// <param name="Location">The declaration location as <c>file:line:column</c>.</param>
/// <param name="Body">Runs the test; it passes when it returns and fails when it throws.</param>
public readonly record struct VelaTestCase(string Name, string Location, Action Body);

/// <summary>
/// Runs the <c>@test</c> functions of a program built by <c>vela test</c>. Tests run one after another in
/// declaration order, so output is deterministic and tests may share global state as the program would.
/// </summary>
public static class VelaTestRunner
{
    /// <summary>Runs <paramref name="tests"/>, writing progress to standard output.</summary>
    /// <param name="args">Program arguments; <c>--filter text</c> runs only tests whose name contains the text.</param>
    /// <param name="tests">The tests in declaration order.</param>
    /// <returns>0 when every selected test passed; otherwise 1.</returns>
    public static int Run(string[] args, VelaTestCase[] tests) => Run(args, tests, Console.Out);

    /// <summary>Runs <paramref name="tests"/>, writing progress to <paramref name="output"/>.</summary>
    public static int Run(string[] args, VelaTestCase[] tests, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(tests);
        ArgumentNullException.ThrowIfNull(output);

        var filter = ReadFilter(args);
        var selected = 0;
        foreach (var test in tests)
        {
            selected += IsSelected(test, filter) ? 1 : 0;
        }

        output.WriteLine(selected == 1 ? "running 1 test" : $"running {selected} tests");
        var passed = 0;
        List<(VelaTestCase Test, Exception Error)>? failures = null;
        var suiteStart = Stopwatch.GetTimestamp();
        foreach (var test in tests)
        {
            if (!IsSelected(test, filter))
            {
                continue;
            }

            var start = Stopwatch.GetTimestamp();
            Exception? error = null;
            try
            {
                test.Body();
            }
            catch (Exception exception)
            {
                error = Unwrap(exception);
            }

            var elapsed = FormatElapsed(Stopwatch.GetElapsedTime(start));
            if (error is null)
            {
                passed++;
                output.WriteLine($"test {test.Name} ... ok ({elapsed})");
            }
            else
            {
                (failures ??= []).Add((test, error));
                output.WriteLine($"test {test.Name} ... FAILED ({elapsed})");
            }
        }

        if (failures is not null)
        {
            output.WriteLine();
            output.WriteLine("failures:");
            foreach (var (test, error) in failures)
            {
                output.WriteLine($"  {test.Name} ({test.Location})");
                output.WriteLine($"    {Describe(error)}");
            }
        }

        var failed = failures?.Count ?? 0;
        output.WriteLine();
        output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"test result: {(failed == 0 ? "ok" : "FAILED")}. {passed} passed; {failed} failed; {tests.Length - selected} filtered out; finished in {FormatElapsed(Stopwatch.GetElapsedTime(suiteStart))}"));
        output.Flush();
        WriteCoverageHits(args);
        return failed == 0 ? 0 : 1;
    }

    /// <summary>Writes executed statement locations when <c>--coverage-output path</c> was supplied.</summary>
    private static void WriteCoverageHits(string[] args)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (!string.Equals(args[index], "--coverage-output", StringComparison.Ordinal))
            {
                continue;
            }

            var path = args[index + 1];
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (directory is not null)
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllLines(path, VelaCoverage.Snapshot());
            return;
        }
    }

    private static string? ReadFilter(string[] args)
    {
        for (var index = 0; index < args.Length - 1; index++)
        {
            if (string.Equals(args[index], "--filter", StringComparison.Ordinal))
            {
                return args[index + 1];
            }
        }

        return null;
    }

    private static bool IsSelected(VelaTestCase test, string? filter) =>
        filter is null || test.Name.Contains(filter, StringComparison.OrdinalIgnoreCase);

    /// <summary>Async tests run through GetAwaiter().GetResult(), which does not wrap; reflection and task combinators do.</summary>
    private static Exception Unwrap(Exception exception)
    {
        while (true)
        {
            switch (exception)
            {
                case TargetInvocationException { InnerException: { } inner }:
                    exception = inner;
                    break;
                case AggregateException { InnerExceptions.Count: 1 } aggregate:
                    exception = aggregate.InnerExceptions[0];
                    break;
                default:
                    return exception;
            }
        }
    }

    private static string Describe(Exception error) => error switch
    {
        VelaContractException contract => contract.Message,
        _ => $"{error.GetType().Name}: {error.Message}"
    };

    private static string FormatElapsed(TimeSpan elapsed) => elapsed.TotalMilliseconds < 1000
        ? string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalMilliseconds:0.00} ms")
        : string.Create(CultureInfo.InvariantCulture, $"{elapsed.TotalSeconds:0.00} s");
}
